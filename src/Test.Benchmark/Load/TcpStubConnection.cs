namespace Test.Benchmark.Load
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Stub;

    /// <summary>
    /// A client connection to a TCP stub origin, through Switchboard or direct: connect, optionally send a PROXY v2
    /// header (the direct arm to a stub that expects one), and read the greeting. Failures never throw: they set
    /// <see cref="Error"/> to a failure kind (<c>socket-ConnectionRefused</c>, <c>closed</c>, <c>timeout</c>,
    /// <c>protocol</c>, ...), as <see cref="ConnectionAttempt"/> does. Not thread safe; one operation at a time.
    /// </summary>
    public sealed class TcpStubConnection : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Null while the connection is usable, else why it failed.
        /// </summary>
        public string? Error { get; private set; } = null;

        /// <summary>
        /// The stub's greeting, or null when none arrived.
        /// </summary>
        public TcpGreeting? Greeting { get; private set; } = null;

        /// <summary>
        /// TCP connect time in milliseconds.
        /// </summary>
        public double ConnectMs { get; private set; } = 0;

        /// <summary>
        /// Connect plus greeting in milliseconds.
        /// </summary>
        public double GreetingMs { get; private set; } = 0;

        /// <summary>
        /// The client's end point (the source address Switchboard should put in a PROXY header), or null before connect.
        /// </summary>
        public IPEndPoint? LocalEndPoint { get; private set; } = null;

        /// <summary>
        /// The socket. Never null.
        /// </summary>
        public Socket Socket
        {
            get { return _Socket; }
        }

        /// <summary>
        /// The connection stream, or null when the connect failed.
        /// </summary>
        public NetworkStream? Stream
        {
            get { return _Stream; }
        }

        /// <summary>
        /// Default timeout of one operation, milliseconds.
        /// </summary>
        public const int DefaultTimeoutMs = 30000;

        #endregion

        #region Private-Members

        private readonly Socket _Socket;
        private readonly CancellationTokenSource _OpCts;
        private readonly CancellationToken _Token;
        private readonly TcpLineReader _Reader = new TcpLineReader(TcpStubProtocol.MaxLineBytes, TcpStubProtocol.MaxLineBytes);
        private NetworkStream? _Stream = null;

        #endregion

        #region Constructors-and-Factories

        private TcpStubConnection(CancellationToken token)
        {
            _Token = token;
            _OpCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            _Socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Open a connection and read the greeting.
        /// </summary>
        /// <param name="endpoint">Where to connect.</param>
        /// <param name="proxyV2ListenerId">Non-null to send a PROXY v2 header naming this listener first (direct arm to a
        /// stub that expects one); null to send none.</param>
        /// <param name="timeoutMs">Timeout for connect and greeting.</param>
        /// <param name="token">Cancellation token for the connection's whole life (Ctrl+C).</param>
        /// <returns>The connection; check <see cref="Error"/>. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpoint"/> is null.</exception>
        public static async Task<TcpStubConnection> OpenAsync(IPEndPoint endpoint, string? proxyV2ListenerId, int timeoutMs, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            TcpStubConnection c = new TcpStubConnection(token);
            long start = Stopwatch.GetTimestamp();
            await c.GuardAsync(timeoutMs, async (CancellationToken t) =>
            {
                await c._Socket.ConnectAsync(endpoint, t).ConfigureAwait(false);
                c.ConnectMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                c.LocalEndPoint = (IPEndPoint?)c._Socket.LocalEndPoint;
                c._Stream = new NetworkStream(c._Socket, true);
                if (proxyV2ListenerId != null && c.LocalEndPoint != null)
                    await c._Stream.WriteAsync(TcpStubProtocol.BuildProxyV2Header(c.LocalEndPoint, endpoint, proxyV2ListenerId), t).ConfigureAwait(false);

                string? line = await c._Reader.ReadLineAsync(c._Stream, t).ConfigureAwait(false);
                if (line == null) return "closed-before-greeting";
                c.Greeting = TcpGreeting.Parse(line);
                if (c.Greeting == null) return "bad-greeting";
                if (c._Reader.Buffered.Length > 0) return "protocol";
                c.GreetingMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                return null;
            }).ConfigureAwait(false);
            return c;
        }

        /// <summary>
        /// Send a command line.
        /// </summary>
        /// <param name="command">Command bytes (<see cref="TcpStubProtocol.Command"/>).</param>
        /// <param name="timeoutMs">Timeout.</param>
        /// <returns>Null on success, else the failure kind.</returns>
        public Task<string?> SendAsync(byte[] command, int timeoutMs)
        {
            return GuardAsync(timeoutMs, async (CancellationToken t) =>
            {
                await _Stream!.WriteAsync(command, t).ConfigureAwait(false);
                return null;
            });
        }

        /// <summary>
        /// One echo round trip on a connection in <c>ECHO</c> mode: write the payload, read the same number of bytes back,
        /// and compare.
        /// </summary>
        /// <param name="payload">Bytes to send.</param>
        /// <param name="scratch">Receive buffer, at least as long as the payload.</param>
        /// <param name="timeoutMs">Timeout.</param>
        /// <returns>Null on success, else the failure kind (<c>corrupt</c> when the bytes differ).</returns>
        public Task<string?> RoundTripAsync(byte[] payload, byte[] scratch, int timeoutMs)
        {
            return GuardAsync(timeoutMs, async (CancellationToken t) =>
            {
                await _Stream!.WriteAsync(payload, t).ConfigureAwait(false);
                if (!await ReadExactAsync(_Stream, scratch, payload.Length, t).ConfigureAwait(false)) return "closed";
                if (!scratch.AsSpan(0, payload.Length).SequenceEqual(payload)) return "corrupt";
                return null;
            });
        }

        /// <summary>
        /// The <c>ONCE</c> exchange: send the payload, read it back, then wait for the stub to close first.
        /// </summary>
        /// <param name="payload">Bytes to send.</param>
        /// <param name="timeoutMs">Timeout.</param>
        /// <returns>Null on success, else the failure kind.</returns>
        public Task<string?> OnceAsync(byte[] payload, int timeoutMs)
        {
            return GuardAsync(timeoutMs, async (CancellationToken t) =>
            {
                byte[] command = TcpStubProtocol.Command(TcpStubProtocol.CommandOnce, payload.Length);
                byte[] message = new byte[command.Length + payload.Length];
                Buffer.BlockCopy(command, 0, message, 0, command.Length);
                Buffer.BlockCopy(payload, 0, message, command.Length, payload.Length);
                await _Stream!.WriteAsync(message, t).ConfigureAwait(false);

                byte[] scratch = new byte[Math.Max(1, payload.Length)];
                if (!await ReadExactAsync(_Stream, scratch, payload.Length, t).ConfigureAwait(false)) return "closed";
                if (!scratch.AsSpan(0, payload.Length).SequenceEqual(payload)) return "corrupt";
                if (await _Stream.ReadAsync(scratch, t).ConfigureAwait(false) != 0) return "protocol";
                return null;
            });
        }

        /// <summary>
        /// Run an operation on the stream with a timeout, turning network failures into a failure kind that is also
        /// stored in <see cref="Error"/>.
        /// </summary>
        /// <param name="timeoutMs">Timeout in milliseconds.</param>
        /// <param name="operation">The operation: returns null on success or a failure kind.</param>
        /// <returns>Null on success, else the failure kind.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="operation"/> is null.</exception>
        public async Task<string?> GuardAsync(int timeoutMs, Func<CancellationToken, Task<string?>> operation)
        {
            ArgumentNullException.ThrowIfNull(operation);
            if (Error != null) return Error;
            string? error;
            try
            {
                _OpCts.CancelAfter(timeoutMs);
                error = await operation(_OpCts.Token).ConfigureAwait(false);
                if (!_OpCts.TryReset()) error ??= "timeout";
            }
            catch (SocketException e)
            {
                error = "socket-" + e.SocketErrorCode;
            }
            catch (IOException e)
            {
                error = e.InnerException is SocketException se ? "socket-" + se.SocketErrorCode : "io";
            }
            catch (InvalidDataException)
            {
                error = "protocol";
            }
            catch (OperationCanceledException) when (!_Token.IsCancellationRequested)
            {
                error = "timeout";
            }
            catch (ObjectDisposedException)
            {
                error = "closed";
            }
            if (error != null) Error = error;
            return error;
        }

        /// <summary>
        /// Read exactly <paramref name="count"/> bytes.
        /// </summary>
        /// <param name="stream">Stream.</param>
        /// <param name="buffer">Buffer.</param>
        /// <param name="count">Bytes to read.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the stream ended first.</returns>
        public static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, int count, CancellationToken token)
        {
            int have = 0;
            while (have < count)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(have, count - have), token).ConfigureAwait(false);
                if (read == 0) return false;
                have += read;
            }
            return true;
        }

        /// <summary>
        /// Close the connection (a normal close: the client sends FIN).
        /// </summary>
        public void Dispose()
        {
            if (_Stream != null) _Stream.Dispose();
            else _Socket.Dispose();
            _OpCts.Dispose();
        }

        #endregion
    }
}
