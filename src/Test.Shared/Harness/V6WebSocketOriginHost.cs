namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A raw TCP WebSocket echo origin for the v6 WebSocket proxying tests. Answers a plain <c>GET /</c>
    /// with 200 (health checks), records every upgrade request (path, query, and headers), completes the
    /// RFC 6455 handshake, and echoes text and binary frames (client frames are unmasked, server frames are
    /// sent unmasked). Ping is answered with pong and close is answered with close. Special paths:
    /// a path ending in <c>/reject</c> answers 403 with a small body and Content-Length (<c>/reject-split</c>: same, body
    /// written 200 ms after the head; <c>/reject-chunked</c>: chunked body after a pause; <c>/reject-close</c>:
    /// close-delimited body after a pause); <c>/slow</c> delays the handshake
    /// response by <see cref="HandshakeDelayMs"/>; <c>/push</c> sends <see cref="PushCount"/> text messages
    /// (or the <c>n</c> query value) right after the handshake. A text message <c>close-me</c> makes the
    /// origin start a close handshake (1000, "bye"); <c>whoami</c> is answered with the origin's name.
    /// Thread-safe.
    /// </summary>
    public sealed class V6WebSocketOriginHost : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Origin name, also sent in the <c>X-Origin-Server</c> header of every response.
        /// </summary>
        public string Name
        {
            get { return _Name; }
        }

        /// <summary>
        /// Listening port.
        /// </summary>
        public int Port
        {
            get { return _Port; }
        }

        /// <summary>
        /// Delay in milliseconds applied before the handshake response for <c>/slow</c> paths. Default 5000.
        /// </summary>
        public int HandshakeDelayMs { get; set; } = 5000;

        /// <summary>
        /// Number of messages sent after the handshake for <c>/push</c> paths (when no <c>n</c> query value). Default 5.
        /// </summary>
        public int PushCount { get; set; } = 5;

        /// <summary>
        /// Body of the 403 response for <c>/reject</c> paths.
        /// </summary>
        public const string RejectBody = "origin rejected the upgrade";

        /// <summary>
        /// Number of upgrade requests received.
        /// </summary>
        public int UpgradeCount
        {
            get { return Volatile.Read(ref _UpgradeCount); }
        }

        /// <summary>
        /// Number of health (plain <c>GET /</c>) requests received.
        /// </summary>
        public int HealthCount
        {
            get { return Volatile.Read(ref _HealthCount); }
        }

        /// <summary>
        /// Number of plain (non-upgrade, non-health) HTTP requests received.
        /// </summary>
        public int PlainCount
        {
            get { return Volatile.Read(ref _PlainCount); }
        }

        /// <summary>
        /// Number of data messages (text or binary frames) received from clients.
        /// </summary>
        public int MessagesReceived
        {
            get { return Volatile.Read(ref _MessagesReceived); }
        }

        /// <summary>
        /// Number of close frames received from clients.
        /// </summary>
        public int ClosesReceived
        {
            get { return Volatile.Read(ref _ClosesReceived); }
        }

        /// <summary>
        /// Number of WebSocket connections whose socket has ended (after upgrade).
        /// </summary>
        public int ConnectionsEnded
        {
            get { return Volatile.Read(ref _ConnectionsEnded); }
        }

        /// <summary>
        /// The most recent upgrade request target (path and query), or null.
        /// </summary>
        public string? LastUpgradePath
        {
            get { return _LastUpgradePath; }
        }

        /// <summary>
        /// The most recent upgrade request headers, or null.
        /// </summary>
        public NameValueCollection? LastUpgradeHeaders
        {
            get { return _LastUpgradeHeaders; }
        }

        /// <summary>
        /// All upgrade request targets in arrival order.
        /// </summary>
        public IReadOnlyList<string> UpgradePaths
        {
            get { return new List<string>(_UpgradePaths); }
        }

        #endregion

        #region Private-Members

        private static readonly string _Guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private readonly string _Name;
        private readonly int _Port;
        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly ConcurrentQueue<string> _UpgradePaths = new ConcurrentQueue<string>();
        private readonly ConcurrentDictionary<TcpClient, byte> _Clients = new ConcurrentDictionary<TcpClient, byte>();
        private int _UpgradeCount;
        private int _HealthCount;
        private int _PlainCount;
        private int _MessagesReceived;
        private int _ClosesReceived;
        private int _ConnectionsEnded;
        private volatile string? _LastUpgradePath;
        private volatile NameValueCollection? _LastUpgradeHeaders;
        private bool _Started;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate on a free test port.
        /// </summary>
        /// <param name="name">Origin name.</param>
        public V6WebSocketOriginHost(string name) : this(name, TestPorts.Next())
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Origin name.</param>
        /// <param name="port">Port to bind on 127.0.0.1.</param>
        public V6WebSocketOriginHost(string name, int port)
        {
            _Name = name ?? throw new ArgumentNullException(nameof(name));
            _Port = port;
            _Listener = new TcpListener(IPAddress.Loopback, port);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start listening. Idempotent.
        /// </summary>
        public void Start()
        {
            if (_Started) return;
            _Started = true;
            _Listener.Start(512);
            _ = Task.Run(AcceptLoopAsync);
        }

        /// <summary>
        /// Compute the Sec-WebSocket-Accept value for a key.
        /// </summary>
        /// <param name="key">Sec-WebSocket-Key.</param>
        /// <returns>Accept value.</returns>
        public static string ComputeAccept(string key)
        {
            byte[] hash = SHA1.HashData(Encoding.ASCII.GetBytes(key.Trim() + _Guid));
            return Convert.ToBase64String(hash);
        }

        /// <summary>
        /// Stop listening and drop every open connection.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _Listener.Stop(); } catch (SocketException) { }
            foreach (TcpClient c in _Clients.Keys)
            {
                try { c.Dispose(); } catch (Exception) { }
            }
            _Clients.Clear();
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

                _Clients[client] = 0;
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            bool upgraded = false;
            try
            {
                client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                BufferedReader reader = new BufferedReader(stream);

                string? head = await reader.ReadHeadAsync(_Cts.Token).ConfigureAwait(false);
                if (head == null) return;

                string[] lines = head.Split("\r\n");
                string[] requestLine = lines[0].Split(' ');
                string target = requestLine.Length > 1 ? requestLine[1] : "/";
                NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    headers.Add(lines[i].Substring(0, colon).Trim(), lines[i].Substring(colon + 1).Trim());
                }

                string path = target;
                int q = path.IndexOf('?');
                string query = q >= 0 ? path.Substring(q + 1) : "";
                if (q >= 0) path = path.Substring(0, q);

                bool isUpgrade = String.Equals(headers.Get("Upgrade"), "websocket", StringComparison.OrdinalIgnoreCase);
                if (!isUpgrade)
                {
                    string body;
                    int status;
                    if (path == "/")
                    {
                        Interlocked.Increment(ref _HealthCount);
                        status = 200;
                        body = "ok";
                    }
                    else
                    {
                        Interlocked.Increment(ref _PlainCount);
                        status = 404;
                        body = "not a websocket request: " + target;
                    }
                    await WriteSimpleAsync(stream, status, status == 200 ? "OK" : "Not Found", body).ConfigureAwait(false);
                    return;
                }

                Interlocked.Increment(ref _UpgradeCount);
                _UpgradePaths.Enqueue(target);
                _LastUpgradePath = target;
                _LastUpgradeHeaders = headers;

                if (path.EndsWith("/reject-chunked", StringComparison.Ordinal))
                {
                    // Head first, body after a pause, so the body never shares a read with the head.
                    string chunkHead = "HTTP/1.1 403 Forbidden\r\nContent-Type: text/plain\r\nTransfer-Encoding: chunked\r\nX-Origin-Server: " + _Name + "\r\n\r\n";
                    string chunkBody = Encoding.UTF8.GetByteCount(RejectBody).ToString("x", CultureInfo.InvariantCulture) + "\r\n" + RejectBody + "\r\n0\r\n\r\n";
                    await WriteSplitAsync(stream, chunkHead, chunkBody).ConfigureAwait(false);
                    return;
                }

                if (path.EndsWith("/reject-close", StringComparison.Ordinal))
                {
                    string closeHead = "HTTP/1.1 403 Forbidden\r\nContent-Type: text/plain\r\nConnection: close\r\nX-Origin-Server: " + _Name + "\r\n\r\n";
                    await WriteSplitAsync(stream, closeHead, RejectBody).ConfigureAwait(false);
                    return;
                }

                if (path.EndsWith("/reject-split", StringComparison.Ordinal))
                {
                    string splitHead = "HTTP/1.1 403 Forbidden\r\nContent-Type: text/plain\r\nContent-Length: " + Encoding.UTF8.GetByteCount(RejectBody).ToString(CultureInfo.InvariantCulture) + "\r\nX-Origin-Server: " + _Name + "\r\n\r\n";
                    await WriteSplitAsync(stream, splitHead, RejectBody).ConfigureAwait(false);
                    return;
                }

                if (path.EndsWith("/reject", StringComparison.Ordinal))
                {
                    await WriteSimpleAsync(stream, 403, "Forbidden", RejectBody).ConfigureAwait(false);
                    return;
                }

                if (path.EndsWith("/slow", StringComparison.Ordinal))
                {
                    await Task.Delay(HandshakeDelayMs, _Cts.Token).ConfigureAwait(false);
                }

                string? key = headers.Get("Sec-WebSocket-Key");
                if (String.IsNullOrEmpty(key))
                {
                    await WriteSimpleAsync(stream, 400, "Bad Request", "missing Sec-WebSocket-Key").ConfigureAwait(false);
                    return;
                }

                StringBuilder sb = new StringBuilder();
                sb.Append("HTTP/1.1 101 Switching Protocols\r\n");
                sb.Append("Upgrade: websocket\r\n");
                sb.Append("Connection: Upgrade\r\n");
                sb.Append("Sec-WebSocket-Accept: ").Append(ComputeAccept(key)).Append("\r\n");
                sb.Append("X-Origin-Server: ").Append(_Name).Append("\r\n");
                string? protocols = headers.Get("Sec-WebSocket-Protocol");
                if (!String.IsNullOrEmpty(protocols))
                    sb.Append("Sec-WebSocket-Protocol: ").Append(protocols.Split(',')[0].Trim()).Append("\r\n");
                sb.Append("\r\n");
                byte[] response = Encoding.ASCII.GetBytes(sb.ToString());
                await stream.WriteAsync(response, 0, response.Length, _Cts.Token).ConfigureAwait(false);
                upgraded = true;

                if (path.EndsWith("/push", StringComparison.Ordinal))
                {
                    int n = PushCount;
                    foreach (string pair in query.Split('&'))
                    {
                        if (pair.StartsWith("n=", StringComparison.Ordinal) && Int32.TryParse(pair.Substring(2), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)) n = parsed;
                    }
                    for (int i = 0; i < n; i++)
                        await WriteFrameAsync(stream, 0x1, Encoding.UTF8.GetBytes("push-" + i)).ConfigureAwait(false);
                }

                await EchoLoopAsync(stream, reader).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // connection dropped
            }
            finally
            {
                if (upgraded) Interlocked.Increment(ref _ConnectionsEnded);
                _Clients.TryRemove(client, out _);
                try { client.Dispose(); } catch (Exception) { }
            }
        }

        private async Task EchoLoopAsync(NetworkStream stream, BufferedReader reader)
        {
            while (!_Cts.IsCancellationRequested)
            {
                byte[]? h = await reader.ReadExactAsync(2, _Cts.Token).ConfigureAwait(false);
                if (h == null) return;
                bool fin = (h[0] & 0x80) != 0;
                int opcode = h[0] & 0x0F;
                bool masked = (h[1] & 0x80) != 0;
                long len = h[1] & 0x7F;
                if (len == 126)
                {
                    byte[]? ext = await reader.ReadExactAsync(2, _Cts.Token).ConfigureAwait(false);
                    if (ext == null) return;
                    len = (ext[0] << 8) | ext[1];
                }
                else if (len == 127)
                {
                    byte[]? ext = await reader.ReadExactAsync(8, _Cts.Token).ConfigureAwait(false);
                    if (ext == null) return;
                    len = 0;
                    for (int i = 0; i < 8; i++) len = (len << 8) | ext[i];
                }

                byte[]? mask = null;
                if (masked)
                {
                    mask = await reader.ReadExactAsync(4, _Cts.Token).ConfigureAwait(false);
                    if (mask == null) return;
                }

                byte[]? payload = len > 0 ? await reader.ReadExactAsync((int)len, _Cts.Token).ConfigureAwait(false) : new byte[0];
                if (payload == null) return;
                if (mask != null)
                {
                    for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(payload[i] ^ mask[i % 4]);
                }

                switch (opcode)
                {
                    case 0x8:
                        Interlocked.Increment(ref _ClosesReceived);
                        await WriteFrameAsync(stream, 0x8, payload).ConfigureAwait(false);
                        return;
                    case 0x9:
                        await WriteFrameAsync(stream, 0xA, payload).ConfigureAwait(false);
                        break;
                    case 0xA:
                        break;
                    default:
                        if (fin) Interlocked.Increment(ref _MessagesReceived);
                        if (opcode == 0x1 && fin)
                        {
                            string text = Encoding.UTF8.GetString(payload);
                            if (text == "close-me")
                            {
                                byte[] reason = Encoding.UTF8.GetBytes("bye");
                                byte[] closePayload = new byte[2 + reason.Length];
                                closePayload[0] = 0x03;
                                closePayload[1] = 0xE8;
                                Buffer.BlockCopy(reason, 0, closePayload, 2, reason.Length);
                                await WriteFrameAsync(stream, 0x8, closePayload).ConfigureAwait(false);
                                // Wait for the client's close reply, then end the connection.
                                continue;
                            }
                            if (text == "whoami")
                            {
                                await WriteFrameAsync(stream, 0x1, Encoding.UTF8.GetBytes(_Name)).ConfigureAwait(false);
                                break;
                            }
                        }
                        await WriteFrameAsync(stream, opcode, payload, fin).ConfigureAwait(false);
                        break;
                }
            }
        }

        private static async Task WriteFrameAsync(Stream stream, int opcode, byte[] payload, bool fin = true)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                ms.WriteByte((byte)((fin ? 0x80 : 0x00) | (opcode & 0x0F)));
                if (payload.Length < 126)
                {
                    ms.WriteByte((byte)payload.Length);
                }
                else if (payload.Length <= 0xFFFF)
                {
                    ms.WriteByte(126);
                    ms.WriteByte((byte)(payload.Length >> 8));
                    ms.WriteByte((byte)(payload.Length & 0xFF));
                }
                else
                {
                    ms.WriteByte(127);
                    long l = payload.Length;
                    for (int i = 7; i >= 0; i--) ms.WriteByte((byte)((l >> (8 * i)) & 0xFF));
                }
                ms.Write(payload, 0, payload.Length);
                byte[] frame = ms.ToArray();
                await stream.WriteAsync(frame, 0, frame.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }

        private async Task WriteSplitAsync(Stream stream, string head, string body)
        {
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            await stream.WriteAsync(headBytes, 0, headBytes.Length, _Cts.Token).ConfigureAwait(false);
            await stream.FlushAsync(_Cts.Token).ConfigureAwait(false);
            await Task.Delay(200, _Cts.Token).ConfigureAwait(false);
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length, _Cts.Token).ConfigureAwait(false);
            await stream.FlushAsync(_Cts.Token).ConfigureAwait(false);
        }

        private async Task WriteSimpleAsync(Stream stream, int status, string reason, string body)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            string head = "HTTP/1.1 " + status.ToString(CultureInfo.InvariantCulture) + " " + reason + "\r\n"
                + "Content-Type: text/plain\r\n"
                + "Content-Length: " + bodyBytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\n"
                + "X-Origin-Server: " + _Name + "\r\n"
                + "Connection: close\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            await stream.WriteAsync(headBytes, 0, headBytes.Length).ConfigureAwait(false);
            await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        #endregion

        #region Private-Classes

        private sealed class BufferedReader
        {
            private readonly Stream _Stream;
            private byte[] _Buffer = new byte[65536];
            private int _Start;
            private int _End;

            public BufferedReader(Stream stream)
            {
                _Stream = stream;
            }

            public async Task<string?> ReadHeadAsync(CancellationToken token)
            {
                while (true)
                {
                    for (int i = _Start + 3; i < _End; i++)
                    {
                        if (_Buffer[i - 3] == '\r' && _Buffer[i - 2] == '\n' && _Buffer[i - 1] == '\r' && _Buffer[i] == '\n')
                        {
                            string head = Encoding.ASCII.GetString(_Buffer, _Start, i - 3 - _Start);
                            _Start = i + 1;
                            return head;
                        }
                    }
                    if (_End - _Start > 32768) return null;
                    if (!await FillAsync(token).ConfigureAwait(false)) return null;
                }
            }

            public async Task<byte[]?> ReadExactAsync(int count, CancellationToken token)
            {
                byte[] ret = new byte[count];
                int copied = 0;
                while (copied < count)
                {
                    if (_End == _Start && !await FillAsync(token).ConfigureAwait(false)) return null;
                    int n = Math.Min(count - copied, _End - _Start);
                    Buffer.BlockCopy(_Buffer, _Start, ret, copied, n);
                    _Start += n;
                    copied += n;
                }
                return ret;
            }

            private async Task<bool> FillAsync(CancellationToken token)
            {
                if (_Start == _End)
                {
                    _Start = 0;
                    _End = 0;
                }
                else if (_End == _Buffer.Length)
                {
                    Buffer.BlockCopy(_Buffer, _Start, _Buffer, 0, _End - _Start);
                    _End -= _Start;
                    _Start = 0;
                }
                int read = await _Stream.ReadAsync(_Buffer, _End, _Buffer.Length - _End, token).ConfigureAwait(false);
                if (read <= 0) return false;
                _End += read;
                return true;
            }
        }

        #endregion
    }
}
