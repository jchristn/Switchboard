#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Diagnostics;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;

    /// <summary>
    /// One connection accepted on a TCP listener, from accept to close: its sockets, the endpoint and origin it uses, its
    /// byte counts, and the reason it is closed. Owned by <see cref="TcpProxyService"/>. Counters and the close request
    /// are thread-safe; the sockets are used by the relay only.
    /// </summary>
    public sealed class TcpProxyConnection : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Connection number, unique within the process.
        /// </summary>
        public long Id { get; }

        /// <summary>
        /// Listener the connection arrived on.
        /// </summary>
        public string ListenerId { get; }

        /// <summary>
        /// The client's address and port, or null when it could not be read.
        /// </summary>
        public IPEndPoint? ClientEndPoint { get; }

        /// <summary>
        /// The address and port the client connected to, or null when it could not be read.
        /// </summary>
        public IPEndPoint? LocalEndPoint { get; }

        /// <summary>
        /// The endpoint the connection is relayed for (a snapshot taken when it opened), or null before one is found.
        /// </summary>
        public TcpEndpoint? Endpoint { get; internal set; }

        /// <summary>
        /// The origin the connection is relayed to, or null before one is connected.
        /// </summary>
        public OriginServer? Origin { get; internal set; }

        /// <summary>
        /// When the connection was accepted (UTC).
        /// </summary>
        public DateTime AcceptedUtc { get; }

        /// <summary>
        /// When the connection was accepted (<see cref="Stopwatch"/> timestamp), for analytics timings.
        /// </summary>
        public long AcceptedTimestamp { get; } = Stopwatch.GetTimestamp();

        /// <summary>
        /// Analytics close reason of the last failed origin dial (<c>ConnectRefused</c>, <c>ConnectTimeout</c>, or
        /// <c>DnsError</c>), or null when no dial failed.
        /// </summary>
        public string? LastDialFailure { get; internal set; } = null;

        /// <summary>
        /// When the connect to the serving origin started (<see cref="Stopwatch"/> timestamp), or 0.
        /// </summary>
        public long OriginConnectStartTimestamp { get; internal set; } = 0;

        /// <summary>
        /// When the serving origin was connected (<see cref="Stopwatch"/> timestamp), or 0.
        /// </summary>
        public long OriginConnectedTimestamp { get; internal set; } = 0;

        /// <summary>
        /// Bytes read from the client and written to the origin.
        /// </summary>
        public long BytesClientToOrigin => Interlocked.Read(ref _BytesClientToOrigin);

        /// <summary>
        /// Bytes read from the origin and written to the client.
        /// </summary>
        public long BytesOriginToClient => Interlocked.Read(ref _BytesOriginToClient);

        /// <summary>
        /// The reason the service asked the connection to close (a <see cref="Telemetry.TcpTelemetry.CloseReason"/>
        /// value), or null while it is open or when it ended by itself.
        /// </summary>
        public string? CloseRequestedReason => Volatile.Read(ref _CloseReason);

        /// <summary>
        /// When a drain will close the connection (UTC), or null when it is not draining.
        /// </summary>
        public DateTime? DrainDeadlineUtc
        {
            get
            {
                long ticks = Interlocked.Read(ref _DrainDeadlineTicks);
                return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
            }
        }

        /// <summary>
        /// Cancelled when the connection must close. Never null until disposed.
        /// </summary>
        public CancellationToken Token => _Cts.Token;

        #endregion

        #region Internal-Members

        internal Socket Client { get; }

        internal Socket? OriginSocket { get; set; }

        internal Activity? RelaySpan { get; set; }

        #endregion

        #region Private-Members

        private readonly CancellationTokenSource _Cts;
        private long _BytesClientToOrigin = 0;
        private long _BytesOriginToClient = 0;
        private long _LastActivityTicks;
        private long _DrainDeadlineTicks = 0;
        private string? _CloseReason = null;
        private int _Disposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for an accepted socket.
        /// </summary>
        /// <param name="id">Connection number.</param>
        /// <param name="listenerId">Listener identifier. Cannot be null.</param>
        /// <param name="client">Accepted socket. Cannot be null.</param>
        /// <param name="parentToken">Token that closes the connection when cancelled (the service's).</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="listenerId"/> or <paramref name="client"/> is null.</exception>
        public TcpProxyConnection(long id, string listenerId, Socket client, CancellationToken parentToken)
        {
            Id = id;
            ListenerId = listenerId ?? throw new ArgumentNullException(nameof(listenerId));
            Client = client ?? throw new ArgumentNullException(nameof(client));
            AcceptedUtc = DateTime.UtcNow;
            _LastActivityTicks = AcceptedUtc.Ticks;
            _Cts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
            try { ClientEndPoint = client.RemoteEndPoint as IPEndPoint; } catch (SocketException) { } catch (ObjectDisposedException) { }
            try { LocalEndPoint = client.LocalEndPoint as IPEndPoint; } catch (SocketException) { } catch (ObjectDisposedException) { }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Ask the connection to close. The first reason given is kept. Thread-safe; does nothing after disposal.
        /// </summary>
        /// <param name="reason">Close reason (a <see cref="Telemetry.TcpTelemetry.CloseReason"/> value).</param>
        public void RequestClose(string reason)
        {
            Interlocked.CompareExchange(ref _CloseReason, reason, null);
            try
            {
                _Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// Close the sockets and release the token source. Thread-safe and idempotent.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;
            CloseSocket(Client, false);
            if (OriginSocket != null) CloseSocket(OriginSocket, false);
            _Cts.Dispose();
        }

        #endregion

        #region Internal-Methods

        internal void AddClientToOrigin(long bytes)
        {
            Interlocked.Add(ref _BytesClientToOrigin, bytes);
            Interlocked.Exchange(ref _LastActivityTicks, DateTime.UtcNow.Ticks);
        }

        internal void AddOriginToClient(long bytes)
        {
            Interlocked.Add(ref _BytesOriginToClient, bytes);
            Interlocked.Exchange(ref _LastActivityTicks, DateTime.UtcNow.Ticks);
        }

        internal DateTime LastActivityUtc => new DateTime(Interlocked.Read(ref _LastActivityTicks), DateTimeKind.Utc);

        // Start draining: the connection closes at the deadline unless it ends first. A drain already started keeps its
        // earlier deadline.
        internal void BeginDrain(DateTime deadlineUtc)
        {
            Interlocked.CompareExchange(ref _DrainDeadlineTicks, deadlineUtc.Ticks, 0);
        }

        // Close with a reset (RST) instead of a normal close, so the peer learns that the other side failed.
        internal static void CloseSocket(Socket socket, bool reset)
        {
            try
            {
                if (reset) socket.LingerState = new LingerOption(true, 0);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                socket.Close();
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
