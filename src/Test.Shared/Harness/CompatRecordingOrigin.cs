namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An HTTP/1.1 origin on raw sockets for the Compat suite. It records every request it receives (other than
    /// <c>GET /</c> health checks) exactly as parsed from the wire, and answers with fixed bytes chosen by the last path
    /// segment, so the response a client sees through the gateway can be compared with a golden. Connections are kept
    /// alive unless the request asks to close them. Responses by last path segment:
    /// <list type="bullet">
    /// <item><c>sse</c>: chunked <c>text/event-stream</c> with the events of <see cref="SseBody"/>, one chunk per event.</item>
    /// <item><c>chunked</c>: chunked <c>text/plain</c> body <see cref="ChunkedBody"/> in three chunks.</item>
    /// <item><c>cacheable...</c>: <c>Cache-Control: public, max-age=300</c> and an <c>ETag</c>, body as the default.</item>
    /// <item><c>slow</c>: the default response after <see cref="SlowDelayMs"/>.</item>
    /// <item><c>fail-once...</c>: <c>503</c> the first time any recording origin in the process sees a target, then the
    /// default response (so a retry on another origin succeeds).</item>
    /// <item><c>big</c>: <c>text/plain</c> body <see cref="BigBody"/> (4096 bytes of text) with a <c>Content-Length</c>.</item>
    /// <item><c>ws</c> with <c>Upgrade: websocket</c>: <c>101</c>, then one text frame <c>echo:</c> plus the payload of
    /// the first client frame.</item>
    /// <item>Anything else: <c>200</c> with <see cref="DefaultBody"/>.</item>
    /// </list>
    /// Every response carries <c>X-Origin-Name</c>, and keep-alive responses carry <c>Connection: keep-alive</c> and
    /// <c>Keep-Alive: timeout=30</c>, so hop-by-hop handling shows in the goldens. Thread safe.
    /// </summary>
    public sealed class CompatRecordingOrigin : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Origin name, sent in <c>X-Origin-Name</c> and in default bodies.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Port on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Milliseconds the <c>slow</c> path waits before answering. Default 3000.
        /// </summary>
        public int SlowDelayMs { get; set; } = 3000;

        #endregion

        #region Private-Members

        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly ConcurrentQueue<CompatHttpMessage> _Requests = new ConcurrentQueue<CompatHttpMessage>();
        private static readonly ConcurrentDictionary<string, int> _FailOnce = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start listening on a free test port.
        /// </summary>
        /// <param name="name">Origin name.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="name"/> is null.</exception>
        public CompatRecordingOrigin(string name)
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
        /// The default response body for a request.
        /// </summary>
        /// <param name="origin">Origin name.</param>
        /// <param name="method">Request method.</param>
        /// <param name="target">Request target (path and query) as the origin received it.</param>
        /// <param name="bodyLength">Request body length the origin received.</param>
        /// <returns>The JSON body text.</returns>
        public static string DefaultBody(string origin, string method, string target, int bodyLength)
        {
            return "{\"origin\":\"" + origin + "\",\"method\":\"" + method + "\",\"target\":\"" + target + "\",\"bodyLength\":" + bodyLength + "}";
        }

        /// <summary>
        /// The body of the <c>sse</c> path: three events with ids, event names, a retry hint, a comment, and a two-line
        /// data field.
        /// </summary>
        /// <returns>The event stream text.</returns>
        public static string SseBody()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < 3; i++) sb.Append(SseEvent(i));
            return sb.ToString();
        }

        /// <summary>
        /// The body of the <c>chunked</c> path.
        /// </summary>
        /// <returns>The text.</returns>
        public static string ChunkedBody()
        {
            return "part-1;part-2;part-3";
        }

        /// <summary>
        /// The body of the <c>big</c> path: 4096 bytes of compressible text.
        /// </summary>
        /// <returns>The text.</returns>
        public static string BigBody()
        {
            StringBuilder sb = new StringBuilder();
            int line = 0;
            while (sb.Length < 4096) sb.Append("line ").Append(line++.ToString("D4", CultureInfo.InvariantCulture)).Append(" of the compressible body\n");
            return sb.ToString(0, 4096);
        }

        /// <summary>
        /// Requests recorded so far whose target starts with a prefix, in arrival order.
        /// </summary>
        /// <param name="targetPrefix">Path prefix.</param>
        /// <returns>The requests.</returns>
        public List<CompatHttpMessage> Recorded(string targetPrefix)
        {
            return _Requests.Where(r => r.Target.StartsWith(targetPrefix, StringComparison.Ordinal)).ToList();
        }

        /// <summary>
        /// Wait until at least <paramref name="count"/> requests whose target starts with a prefix were recorded.
        /// </summary>
        /// <param name="targetPrefix">Path prefix.</param>
        /// <param name="count">Requests wanted.</param>
        /// <param name="timeoutMs">Longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The requests recorded when the wait ended (possibly fewer).</returns>
        public async Task<List<CompatHttpMessage>> WaitForAsync(string targetPrefix, int count, int timeoutMs, CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            List<CompatHttpMessage> found = Recorded(targetPrefix);
            while (found.Count < count && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25, token).ConfigureAwait(false);
                found = Recorded(targetPrefix);
            }
            return found;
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

        private static string SseEvent(int index)
        {
            return (index == 0 ? "retry: 2500\n" : "")
                + ": comment " + index + "\n"
                + "id: " + index + "\n"
                + "event: update\n"
                + "data: {\"i\":" + index + "}\n"
                + "data: line two " + index + "\n\n";
        }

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
                    CompatByteReader reader = new CompatByteReader(stream);
                    CancellationToken token = _Cts.Token;
                    while (!token.IsCancellationRequested)
                    {
                        CompatHttpMessage? request = await CompatWire.ReadRequestAsync(reader, token).ConfigureAwait(false);
                        if (request == null) return;
                        string target = request.Target;
                        string method = request.StartLine.Split(' ')[0];
                        if (target != "/") _Requests.Enqueue(request);
                        bool close = String.Equals(request.Header("Connection"), "close", StringComparison.OrdinalIgnoreCase);
                        bool keep = await RespondAsync(stream, reader, request, method, target, close, token).ConfigureAwait(false);
                        if (!keep || close) return;
                    }
                }
                catch (Exception)
                {
                    // The gateway or the test went away.
                }
            }
        }

        private async Task<bool> RespondAsync(NetworkStream stream, CompatByteReader reader, CompatHttpMessage request, string method, string target, bool close, CancellationToken token)
        {
            string path = target;
            int q = path.IndexOf('?');
            if (q >= 0) path = path.Substring(0, q);
            string last = path.Substring(path.LastIndexOf('/') + 1);
            string connection = close ? "Connection: close\r\n" : "Keep-Alive: timeout=30\r\nConnection: keep-alive\r\n";

            if (last == "ws" && String.Equals(request.Header("Upgrade"), "websocket", StringComparison.OrdinalIgnoreCase))
            {
                await WebSocketEchoAsync(stream, reader, request.Header("Sec-WebSocket-Key") ?? "", token).ConfigureAwait(false);
                return false;
            }

            if (last == "sse")
            {
                await WriteAsync(stream, "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nX-Origin-Name: " + Name
                    + "\r\nTransfer-Encoding: chunked\r\n" + connection + "\r\n", token).ConfigureAwait(false);
                for (int i = 0; i < 3; i++)
                {
                    await WriteChunkAsync(stream, Encoding.UTF8.GetBytes(SseEvent(i)), token).ConfigureAwait(false);
                    await Task.Delay(20, token).ConfigureAwait(false);
                }
                await WriteAsync(stream, "0\r\n\r\n", token).ConfigureAwait(false);
                return true;
            }

            if (last == "chunked")
            {
                await WriteAsync(stream, "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nX-Origin-Name: " + Name
                    + "\r\nTransfer-Encoding: chunked\r\n" + connection + "\r\n", token).ConfigureAwait(false);
                foreach (string part in new[] { "part-1;", "part-2;", "part-3" })
                {
                    await WriteChunkAsync(stream, Encoding.UTF8.GetBytes(part), token).ConfigureAwait(false);
                    await Task.Delay(10, token).ConfigureAwait(false);
                }
                await WriteAsync(stream, "0\r\n\r\n", token).ConfigureAwait(false);
                return true;
            }

            if (last.StartsWith("fail-once", StringComparison.Ordinal) && _FailOnce.AddOrUpdate(target, 1, (k, v) => v + 1) == 1)
            {
                await SendAsync(stream, method, "503 Service Unavailable", "text/plain", "", Encoding.UTF8.GetBytes("unavailable"), connection, token).ConfigureAwait(false);
                return true;
            }

            if (last == "slow") await Task.Delay(SlowDelayMs, token).ConfigureAwait(false);

            if (last == "big")
            {
                await SendAsync(stream, method, "200 OK", "text/plain; charset=utf-8", "", Encoding.UTF8.GetBytes(BigBody()), connection, token).ConfigureAwait(false);
                return true;
            }

            string extra = last.StartsWith("cacheable", StringComparison.Ordinal) ? "Cache-Control: public, max-age=300\r\nETag: \"v1\"\r\n" : "";
            byte[] body = Encoding.UTF8.GetBytes(target == "/" ? "ok" : DefaultBody(Name, method, target, request.Body.Length));
            await SendAsync(stream, method, "200 OK", "application/json; charset=utf-8", extra, body, connection, token).ConfigureAwait(false);
            return true;
        }

        private async Task SendAsync(NetworkStream stream, string method, string status, string contentType, string extraHeaders, byte[] body, string connection, CancellationToken token)
        {
            string head = "HTTP/1.1 " + status + "\r\nContent-Type: " + contentType + "\r\nX-Origin-Name: " + Name + "\r\n" + extraHeaders
                + "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + connection + "\r\n";
            await WriteAsync(stream, head, token).ConfigureAwait(false);
            if (!String.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase) && body.Length > 0)
            {
                await stream.WriteAsync(body, 0, body.Length, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }
        }

        private async Task WebSocketEchoAsync(NetworkStream stream, CompatByteReader reader, string key, CancellationToken token)
        {
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await WriteAsync(stream, "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept
                + "\r\nX-Origin-Name: " + Name + "\r\n\r\n", token).ConfigureAwait(false);

            // One masked client frame with a payload under 126 bytes.
            byte[] first = await reader.ReadExactAsync(2, token).ConfigureAwait(false);
            int length = first[1] & 0x7F;
            byte[] mask = await reader.ReadExactAsync(4, token).ConfigureAwait(false);
            byte[] payload = await reader.ReadExactAsync(length, token).ConfigureAwait(false);
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(payload[i] ^ mask[i % 4]);
            byte[] reply = Encoding.UTF8.GetBytes("echo:" + Encoding.UTF8.GetString(payload));
            byte[] frame = new byte[2 + reply.Length];
            frame[0] = 0x81;
            frame[1] = (byte)reply.Length;
            Buffer.BlockCopy(reply, 0, frame, 2, reply.Length);
            await stream.WriteAsync(frame, 0, frame.Length, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);

            // Hold the tunnel open until the client goes away.
            await reader.ReadToEndAsync(token).ConfigureAwait(false);
        }

        private static async Task WriteChunkAsync(NetworkStream stream, byte[] data, CancellationToken token)
        {
            byte[] head = Encoding.ASCII.GetBytes(data.Length.ToString("x", CultureInfo.InvariantCulture) + "\r\n");
            byte[] frame = new byte[head.Length + data.Length + 2];
            Buffer.BlockCopy(head, 0, frame, 0, head.Length);
            Buffer.BlockCopy(data, 0, frame, head.Length, data.Length);
            frame[frame.Length - 2] = (byte)'\r';
            frame[frame.Length - 1] = (byte)'\n';
            await stream.WriteAsync(frame, 0, frame.Length, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        private static async Task WriteAsync(NetworkStream stream, string text, CancellationToken token)
        {
            byte[] data = Encoding.ASCII.GetBytes(text);
            await stream.WriteAsync(data, 0, data.Length, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        #endregion
    }
}
