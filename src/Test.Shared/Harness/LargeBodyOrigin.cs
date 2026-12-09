#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP/1.1 origin on raw sockets for large-body tests: bodies are generated and checked from
    /// <see cref="PatternByte"/> without holding them in memory, and the timing of every response is controlled.
    /// Every response closes the connection. Routes (sizes in bytes):
    /// <list type="bullet">
    /// <item><c>GET /sized/{size}</c>: the pattern with a Content-Length.</item>
    /// <item><c>GET /gated/{size}</c>: half the body, then waits for <see cref="ReleaseGate"/> (at most 15 seconds),
    /// then the rest.</item>
    /// <item><c>GET /paced/{size}/{pieces}/{intervalMs}</c>: the body in equal pieces, one per interval.</item>
    /// <item><c>GET /truncated/{size}</c>: declares the size, sends half, closes.</item>
    /// <item><c>GET /stalled/{size}</c>: declares the size, sends half, sends nothing more for 5 seconds.</item>
    /// <item><c>GET /text/{size}</c>: compressible <c>text/plain</c> (see <see cref="TextByte"/>).</item>
    /// <item><c>GET /cacheable/{size}</c>: the pattern with <c>Cache-Control: max-age=60</c>.</item>
    /// <item>Any method on a path under <c>/echo</c> (bodies up to 32 MiB): answers the body it received, byte for byte,
    /// with <c>X-Got-Content-Length</c>, <c>X-Got-Content-Type</c>, and <c>X-Got-Content-Encoding</c> (each <c>-</c> when
    /// absent) and <c>X-Got-Chunked</c>.</item>
    /// <item>Any other method, or a path under <c>/upload</c>: reads the body (Content-Length or chunked), counting
    /// it in <see cref="UploadBytesReceived"/> and checking it against the pattern, then answers
    /// <c>received {bytes} ok</c> (or <c>mismatch</c>).</item>
    /// <item>With <c>failStatus</c> set, every request other than a health check reads its body and answers that
    /// status with a body of <c>failBodySize</c> pattern bytes.</item>
    /// </list>
    /// Health checks (<c>GET /</c>) answer <c>200 ok</c>.
    /// </summary>
    public sealed class LargeBodyOrigin : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Origin name, also sent as the <c>X-Origin</c> response header.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Port on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Requests received other than health checks.
        /// </summary>
        public int RequestCount => Volatile.Read(ref _RequestCount);

        /// <summary>
        /// Body bytes received by the current or most recent upload, updated as they arrive.
        /// </summary>
        public long UploadBytesReceived => Interlocked.Read(ref _UploadBytesReceived);

        /// <summary>
        /// Uploads whose whole body arrived (and were answered).
        /// </summary>
        public int CompletedUploads => Volatile.Read(ref _CompletedUploads);

        /// <summary>
        /// The Content-Length header of the most recent upload, or null when it had none.
        /// </summary>
        public string? LastUploadContentLength => Volatile.Read(ref _LastUploadContentLength);

        /// <summary>
        /// True when the most recent upload was chunked.
        /// </summary>
        public bool LastUploadChunked => Volatile.Read(ref _LastUploadChunked);

        /// <summary>
        /// The Content-Encoding header of the most recent upload, or null.
        /// </summary>
        public string? LastUploadContentEncoding => Volatile.Read(ref _LastUploadContentEncoding);


        #endregion

        #region Private-Members

        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly int _FailStatus;
        private readonly int _FailBodySize;
        private readonly TaskCompletionSource<bool> _Gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _RequestCount;
        private long _UploadBytesReceived;
        private int _CompletedUploads;
        private string? _LastUploadContentLength;
        private bool _LastUploadChunked;
        private string? _LastUploadContentEncoding;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate on a free test port and start listening.
        /// </summary>
        /// <param name="name">Origin name.</param>
        /// <param name="failStatus">When above 0, the status every request other than a health check gets.</param>
        /// <param name="failBodySize">Body size for <paramref name="failStatus"/> responses.</param>
        public LargeBodyOrigin(string name, int failStatus = 0, int failBodySize = 0)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            _FailStatus = failStatus;
            _FailBodySize = failBodySize;
            Port = TestPorts.Next();
            _Listener = new TcpListener(IPAddress.Loopback, Port);
            _Listener.Start(512);
            _ = Task.Run(AcceptLoopAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The byte at <paramref name="position"/> of every generated and expected body: a hash of the position, so
        /// bodies do not compress and any shift or gap is detected.
        /// </summary>
        /// <param name="position">Position in the body.</param>
        /// <returns>The byte.</returns>
        public static byte PatternByte(long position)
        {
            ulong x = (ulong)position * 0x9E3779B97F4A7C15UL;
            x ^= x >> 29;
            x *= 0xBF58476D1CE4E5B9UL;
            x ^= x >> 32;
            return (byte)x;
        }

        /// <summary>
        /// Fill <paramref name="buffer"/> with the pattern starting at <paramref name="position"/>.
        /// </summary>
        /// <param name="buffer">Buffer.</param>
        /// <param name="count">Bytes to fill.</param>
        /// <param name="position">Body position of the first byte.</param>
        public static void FillPattern(byte[] buffer, int count, long position)
        {
            for (int i = 0; i < count; i++) buffer[i] = PatternByte(position + i);
        }

        /// <summary>
        /// The byte at <paramref name="position"/> of a <c>/text</c> body: repeated words, which compress well.
        /// </summary>
        /// <param name="position">Position in the body.</param>
        /// <returns>The byte.</returns>
        public static byte TextByte(long position)
        {
            const string text = "large body relay through the gateway keeps every byte in order. ";
            return (byte)text[(int)(position % text.Length)];
        }

        /// <summary>
        /// Let a waiting <c>/gated</c> response send its second half.
        /// </summary>
        public void ReleaseGate()
        {
            _Gate.TrySetResult(true);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Gate.TrySetResult(true);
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
                    BufferedReader reader = new BufferedReader(stream);
                    string? head = await reader.ReadHeadAsync().ConfigureAwait(false);
                    if (head == null) return;
                    string[] lines = head.Split("\r\n");
                    string[] requestLine = lines[0].Split(' ');
                    string method = requestLine[0];
                    string path = requestLine.Length > 1 ? requestLine[1] : "/";
                    string? contentLength = Header(lines, "Content-Length");
                    bool chunked = (Header(lines, "Transfer-Encoding") ?? "").IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (path == "/")
                    {
                        await WriteSimpleAsync(stream, 200, "ok").ConfigureAwait(false);
                        return;
                    }

                    Interlocked.Increment(ref _RequestCount);
                    string[] parts = path.Split('?')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);

                    if (_FailStatus > 0)
                    {
                        await ReadBodyAsync(reader, contentLength, chunked, lines).ConfigureAwait(false);
                        await WritePatternAsync(stream, _FailStatus, _FailBodySize, _FailBodySize, null).ConfigureAwait(false);
                        return;
                    }

                    if (parts.Length >= 1 && parts[0] == "echo")
                    {
                        await EchoAsync(stream, reader, contentLength, chunked, lines).ConfigureAwait(false);
                        return;
                    }

                    if (method == "GET" && parts.Length >= 2 && parts[0] != "upload")
                    {
                        long size = Int64.Parse(parts[1], CultureInfo.InvariantCulture);
                        switch (parts[0])
                        {
                            case "sized":
                                await WritePatternAsync(stream, 200, size, size, null).ConfigureAwait(false);
                                return;
                            case "cacheable":
                                await WritePatternAsync(stream, 200, size, size, "Cache-Control: max-age=60\r\n").ConfigureAwait(false);
                                return;
                            case "gated":
                                await WriteHeadAsync(stream, 200, size, "application/octet-stream", null).ConfigureAwait(false);
                                await WriteRangeAsync(stream, 0, size / 2, false).ConfigureAwait(false);
                                await Task.WhenAny(_Gate.Task, Task.Delay(15000)).ConfigureAwait(false);
                                await WriteRangeAsync(stream, size / 2, size - size / 2, false).ConfigureAwait(false);
                                return;
                            case "paced":
                                {
                                    int pieces = Int32.Parse(parts[2], CultureInfo.InvariantCulture);
                                    int interval = Int32.Parse(parts[3], CultureInfo.InvariantCulture);
                                    await WriteHeadAsync(stream, 200, size, "application/octet-stream", null).ConfigureAwait(false);
                                    long piece = size / pieces;
                                    long offset = 0;
                                    for (int i = 0; i < pieces; i++)
                                    {
                                        if (i > 0) await Task.Delay(interval).ConfigureAwait(false);
                                        long len = i == pieces - 1 ? size - offset : piece;
                                        await WriteRangeAsync(stream, offset, len, false).ConfigureAwait(false);
                                        offset += len;
                                    }
                                    return;
                                }
                            case "truncated":
                                await WriteHeadAsync(stream, 200, size, "application/octet-stream", null).ConfigureAwait(false);
                                await WriteRangeAsync(stream, 0, size / 2, false).ConfigureAwait(false);
                                return;
                            case "stalled":
                                await WriteHeadAsync(stream, 200, size, "application/octet-stream", null).ConfigureAwait(false);
                                await WriteRangeAsync(stream, 0, size / 2, false).ConfigureAwait(false);
                                await Task.Delay(5000).ConfigureAwait(false);
                                return;
                            case "text":
                                await WriteHeadAsync(stream, 200, size, "text/plain", null).ConfigureAwait(false);
                                await WriteRangeAsync(stream, 0, size, true).ConfigureAwait(false);
                                return;
                        }
                    }

                    // An upload.
                    Volatile.Write(ref _LastUploadContentLength, contentLength);
                    Volatile.Write(ref _LastUploadChunked, chunked);
                    Volatile.Write(ref _LastUploadContentEncoding, Header(lines, "Content-Encoding"));
                    (long received, bool matches) = await ReadBodyAsync(reader, contentLength, chunked, lines).ConfigureAwait(false);
                    Interlocked.Increment(ref _CompletedUploads);
                    await WriteSimpleAsync(stream, 200, "received " + received.ToString(CultureInfo.InvariantCulture) + (matches ? " ok" : " mismatch")).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The gateway or the test client went away.
                }
            }
        }

        private async Task<(long Received, bool Matches)> ReadBodyAsync(BufferedReader reader, string? contentLength, bool chunked, string[] lines)
        {
            Interlocked.Exchange(ref _UploadBytesReceived, 0);
            long received = 0;
            bool matches = true;
            byte[] buffer = new byte[65536];

            async Task ConsumeAsync(long count)
            {
                long left = count;
                while (left > 0)
                {
                    int read = await reader.ReadAsync(buffer, (int)Math.Min(buffer.Length, left)).ConfigureAwait(false);
                    if (read <= 0) throw new IOException("body ended early");
                    for (int i = 0; i < read; i++)
                    {
                        if (buffer[i] != PatternByte(received + i)) matches = false;
                    }
                    received += read;
                    left -= read;
                    Interlocked.Add(ref _UploadBytesReceived, read);
                }
            }

            if (chunked)
            {
                while (true)
                {
                    string? sizeLine = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (sizeLine == null) throw new IOException("chunked body ended early");
                    long size = Int64.Parse(sizeLine.Split(';')[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    if (size == 0)
                    {
                        while (!String.IsNullOrEmpty(await reader.ReadLineAsync().ConfigureAwait(false))) { }
                        break;
                    }
                    await ConsumeAsync(size).ConfigureAwait(false);
                    await reader.ReadLineAsync().ConfigureAwait(false);
                }
            }
            else if (contentLength != null)
            {
                await ConsumeAsync(Int64.Parse(contentLength, CultureInfo.InvariantCulture)).ConfigureAwait(false);
            }

            return (received, matches);
        }

        private async Task EchoAsync(NetworkStream stream, BufferedReader reader, string? contentLength, bool chunked, string[] lines)
        {
            const int maxEcho = 32 * 1024 * 1024;
            MemoryStream body = new MemoryStream();
            byte[] buffer = new byte[65536];

            async Task CopyAsync(long count)
            {
                if (body.Length + count > maxEcho) throw new IOException("echo body too large");
                long left = count;
                while (left > 0)
                {
                    int read = await reader.ReadAsync(buffer, (int)Math.Min(buffer.Length, left)).ConfigureAwait(false);
                    if (read <= 0) throw new IOException("body ended early");
                    body.Write(buffer, 0, read);
                    left -= read;
                }
            }

            if (chunked)
            {
                while (true)
                {
                    string? sizeLine = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (sizeLine == null) throw new IOException("chunked body ended early");
                    long size = Int64.Parse(sizeLine.Split(';')[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    if (size == 0)
                    {
                        while (!String.IsNullOrEmpty(await reader.ReadLineAsync().ConfigureAwait(false))) { }
                        break;
                    }
                    await CopyAsync(size).ConfigureAwait(false);
                    await reader.ReadLineAsync().ConfigureAwait(false);
                }
            }
            else if (contentLength != null)
            {
                await CopyAsync(Int64.Parse(contentLength, CultureInfo.InvariantCulture)).ConfigureAwait(false);
            }

            Interlocked.Increment(ref _CompletedUploads);
            string extra = "X-Got-Content-Length: " + (contentLength ?? "-") + "\r\n"
                + "X-Got-Content-Type: " + (Header(lines, "Content-Type") ?? "-") + "\r\n"
                + "X-Got-Content-Encoding: " + (Header(lines, "Content-Encoding") ?? "-") + "\r\n"
                + "X-Got-Chunked: " + (chunked ? "yes" : "no") + "\r\n";
            byte[] payload = body.ToArray();
            await WriteHeadAsync(stream, 200, payload.Length, "application/octet-stream", extra).ConfigureAwait(false);
            await stream.WriteAsync(payload, 0, payload.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private async Task WritePatternAsync(NetworkStream stream, int status, long declared, long size, string? extraHeaders)
        {
            await WriteHeadAsync(stream, status, declared, "application/octet-stream", extraHeaders).ConfigureAwait(false);
            await WriteRangeAsync(stream, 0, size, false).ConfigureAwait(false);
        }

        private async Task WriteHeadAsync(NetworkStream stream, int status, long contentLength, string contentType, string? extraHeaders)
        {
            string head = "HTTP/1.1 " + status + " " + Reason(status) + "\r\n"
                + "Content-Type: " + contentType + "\r\n"
                + "Content-Length: " + contentLength.ToString(CultureInfo.InvariantCulture) + "\r\n"
                + "X-Origin: " + Name + "\r\n"
                + (extraHeaders ?? "")
                + "Connection: close\r\n\r\n";
            byte[] bytes = Encoding.ASCII.GetBytes(head);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }

        private static async Task WriteRangeAsync(NetworkStream stream, long offset, long count, bool text)
        {
            byte[] buffer = new byte[65536];
            long written = 0;
            while (written < count)
            {
                int len = (int)Math.Min(buffer.Length, count - written);
                long position = offset + written;
                if (text)
                {
                    for (int i = 0; i < len; i++) buffer[i] = TextByte(position + i);
                }
                else
                {
                    FillPattern(buffer, len, position);
                }
                await stream.WriteAsync(buffer, 0, len).ConfigureAwait(false);
                written += len;
            }
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private async Task WriteSimpleAsync(NetworkStream stream, int status, string body)
        {
            byte[] payload = Encoding.UTF8.GetBytes(body);
            await WriteHeadAsync(stream, status, payload.Length, "text/plain", null).ConfigureAwait(false);
            await stream.WriteAsync(payload, 0, payload.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static string? Header(string[] lines, string name)
        {
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0 && String.Equals(lines[i].Substring(0, colon).Trim(), name, StringComparison.OrdinalIgnoreCase))
                    return lines[i].Substring(colon + 1).Trim();
            }
            return null;
        }

        private static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 500: return "Internal Server Error";
                case 502: return "Bad Gateway";
                case 503: return "Service Unavailable";
                default: return "Status";
            }
        }

        #endregion

        #region Private-Classes

        private sealed class BufferedReader
        {
            private readonly NetworkStream _Stream;
            private readonly byte[] _Buffer = new byte[65536];
            private int _Offset;
            private int _Count;

            public BufferedReader(NetworkStream stream)
            {
                _Stream = stream;
            }

            public async Task<string?> ReadHeadAsync()
            {
                StringBuilder sb = new StringBuilder();
                while (true)
                {
                    int b = await ReadByteAsync().ConfigureAwait(false);
                    if (b < 0) return null;
                    sb.Append((char)b);
                    int n = sb.Length;
                    if (n >= 4 && sb[n - 1] == '\n' && sb[n - 2] == '\r' && sb[n - 3] == '\n' && sb[n - 4] == '\r')
                        return sb.ToString(0, n - 4);
                    if (n > 65536) return null;
                }
            }

            public async Task<string?> ReadLineAsync()
            {
                StringBuilder sb = new StringBuilder();
                while (true)
                {
                    int b = await ReadByteAsync().ConfigureAwait(false);
                    if (b < 0) return sb.Length > 0 ? sb.ToString() : null;
                    if (b == '\n')
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] == '\r') sb.Length--;
                        return sb.ToString();
                    }
                    sb.Append((char)b);
                }
            }

            public async Task<int> ReadAsync(byte[] target, int count)
            {
                if (_Count == 0 && !await FillAsync().ConfigureAwait(false)) return 0;
                int n = Math.Min(count, _Count);
                Buffer.BlockCopy(_Buffer, _Offset, target, 0, n);
                _Offset += n;
                _Count -= n;
                return n;
            }

            private async Task<int> ReadByteAsync()
            {
                if (_Count == 0 && !await FillAsync().ConfigureAwait(false)) return -1;
                _Count--;
                return _Buffer[_Offset++];
            }

            private async Task<bool> FillAsync()
            {
                _Offset = 0;
                _Count = await _Stream.ReadAsync(_Buffer, 0, _Buffer.Length).ConfigureAwait(false);
                return _Count > 0;
            }
        }

        #endregion
    }
}
