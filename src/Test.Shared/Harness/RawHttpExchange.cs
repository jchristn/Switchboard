#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One HTTP/1.1 request sent on a raw socket, with the response read until the connection closes and every
    /// received segment timestamped on <see cref="RawHttpOrigin.Clock"/>. <see cref="Decode"/> parses the response
    /// strictly: if it says <c>Transfer-Encoding: chunked</c>, the body must be valid chunked framing that ends with
    /// the terminating zero-length chunk.
    /// </summary>
    public sealed class RawHttpExchange
    {
        #region Public-Members

        /// <summary>
        /// Status code.
        /// </summary>
        public int Status { get; private set; }

        /// <summary>
        /// Response header lines as received, in order (name and value), duplicates kept.
        /// </summary>
        public List<KeyValuePair<string, string>> HeaderLines { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>
        /// Decoded body.
        /// </summary>
        public byte[] Body { get; private set; } = Array.Empty<byte>();

        /// <summary>
        /// True when the response was chunked and the framing parsed completely, terminating chunk included.
        /// </summary>
        public bool ChunkedComplete { get; private set; }

        /// <summary>
        /// Framing error, or null when the response parsed.
        /// </summary>
        public string? FramingError { get; private set; }

        #endregion

        #region Private-Members

        private readonly List<(double At, int End)> _Segments = new List<(double, int)>();
        private byte[] _Raw = Array.Empty<byte>();
        private readonly List<int> _BodyToRaw = new List<int>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send a request and read the response until the server closes the connection.
        /// </summary>
        /// <param name="port">Port on 127.0.0.1.</param>
        /// <param name="method">Method.</param>
        /// <param name="path">Path and query.</param>
        /// <param name="timeoutMs">Overall timeout.</param>
        /// <returns>The exchange, already decoded.</returns>
        public static async Task<RawHttpExchange> SendAsync(int port, string method, string path, int timeoutMs = 20000)
        {
            RawHttpExchange x = new RawHttpExchange();
            using CancellationTokenSource cts = new CancellationTokenSource(timeoutMs);
            using TcpClient client = new TcpClient();
            client.NoDelay = true;
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            NetworkStream stream = client.GetStream();
            byte[] request = Encoding.ASCII.GetBytes(method + " " + path + " HTTP/1.1\r\nHost: 127.0.0.1:" + port + "\r\nAccept: */*\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(request, cts.Token).ConfigureAwait(false);

            List<byte> raw = new List<byte>();
            byte[] buffer = new byte[65536];
            while (true)
            {
                int read;
                try
                {
                    read = await stream.ReadAsync(buffer, cts.Token).ConfigureAwait(false);
                }
                catch (Exception) when (!cts.IsCancellationRequested)
                {
                    break;
                }
                if (read <= 0) break;
                for (int i = 0; i < read; i++) raw.Add(buffer[i]);
                x._Segments.Add((RawHttpOrigin.Clock.Elapsed.TotalMilliseconds, raw.Count));
            }
            x._Raw = raw.ToArray();
            x.Decode();
            return x;
        }

        /// <summary>
        /// Values of a header, compared case-insensitively.
        /// </summary>
        /// <param name="name">Header name.</param>
        /// <returns>Every value received for the name.</returns>
        public List<string> Values(string name)
        {
            List<string> values = new List<string>();
            foreach (KeyValuePair<string, string> kvp in HeaderLines)
            {
                if (String.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase)) values.Add(kvp.Value);
            }
            return values;
        }

        /// <summary>
        /// Clock time when the body byte at <paramref name="bodyOffset"/> arrived.
        /// </summary>
        /// <param name="bodyOffset">Offset into <see cref="Body"/>.</param>
        /// <returns>Elapsed milliseconds on <see cref="RawHttpOrigin.Clock"/>.</returns>
        public double ArrivalOf(int bodyOffset)
        {
            int rawOffset = _BodyToRaw[bodyOffset];
            foreach ((double at, int end) in _Segments)
            {
                if (end > rawOffset) return at;
            }
            return Double.NaN;
        }

        #endregion

        #region Private-Methods

        private void Decode()
        {
            int headEnd = IndexOf(_Raw, "\r\n\r\n", 0);
            if (headEnd < 0)
            {
                FramingError = "no complete response head";
                return;
            }
            string[] lines = Encoding.ASCII.GetString(_Raw, 0, headEnd).Split("\r\n");
            string[] statusLine = lines[0].Split(' ');
            Status = statusLine.Length > 1 ? Int32.Parse(statusLine[1], CultureInfo.InvariantCulture) : 0;
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0) HeaderLines.Add(new KeyValuePair<string, string>(lines[i].Substring(0, colon).Trim(), lines[i].Substring(colon + 1).Trim()));
            }

            int pos = headEnd + 4;
            bool chunked = Values("Transfer-Encoding").Exists(v => v.Contains("chunked", StringComparison.OrdinalIgnoreCase));
            List<byte> body = new List<byte>();
            if (!chunked)
            {
                for (int i = pos; i < _Raw.Length; i++)
                {
                    body.Add(_Raw[i]);
                    _BodyToRaw.Add(i);
                }
                Body = body.ToArray();
                return;
            }

            while (true)
            {
                int lineEnd = IndexOf(_Raw, "\r\n", pos);
                if (lineEnd < 0)
                {
                    FramingError = "chunk size line missing at byte " + pos;
                    break;
                }
                string sizeText = Encoding.ASCII.GetString(_Raw, pos, lineEnd - pos);
                int semi = sizeText.IndexOf(';');
                if (semi >= 0) sizeText = sizeText.Substring(0, semi);
                if (!Int32.TryParse(sizeText.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int size) || size < 0)
                {
                    FramingError = "invalid chunk size '" + Truncate(sizeText) + "' at byte " + pos;
                    break;
                }
                pos = lineEnd + 2;
                if (size == 0)
                {
                    // Trailers (none expected), then the final CRLF.
                    if (IndexOf(_Raw, "\r\n", pos) == pos) ChunkedComplete = true;
                    else FramingError = "missing CRLF after the terminating chunk";
                    break;
                }
                if (pos + size + 2 > _Raw.Length)
                {
                    FramingError = "truncated chunk of " + size + " bytes at byte " + pos;
                    break;
                }
                for (int i = 0; i < size; i++)
                {
                    body.Add(_Raw[pos + i]);
                    _BodyToRaw.Add(pos + i);
                }
                pos += size;
                if (_Raw[pos] != '\r' || _Raw[pos + 1] != '\n')
                {
                    FramingError = "chunk data not followed by CRLF at byte " + pos;
                    break;
                }
                pos += 2;
            }
            Body = body.ToArray();
        }

        private static int IndexOf(byte[] data, string token, int start)
        {
            byte[] t = Encoding.ASCII.GetBytes(token);
            for (int i = start; i <= data.Length - t.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < t.Length; j++)
                {
                    if (data[i + j] != t[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return i;
            }
            return -1;
        }

        private static string Truncate(string s) => s.Length > 40 ? s.Substring(0, 40) + "..." : s;

        #endregion
    }
}
