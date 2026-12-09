#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP/1.1 origin on raw sockets that answers each path with a <see cref="ScriptedResponse"/> the test maps, so
    /// tests control the exact bytes, framing, and chunk boundaries of every response. It records the request head of
    /// every request by path. A request body (Content-Length) is read and discarded. A HEAD request gets the head only.
    /// Every response closes the connection. Health checks (<c>GET /</c>) answer <c>200 ok</c>; unmapped paths answer
    /// <c>404</c>.
    /// </summary>
    public sealed class ScriptedOrigin : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Origin name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Port on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        #endregion

        #region Private-Members

        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, Func<string, ScriptedResponse>> _Routes = new ConcurrentDictionary<string, Func<string, ScriptedResponse>>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, int> _Counts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _Heads = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate on a free test port and start listening.
        /// </summary>
        /// <param name="name">Origin name.</param>
        public ScriptedOrigin(string name)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Port = TestPorts.Next();
            _Listener = new TcpListener(IPAddress.Loopback, Port);
            _Listener.Start(512);
            _ = Task.Run(AcceptLoopAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Answer a path (without query) with a fixed response.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="response">Response.</param>
        public void Map(string path, ScriptedResponse response)
        {
            _Routes[path] = _ => response;
        }

        /// <summary>
        /// Answer a path (without query) with a response built from the request head.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="build">Builds the response from the request head (request line and headers).</param>
        public void Map(string path, Func<string, ScriptedResponse> build)
        {
            _Routes[path] = build;
        }

        /// <summary>
        /// Requests received for a path.
        /// </summary>
        /// <param name="path">Path, without query.</param>
        /// <returns>Count.</returns>
        public int Count(string path)
        {
            return _Counts.TryGetValue(path, out int n) ? n : 0;
        }

        /// <summary>
        /// The value of a header in the most recent request for a path, or null.
        /// </summary>
        /// <param name="path">Path, without query.</param>
        /// <param name="header">Header name.</param>
        /// <returns>The value, or null.</returns>
        public string? LastHeader(string path, string header)
        {
            return _Heads.TryGetValue(path, out string? head) ? HeaderValue(head, header) : null;
        }

        /// <summary>
        /// The value of a header in a request head, or null.
        /// </summary>
        /// <param name="head">Request head.</param>
        /// <param name="header">Header name.</param>
        /// <returns>The value, or null.</returns>
        public static string? HeaderValue(string head, string header)
        {
            foreach (string line in head.Split("\r\n"))
            {
                int colon = line.IndexOf(':');
                if (colon > 0 && line.Substring(0, colon).Trim().Equals(header, StringComparison.OrdinalIgnoreCase))
                    return line.Substring(colon + 1).Trim();
            }
            return null;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _Listener.Stop(); } catch (SocketException) { }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task AcceptLoopAsync()
        {
            while (!_Cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _Listener.AcceptTcpClientAsync(_Cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    NetworkStream stream = client.GetStream();
                    string? head = await ReadHeadAsync(stream).ConfigureAwait(false);
                    if (head == null) return;
                    string[] requestLine = head.Split("\r\n")[0].Split(' ');
                    string method = requestLine[0];
                    string path = (requestLine.Length > 1 ? requestLine[1] : "/").Split('?')[0];

                    string? contentLength = HeaderValue(head, "Content-Length");
                    if (contentLength != null && Int64.TryParse(contentLength, NumberStyles.None, CultureInfo.InvariantCulture, out long length) && length > 0)
                        await DiscardAsync(stream, length).ConfigureAwait(false);

                    if (path == "/" && method == "GET")
                    {
                        await WriteAsync(stream, ScriptedResponse.Text(200, "text/plain", "ok"), false).ConfigureAwait(false);
                        return;
                    }

                    _Counts.AddOrUpdate(path, 1, (k, v) => v + 1);
                    _Heads[path] = head;
                    ScriptedResponse response = _Routes.TryGetValue(path, out Func<string, ScriptedResponse>? build)
                        ? build(head)
                        : ScriptedResponse.Text(404, "text/plain", "not mapped");
                    await WriteAsync(stream, response, method == "HEAD").ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The gateway went away.
                }
            }
        }

        private static async Task WriteAsync(NetworkStream stream, ScriptedResponse r, bool headOnly)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(r.Status.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(Reason(r.Status)).Append("\r\n");
            foreach (KeyValuePair<string, string> h in r.Headers) sb.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");
            long total = 0;
            if (r.Writer != null) total = r.WriterLength;
            else foreach (byte[] p in r.Pieces) total += p.Length;
            bool bodyless = r.Status == 204 || r.Status == 304 || r.Status < 200;
            if (r.Chunked) sb.Append("Transfer-Encoding: chunked\r\n");
            else if (!r.OmitContentLength && !bodyless) sb.Append("Content-Length: ").Append(total.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] headBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(headBytes).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
            if (headOnly || bodyless) return;

            if (r.Writer != null)
            {
                await r.Writer(stream).ConfigureAwait(false);
            }
            else if (r.Chunked && r.ChunkSource != null)
            {
                await r.ChunkSource(async piece =>
                {
                    if (piece.Length == 0) return;
                    byte[] size = Encoding.ASCII.GetBytes(piece.Length.ToString("x", CultureInfo.InvariantCulture) + "\r\n");
                    await stream.WriteAsync(size).ConfigureAwait(false);
                    await stream.WriteAsync(piece).ConfigureAwait(false);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n")).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }).ConfigureAwait(false);
                await stream.WriteAsync(Encoding.ASCII.GetBytes("0\r\n\r\n")).ConfigureAwait(false);
            }
            else if (r.Chunked)
            {
                for (int i = 0; i < r.Pieces.Count; i++)
                {
                    if (i > 0 && r.PieceDelayMs > 0) await Task.Delay(r.PieceDelayMs).ConfigureAwait(false);
                    byte[] piece = r.Pieces[i];
                    if (piece.Length == 0) continue;
                    byte[] size = Encoding.ASCII.GetBytes(piece.Length.ToString("x", CultureInfo.InvariantCulture) + "\r\n");
                    await stream.WriteAsync(size).ConfigureAwait(false);
                    await stream.WriteAsync(piece).ConfigureAwait(false);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n")).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
                await stream.WriteAsync(Encoding.ASCII.GetBytes("0\r\n\r\n")).ConfigureAwait(false);
            }
            else
            {
                foreach (byte[] piece in r.Pieces) await stream.WriteAsync(piece).ConfigureAwait(false);
            }
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static async Task<string?> ReadHeadAsync(NetworkStream stream)
        {
            StringBuilder sb = new StringBuilder();
            byte[] one = new byte[1];
            while (true)
            {
                int read = await stream.ReadAsync(one.AsMemory(0, 1)).ConfigureAwait(false);
                if (read <= 0) return null;
                sb.Append((char)one[0]);
                int n = sb.Length;
                if (n >= 4 && sb[n - 1] == '\n' && sb[n - 2] == '\r' && sb[n - 3] == '\n' && sb[n - 4] == '\r')
                    return sb.ToString(0, n - 4);
                if (n > 65536) return null;
            }
        }

        private static async Task DiscardAsync(NetworkStream stream, long length)
        {
            byte[] buffer = new byte[65536];
            long left = length;
            while (left > 0)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left))).ConfigureAwait(false);
                if (read <= 0) throw new IOException("body ended early");
                left -= read;
            }
        }

        private static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 302: return "Found";
                case 304: return "Not Modified";
                case 404: return "Not Found";
                case 503: return "Service Unavailable";
                default: return "Status";
            }
        }

        #endregion
    }
}
