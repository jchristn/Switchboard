#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Concurrent;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A minimal HTTP/1.1 origin written on raw sockets, so tests control the exact bytes, chunk boundaries, and
    /// timing of a response (the way an LLM server streams tokens). Every response closes the connection.
    /// Routes:
    /// <list type="bullet">
    /// <item><c>GET /sse/{count}/{intervalMs}</c>: chunked <c>text/event-stream</c>, one event per chunk, one per interval.</item>
    /// <item><c>GET /bin/{size}</c>: chunked binary body cut at irregular boundaries (see <see cref="BinaryBody"/>).</item>
    /// <item><c>GET /drop</c> and <c>POST /drop</c>: read the request, then close without answering.</item>
    /// <item><c>GET /stall</c>: chunked response headers, then no body for 5 seconds.</item>
    /// <item>Anything else: <c>200</c> with body <c>ok {method} {path}</c> and <c>Server: BaseHTTP Python/3.15.2</c>.</item>
    /// </list>
    /// </summary>
    public sealed class RawHttpOrigin : IDisposable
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
        /// Requests received other than health checks (<c>GET /</c>).
        /// </summary>
        public int RequestCount => Volatile.Read(ref _RequestCount);

        /// <summary>
        /// Clock shared by origin and test client, for comparing send and arrival times.
        /// </summary>
        public static readonly Stopwatch Clock = Stopwatch.StartNew();

        /// <summary>
        /// Elapsed milliseconds on <see cref="Clock"/> when each SSE event was written and flushed, by event index.
        /// </summary>
        public ConcurrentDictionary<int, double> EventSentAt { get; } = new ConcurrentDictionary<int, double>();

        /// <summary>
        /// The <c>Server</c> header value sent on plain responses.
        /// </summary>
        public const string ServerHeader = "BaseHTTP Python/3.15.2";

        /// <summary>
        /// SSE events written in full by the most recent <c>/sse</c> stream.
        /// </summary>
        public int SseEventsWritten => Volatile.Read(ref _SseEventsWritten);

        /// <summary>
        /// When (on <see cref="Clock"/>, in milliseconds) a write of the most recent <c>/sse</c> stream failed
        /// because the peer closed the connection; -1 while none has.
        /// </summary>
        public double SseWriteFailedAt => Volatile.Read(ref _SseWriteFailedAt);

        /// <summary>
        /// When (on <see cref="Clock"/>, in milliseconds) the peer closed the connection of the most recent
        /// <c>/hold</c> request, which is never answered; -1 while it is still open.
        /// </summary>
        public double HoldClosedAt => Volatile.Read(ref _HoldClosedAt);

        #endregion

        #region Private-Members

        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly bool _DropRequests;
        private int _RequestCount;
        private int _SseEventsWritten;
        private double _SseWriteFailedAt = -1;
        private double _HoldClosedAt = -1;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate on a free test port and start listening.
        /// </summary>
        /// <param name="name">Origin name.</param>
        /// <param name="dropRequests">When true, every request other than a health check is read and then the
        /// connection is closed without a response, like an origin that dies mid-request.</param>
        public RawHttpOrigin(string name, bool dropRequests = false)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            _DropRequests = dropRequests;
            Port = TestPorts.Next();
            _Listener = new TcpListener(IPAddress.Loopback, Port);
            _Listener.Start(512);
            _ = Task.Run(AcceptLoopAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The text of SSE event <paramref name="index"/>, exactly as written: an id, an event name, a retry hint on
        /// the first event, a two-line data field, and a comment heartbeat line.
        /// </summary>
        /// <param name="index">Event index.</param>
        /// <returns>The event text, ending with a blank line.</returns>
        public static string SseEvent(int index)
        {
            return (index == 0 ? "retry: 2500\n" : "")
                + ": ping " + index + "\n"
                + "id: " + index + "\n"
                + "event: token\n"
                + "data: {\"i\":" + index + "}\n"
                + "data: second line " + index + "\n\n";
        }

        /// <summary>
        /// The whole SSE body for <paramref name="count"/> events.
        /// </summary>
        /// <param name="count">Event count.</param>
        /// <returns>Concatenated events.</returns>
        public static string SseBody(int count)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < count; i++) sb.Append(SseEvent(i));
            return sb.ToString();
        }

        /// <summary>
        /// Deterministic binary body of <paramref name="size"/> bytes covering every byte value, including CR and LF.
        /// </summary>
        /// <param name="size">Size in bytes.</param>
        /// <returns>The bytes.</returns>
        public static byte[] BinaryBody(int size)
        {
            byte[] data = new byte[size];
            for (int i = 0; i < size; i++) data[i] = (byte)((i * 31 + 7) % 256);
            return data;
        }

        /// <summary>
        /// Stop listening.
        /// </summary>
        public void Stop()
        {
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _Listener.Stop(); } catch (SocketException) { }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            Stop();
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
                    string path = requestLine.Length > 1 ? requestLine[1] : "/";

                    if (path != "/") Interlocked.Increment(ref _RequestCount);
                    string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

                    if (parts.Length == 3 && parts[0] == "sse")
                    {
                        await SendSseAsync(stream, Int32.Parse(parts[1], CultureInfo.InvariantCulture), Int32.Parse(parts[2], CultureInfo.InvariantCulture)).ConfigureAwait(false);
                    }
                    else if (parts.Length == 2 && parts[0] == "hold")
                    {
                        // Never answer: wait (up to the given time) for the peer to close the connection.
                        Volatile.Write(ref _HoldClosedAt, -1);
                        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(_Cts.Token);
                        limit.CancelAfter(Int32.Parse(parts[1], CultureInfo.InvariantCulture));
                        try
                        {
                            byte[] sink = new byte[256];
                            while (await stream.ReadAsync(sink, 0, sink.Length, limit.Token).ConfigureAwait(false) > 0) { }
                            Volatile.Write(ref _HoldClosedAt, Clock.Elapsed.TotalMilliseconds);
                        }
                        catch (IOException)
                        {
                            Volatile.Write(ref _HoldClosedAt, Clock.Elapsed.TotalMilliseconds);
                        }
                    }
                    else if (parts.Length == 2 && parts[0] == "bin")
                    {
                        await SendBinaryAsync(stream, Int32.Parse(parts[1], CultureInfo.InvariantCulture)).ConfigureAwait(false);
                    }
                    else if (parts.Length == 1 && parts[0] == "stall")
                    {
                        await WriteAsync(stream, Encoding.ASCII.GetBytes(
                            "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n")).ConfigureAwait(false);
                        await Task.Delay(5000, _Cts.Token).ConfigureAwait(false);
                    }
                    else if ((parts.Length == 1 && parts[0] == "drop") || (_DropRequests && path != "/"))
                    {
                        // Read whatever body arrived, then close without a response: the request reached the origin.
                        await Task.Delay(50).ConfigureAwait(false);
                    }
                    else
                    {
                        byte[] body = Encoding.UTF8.GetBytes("ok " + method + " " + path);
                        string headers = "HTTP/1.1 200 OK\r\nServer: " + ServerHeader + "\r\nContent-Type: text/plain\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
                        await WriteAsync(stream, Encoding.ASCII.GetBytes(headers)).ConfigureAwait(false);
                        await WriteAsync(stream, body).ConfigureAwait(false);
                    }
                }
                catch (Exception)
                {
                    // The test client or the gateway went away.
                }
            }
        }

        private async Task SendSseAsync(NetworkStream stream, int count, int intervalMs)
        {
            Volatile.Write(ref _SseEventsWritten, 0);
            Volatile.Write(ref _SseWriteFailedAt, -1);
            await WriteAsync(stream, Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n")).ConfigureAwait(false);
            for (int i = 0; i < count; i++)
            {
                if (i > 0) await Task.Delay(intervalMs).ConfigureAwait(false);
                try
                {
                    await WriteChunkAsync(stream, Encoding.UTF8.GetBytes(SseEvent(i))).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    Volatile.Write(ref _SseWriteFailedAt, Clock.Elapsed.TotalMilliseconds);
                    throw;
                }
                EventSentAt[i] = Clock.Elapsed.TotalMilliseconds;
                Interlocked.Increment(ref _SseEventsWritten);
            }
            // Hold the last event briefly before ending the stream, so a relay that waits for the next read shows.
            await Task.Delay(intervalMs).ConfigureAwait(false);
            await WriteAsync(stream, Encoding.ASCII.GetBytes("0\r\n\r\n")).ConfigureAwait(false);
        }

        private static async Task SendBinaryAsync(NetworkStream stream, int size)
        {
            byte[] data = BinaryBody(size);
            await WriteAsync(stream, Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n")).ConfigureAwait(false);
            int[] sizes = { 1, 7, 2, 4096, 13, 1000, 3 };
            int offset = 0;
            int n = 0;
            while (offset < data.Length)
            {
                int len = Math.Min(sizes[n++ % sizes.Length], data.Length - offset);
                byte[] piece = new byte[len];
                Buffer.BlockCopy(data, offset, piece, 0, len);
                await WriteChunkAsync(stream, piece).ConfigureAwait(false);
                offset += len;
                if (n % 5 == 0) await Task.Delay(5).ConfigureAwait(false);
            }
            await WriteAsync(stream, Encoding.ASCII.GetBytes("0\r\n\r\n")).ConfigureAwait(false);
        }

        private static async Task WriteChunkAsync(NetworkStream stream, byte[] data)
        {
            byte[] head = Encoding.ASCII.GetBytes(data.Length.ToString("x", CultureInfo.InvariantCulture) + "\r\n");
            byte[] frame = new byte[head.Length + data.Length + 2];
            Buffer.BlockCopy(head, 0, frame, 0, head.Length);
            Buffer.BlockCopy(data, 0, frame, head.Length, data.Length);
            frame[frame.Length - 2] = (byte)'\r';
            frame[frame.Length - 1] = (byte)'\n';
            await WriteAsync(stream, frame).ConfigureAwait(false);
        }

        private static async Task WriteAsync(NetworkStream stream, byte[] data)
        {
            await stream.WriteAsync(data, 0, data.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static async Task<string?> ReadHeadAsync(NetworkStream stream)
        {
            byte[] buffer = new byte[1];
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                int read = await stream.ReadAsync(buffer, 0, 1).ConfigureAwait(false);
                if (read <= 0) return null;
                sb.Append((char)buffer[0]);
                if (sb.Length >= 4 && sb[sb.Length - 1] == '\n' && sb[sb.Length - 2] == '\r' && sb[sb.Length - 3] == '\n' && sb[sb.Length - 4] == '\r')
                    return sb.ToString();
                if (sb.Length > 65536) return null;
            }
        }

        #endregion
    }
}
