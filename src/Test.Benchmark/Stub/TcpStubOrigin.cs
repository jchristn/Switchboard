namespace Test.Benchmark.Stub
{
    using System;
    using System.Collections.Concurrent;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A TCP stub origin on a raw socket bound to <c>127.0.0.1</c>, speaking <see cref="TcpStubProtocol"/>: it greets
    /// every connection with its identifier, then echoes, uploads, or downloads seeded bytes. With
    /// <c>expectProxyV2</c> it first reads and checks a PROXY protocol v2 header and reports it in the greeting. Stopping
    /// it resets every open connection, as a crashed origin would. Thread safe.
    /// </summary>
    public sealed class TcpStubOrigin : IStubOrigin
    {
        #region Public-Members

        /// <inheritdoc />
        public string Id { get; }

        /// <inheritdoc />
        public string GroupId { get; }

        /// <inheritdoc />
        public int Port { get; }

        /// <summary>
        /// True when the stub expects a PROXY protocol v2 header on every connection.
        /// </summary>
        public bool ExpectProxyV2 { get; }

        /// <inheritdoc />
        public bool IsRunning
        {
            get { return _Listener != null; }
        }

        /// <summary>
        /// Connections that sent a command (health check connections, which send nothing, are not counted).
        /// </summary>
        public long Served
        {
            get { return Interlocked.Read(ref _Served); }
        }

        #endregion

        #region Private-Members

        private readonly SemaphoreSlim _Lock = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<long, Socket> _Open = new ConcurrentDictionary<long, Socket>();
        private Socket? _Listener = null;
        private CancellationTokenSource? _Cts = null;
        private Task? _AcceptTask = null;
        private long _Served = 0;
        private long _NextId = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a stub. Nothing is bound until <see cref="StartAsync"/>.
        /// </summary>
        /// <param name="id">Origin identifier.</param>
        /// <param name="groupId">Group identifier.</param>
        /// <param name="port">Loopback port.</param>
        /// <param name="expectProxyV2">True to read a PROXY protocol v2 header before greeting.</param>
        /// <exception cref="ArgumentNullException">Thrown when an identifier is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the port is out of range.</exception>
        public TcpStubOrigin(string id, string groupId, int port, bool expectProxyV2)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            GroupId = groupId ?? throw new ArgumentNullException(nameof(groupId));
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            Port = port;
            ExpectProxyV2 = expectProxyV2;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        /// <exception cref="IOException">Thrown when the port cannot be bound.</exception>
        public async Task StartAsync(CancellationToken token)
        {
            await _Lock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Listener != null) return;
                Socket listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    // A restarted stub rebinds a port whose earlier connections may sit in TIME_WAIT.
                    if (!OperatingSystem.IsWindows()) listener.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    listener.Bind(new IPEndPoint(IPAddress.Loopback, Port));
                    listener.Listen(4096);
                }
                catch (SocketException e)
                {
                    listener.Dispose();
                    throw new IOException("TCP stub " + Id + " could not bind 127.0.0.1:" + Port + ": " + e.Message, e);
                }

                _Cts = new CancellationTokenSource();
                _Listener = listener;
                CancellationToken stubToken = _Cts.Token;
                _AcceptTask = Task.Run(() => AcceptLoopAsync(listener, stubToken), CancellationToken.None);
            }
            finally
            {
                _Lock.Release();
            }
        }

        /// <inheritdoc />
        public async Task StopAsync(CancellationToken token)
        {
            await _Lock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Listener == null) return;
                _Cts?.Cancel();
                _Listener.Dispose();
                _Listener = null;

                // Reset every open connection (linger 0), as when an origin process dies.
                foreach (Socket s in _Open.Values) Reset(s);
                if (_AcceptTask != null)
                {
                    try
                    {
                        await _AcceptTask.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
                _AcceptTask = null;
                _Cts?.Dispose();
                _Cts = null;
            }
            finally
            {
                _Lock.Release();
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
            _Lock.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task AcceptLoopAsync(Socket listener, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                Socket socket;
                try
                {
                    socket = await listener.AcceptAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (SocketException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                long id = Interlocked.Increment(ref _NextId);
                _Open[id] = socket;
                if (token.IsCancellationRequested)
                {
                    Reset(socket);
                    _Open.TryRemove(id, out _);
                    return;
                }
                _ = Task.Run(() => HandleAsync(id, socket, token), CancellationToken.None);
            }
        }

        private async Task HandleAsync(long id, Socket socket, CancellationToken token)
        {
            try
            {
                socket.NoDelay = true;
                using (NetworkStream stream = new NetworkStream(socket, true))
                {
                    string proxy = TcpStubProtocol.NoProxyHeader;
                    if (ExpectProxyV2)
                    {
                        byte[] head = new byte[16];
                        if (!await ReadExactAsync(stream, head, token).ConfigureAwait(false)) return;
                        int length = (head[14] << 8) | head[15];
                        byte[] body = new byte[length];
                        if (!await ReadExactAsync(stream, body, token).ConfigureAwait(false)) return;
                        proxy = TcpStubProtocol.DescribeProxyV2(head, body);
                    }

                    TcpGreeting greeting = new TcpGreeting { OriginId = Id, GroupId = GroupId, Proxy = proxy };
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(greeting.ToLine()), token).ConfigureAwait(false);

                    TcpLineReader reader = new TcpLineReader(PayloadGenerator.ChunkSize, TcpStubProtocol.MaxLineBytes);
                    string? line = await reader.ReadLineAsync(stream, token).ConfigureAwait(false);
                    if (line == null) return;
                    Interlocked.Increment(ref _Served);

                    string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    string command = parts.Length > 0 ? parts[0] : "";
                    if (command == TcpStubProtocol.CommandEcho)
                    {
                        await EchoAsync(stream, reader, -1, token).ConfigureAwait(false);
                        socket.Shutdown(SocketShutdown.Send);
                    }
                    else if (command == TcpStubProtocol.CommandOnce && parts.Length == 2 && Int64.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long once) && once >= 0)
                    {
                        await EchoAsync(stream, reader, once, token).ConfigureAwait(false);
                        socket.Shutdown(SocketShutdown.Send);
                    }
                    else if (command == TcpStubProtocol.CommandUpload)
                    {
                        string answer = await HashUntilEndAsync(stream, reader, token).ConfigureAwait(false);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(answer + "\n"), token).ConfigureAwait(false);
                        socket.Shutdown(SocketShutdown.Send);
                    }
                    else if (command == TcpStubProtocol.CommandDownload && parts.Length == 3
                        && Int64.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long size) && size >= 0
                        && UInt64.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong seed))
                    {
                        await PayloadGenerator.WriteAsync(stream, size, seed, token).ConfigureAwait(false);
                        socket.Shutdown(SocketShutdown.Send);
                    }
                    else
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("ERR unknown command\n"), token).ConfigureAwait(false);
                        socket.Shutdown(SocketShutdown.Send);
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (InvalidDataException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                _Open.TryRemove(id, out _);
                socket.Dispose();
            }
        }

        private static async Task EchoAsync(NetworkStream stream, TcpLineReader reader, long limit, CancellationToken token)
        {
            long remaining = limit < 0 ? Int64.MaxValue : limit;
            ReadOnlyMemory<byte> buffered = reader.Buffered;
            if (buffered.Length > 0 && remaining > 0)
            {
                int take = (int)Math.Min(buffered.Length, remaining);
                await stream.WriteAsync(buffered.Slice(0, take), token).ConfigureAwait(false);
                remaining -= take;
            }
            reader.ClearBuffered();

            byte[] buffer = new byte[PayloadGenerator.ChunkSize];
            while (remaining > 0)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), token).ConfigureAwait(false);
                if (read == 0) return;
                await stream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                remaining -= read;
            }
        }

        private static async Task<string> HashUntilEndAsync(NetworkStream stream, TcpLineReader reader, CancellationToken token)
        {
            using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                long length = reader.Buffered.Length;
                hash.AppendData(reader.Buffered.Span);
                reader.ClearBuffered();

                byte[] buffer = new byte[PayloadGenerator.ChunkSize];
                int read;
                while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    length += read;
                }
                return StubProtocol.UploadAnswer(length, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
            }
        }

        private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken token)
        {
            int have = 0;
            while (have < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(have), token).ConfigureAwait(false);
                if (read == 0) return false;
                have += read;
            }
            return true;
        }

        private static void Reset(Socket socket)
        {
            try
            {
                socket.LingerState = new LingerOption(true, 0);
                socket.Dispose();
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        #endregion
    }
}
