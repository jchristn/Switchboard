#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP/1.1 origin on raw sockets (optionally TLS) that answers before it has read the request body. The last two
    /// path segments choose what it does, whatever comes before them:
    /// <list type="bullet">
    /// <item><c>/close/{status}-{size}</c>: answers with a body of <c>size</c> bytes after the request head, then closes the
    /// connection without reading the request body (the kernel then sends a reset).</item>
    /// <item><c>/keep/{status}-{size}</c>: the same answer without <c>Connection: close</c>, and the connection stays open
    /// with nothing read from it for 200 ms; then the body is read, as far as it arrives.</item>
    /// <item><c>/stuck/{status}-{size}</c>: as <c>keep</c>, but nothing is ever read.</item>
    /// <item><c>/read/{status}-{size}</c>: answers early, then reads the whole body, then finishes the response.</item>
    /// <item><c>/interim/{status}-{size}</c>: sends <c>100 Continue</c> and <c>103 Early Hints</c>, reads the whole body, then
    /// answers and keeps the connection.</item>
    /// <item><c>/late/{status}-{size}</c>: reads the whole body, then answers and keeps the connection.</item>
    /// <item><c>/none/{reads}-0</c>: reads that many bytes of the body, then closes without any response.</item>
    /// <item><c>/partial/{status}-{size}</c>: sends only the start of a status line, then closes.</item>
    /// </list>
    /// Health checks (<c>GET /</c>) answer <c>200 ok</c>. Thread-safe.
    /// </summary>
    public sealed class EarlyResponseOrigin : IDisposable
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

        /// <summary>
        /// Requests received other than health checks.
        /// </summary>
        public int RequestCount => Volatile.Read(ref _RequestCount);

        /// <summary>
        /// Connections that carried a request other than a health check.
        /// </summary>
        public int ConnectionCount => Volatile.Read(ref _ConnectionCount);

        /// <summary>
        /// Request bodies that arrived whole, with every byte as the test client sends it.
        /// </summary>
        public int CompleteBodies => Volatile.Read(ref _CompleteBodies);

        /// <summary>
        /// Connections on which another request head arrived after a request whose body was not finished.
        /// </summary>
        public int UnfinishedReuse => Volatile.Read(ref _UnfinishedReuse);

        #endregion

        #region Private-Members

        private readonly TcpListener _Listener;
        private readonly X509Certificate2? _Certificate;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private int _RequestCount = 0;
        private int _ConnectionCount = 0;
        private int _CompleteBodies = 0;
        private int _UnfinishedReuse = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start on a free test port.
        /// </summary>
        /// <param name="name">Origin name.</param>
        /// <param name="certificate">Server certificate with its private key; null for cleartext.</param>
        public EarlyResponseOrigin(string name, X509Certificate2? certificate = null)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            _Certificate = certificate;
            Port = TestPorts.Next();
            _Listener = new TcpListener(IPAddress.Loopback, Port);
            _Listener.Start(512);
            _ = Task.Run(AcceptLoopAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The response body of a given size.
        /// </summary>
        /// <param name="size">Size in bytes.</param>
        /// <returns>The body.</returns>
        public static string ResponseBody(int size)
        {
            StringBuilder sb = new StringBuilder(size);
            for (int i = 0; i < size; i++) sb.Append((char)('a' + (i % 26)));
            return sb.ToString();
        }

        /// <summary>
        /// The byte of a request body at an offset.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <returns>The byte; never a letter or control character, so a request head in a body stands out.</returns>
        public static byte RequestByte(long offset)
        {
            return (byte)(128 + (offset % 127));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Cts.Cancel();
            _Listener.Stop();
        }

        #endregion

        #region Private-Methods

        private async Task AcceptLoopAsync()
        {
            while (!_Cts.IsCancellationRequested)
            {
                Socket socket;
                try
                {
                    socket = await _Listener.AcceptSocketAsync(_Cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }
                _ = Task.Run(() => ServeAsync(socket));
            }
        }

        private async Task ServeAsync(Socket socket)
        {
            try
            {
                using NetworkStream network = new NetworkStream(socket, true);
                Stream stream = network;
                if (_Certificate != null)
                {
                    SslStream ssl = new SslStream(network, false);
                    await ssl.AuthenticateAsServerAsync(_Certificate).ConfigureAwait(false);
                    stream = ssl;
                }

                bool counted = false;
                while (true)
                {
                    string? head = await ReadHeadAsync(stream).ConfigureAwait(false);
                    if (head == null) return;
                    string[] lines = head.Split("\r\n");
                    string path = lines[0].Split(' ')[1];
                    if (path == "/")
                    {
                        await WriteAsync(stream, "HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok").ConfigureAwait(false);
                        continue;
                    }

                    Interlocked.Increment(ref _RequestCount);
                    if (!counted) Interlocked.Increment(ref _ConnectionCount);
                    counted = true;

                    string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    string action = segments[segments.Length - 2];
                    string[] numbers = segments[segments.Length - 1].Split('-');
                    int status = Int32.Parse(numbers[0], CultureInfo.InvariantCulture);
                    int size = Int32.Parse(numbers[1], CultureInfo.InvariantCulture);

                    switch (action)
                    {
                        case "close":
                            await WriteAsync(stream, Head(status, size, true) + ResponseBody(size)).ConfigureAwait(false);
                            return;
                        case "keep":
                            await WriteAsync(stream, Head(status, size, false) + ResponseBody(size)).ConfigureAwait(false);
                            await Task.Delay(200, _Cts.Token).ConfigureAwait(false);
                            // A body that arrives whole leaves the connection free for the next request.
                            if (!await TryReadBodyAsync(stream, lines).ConfigureAwait(false)) return;
                            break;
                        case "stuck":
                            await WriteAsync(stream, Head(status, size, false) + ResponseBody(size)).ConfigureAwait(false);
                            await Task.Delay(60000, _Cts.Token).ConfigureAwait(false);
                            return;
                        case "read":
                            await WriteAsync(stream, Head(status, size, false)).ConfigureAwait(false);
                            await Task.Delay(100, _Cts.Token).ConfigureAwait(false);
                            await ReadBodyAsync(stream, lines).ConfigureAwait(false);
                            await WriteAsync(stream, ResponseBody(size)).ConfigureAwait(false);
                            break;
                        case "interim":
                            await WriteAsync(stream, "HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 103 Early Hints\r\nLink: </x>; rel=preload\r\n\r\n").ConfigureAwait(false);
                            await Task.Delay(50, _Cts.Token).ConfigureAwait(false);
                            await ReadBodyAsync(stream, lines).ConfigureAwait(false);
                            await WriteAsync(stream, Head(status, size, false) + ResponseBody(size)).ConfigureAwait(false);
                            break;
                        case "late":
                            await ReadBodyAsync(stream, lines).ConfigureAwait(false);
                            await WriteAsync(stream, Head(status, size, false) + ResponseBody(size)).ConfigureAwait(false);
                            break;
                        case "none":
                            byte[] some = new byte[Math.Max(1, status)];
                            if (status > 0) await stream.ReadAtLeastAsync(some, status, false).ConfigureAwait(false);
                            return;
                        case "partial":
                            await WriteAsync(stream, "HTTP/1.").ConfigureAwait(false);
                            return;
                        default:
                            await WriteAsync(stream, Head(400, 0, true)).ConfigureAwait(false);
                            return;
                    }
                }
            }
            catch (Exception)
            {
                // The gateway closed the connection, or the origin was disposed.
            }
        }

        private static string Head(int status, int size, bool close)
        {
            return "HTTP/1.1 " + status + " Early\r\nContent-Type: text/plain\r\nX-Early: yes\r\nContent-Length: " + size + "\r\n" + (close ? "Connection: close\r\n" : "") + "\r\n";
        }

        // False when the body never ended. Another request in place of the rest of the body breaks its framing or its bytes.
        private async Task<bool> TryReadBodyAsync(Stream stream, string[] lines)
        {
            try
            {
                if (await ReadBodyAsync(stream, lines).ConfigureAwait(false)) return true;
            }
            catch (FormatException)
            {
            }
            Interlocked.Increment(ref _UnfinishedReuse);
            return false;
        }

        private async Task<bool> ReadBodyAsync(Stream stream, string[] lines)
        {
            bool chunked = lines.Any(l => l.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase));
            string? declared = lines.FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            long offset = 0;
            bool intact = true;
            byte[] buffer = new byte[65536];

            async Task ReadAsync(long count)
            {
                while (count > 0)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count)), _Cts.Token).ConfigureAwait(false);
                    if (read <= 0) throw new IOException("body ended early");
                    for (int i = 0; i < read; i++) intact &= buffer[i] == RequestByte(offset + i);
                    offset += read;
                    count -= read;
                }
            }

            if (chunked)
            {
                while (true)
                {
                    long length = Int64.Parse(await ReadLineAsync(stream).ConfigureAwait(false), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    await ReadAsync(length).ConfigureAwait(false);
                    await ReadLineAsync(stream).ConfigureAwait(false);
                    if (length == 0) break;
                }
            }
            else if (declared != null)
            {
                await ReadAsync(Int64.Parse(declared.Substring(15).Trim(), CultureInfo.InvariantCulture)).ConfigureAwait(false);
            }
            if (intact) Interlocked.Increment(ref _CompleteBodies);
            return intact;
        }

        private static async Task<string> ReadLineAsync(Stream stream)
        {
            StringBuilder sb = new StringBuilder();
            byte[] one = new byte[1];
            while (true)
            {
                if (await stream.ReadAsync(one).ConfigureAwait(false) <= 0) throw new IOException("ended in a line");
                if (one[0] == '\n') return sb.ToString().TrimEnd('\r');
                sb.Append((char)one[0]);
            }
        }

        private static async Task<string?> ReadHeadAsync(Stream stream)
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                string line;
                try
                {
                    line = await ReadLineAsync(stream).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    return null;
                }
                if (line.Length == 0) return sb.ToString();
                sb.Append(line).Append("\r\n");
            }
        }

        private static async Task WriteAsync(Stream stream, string text)
        {
            await stream.WriteAsync(Encoding.Latin1.GetBytes(text)).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        #endregion
    }
}
