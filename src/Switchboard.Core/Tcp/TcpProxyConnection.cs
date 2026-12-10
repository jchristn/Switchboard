#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Buffers;
    using System.Diagnostics;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// One connection accepted on a TCP listener, from accept to close: its sockets, the endpoint and origin it uses, its
    /// connect timings, byte counts, server name, and the reason it is closed. Owned by <see cref="TcpProxyService"/>.
    /// Counters, timings, and the close request are thread-safe; the sockets are used by the relay only.
    /// </summary>
    public sealed class TcpProxyConnection : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Connection number, unique within the process.
        /// </summary>
        public long Id { get; }

        /// <summary>
        /// Connection GUID: the correlation id on the connection's log lines and its TCP session history record.
        /// </summary>
        public Guid ConnectionGUID { get; } = Guid.NewGuid();

        /// <summary>
        /// Listener the connection arrived on.
        /// </summary>
        public string ListenerId { get; }

        /// <summary>
        /// The client's address and port, or null when it could not be read. On a listener with
        /// <c>AcceptProxyProtocol</c> this is the source the load balancer's PROXY header named once the header was read
        /// and honored (v7.1, E9), and the peer's address otherwise (<see cref="PeerEndPoint"/>). The IP filter, TCP
        /// session history, analytics, spans, and the outbound PROXY v2 header use this value.
        /// </summary>
        public IPEndPoint? ClientEndPoint { get; internal set; }

        /// <summary>
        /// The address and port of the socket's peer (the load balancer when a PROXY header was honored), or null when it
        /// could not be read. Never changes.
        /// </summary>
        public IPEndPoint? PeerEndPoint { get; }

        /// <summary>
        /// The address and port the client connected to, or null when it could not be read: the destination a honored
        /// PROXY header named, else the accepted socket's local end point.
        /// </summary>
        public IPEndPoint? LocalEndPoint { get; internal set; }

        /// <summary>
        /// True when a valid inbound PROXY protocol header (<c>PROXY</c> or <c>LOCAL</c>) was read from a trusted peer
        /// and consumed before relaying (v7.1, E9).
        /// </summary>
        public bool ProxyProtocolReceived { get; internal set; }

        /// <summary>
        /// What happened to the inbound PROXY protocol header, or null when the listener does not accept one (or the
        /// connection closed before it was looked at).
        /// </summary>
        public ProxyProtocolInboundResultEnum? ProxyProtocolResult { get; internal set; }

        /// <summary>
        /// The endpoint the connection is relayed for (a snapshot taken when it opened), or null before one is found.
        /// </summary>
        public TcpEndpoint? Endpoint { get; internal set; }

        /// <summary>
        /// The origin the connection is relayed to, or null before one is connected.
        /// </summary>
        public OriginServer? Origin { get; internal set; }

        /// <summary>
        /// The origin address and port connected to, or null before one is connected.
        /// </summary>
        public IPEndPoint? OriginEndPoint { get; internal set; }

        /// <summary>
        /// When the connection was accepted (UTC).
        /// </summary>
        public DateTime AcceptedUtc { get; }

        /// <summary>
        /// When the connection was accepted, as a <see cref="Stopwatch.GetTimestamp"/> value.
        /// </summary>
        public long AcceptedTimestamp { get; }

        /// <summary>
        /// When the origin was connected and the PROXY v2 header sent (UTC), or null before then.
        /// </summary>
        public DateTime? OriginConnectedUtc { get; internal set; }

        /// <summary>
        /// Milliseconds from accept until the origin was connected and the PROXY v2 header sent, including failed
        /// attempts, or null before then.
        /// </summary>
        public double? ConnectLatencyMs { get; internal set; }

        /// <summary>
        /// Milliseconds spent resolving the connected origin's host name, or null when no lookup was made.
        /// </summary>
        public double? DnsMs { get; internal set; }

        /// <summary>
        /// Milliseconds of the successful TCP handshake with the origin, or null before then.
        /// </summary>
        public double? TcpConnectMs { get; internal set; }

        /// <summary>
        /// Milliseconds spent writing the PROXY v2 header, or null when none was sent.
        /// </summary>
        public double? ProxyHeaderMs { get; internal set; }

        /// <summary>
        /// Origins dialed (successful and failed attempts).
        /// </summary>
        public int ConnectAttempts { get; internal set; }

        /// <summary>
        /// True when a PROXY v2 header was sent to the origin.
        /// </summary>
        public bool ProxyProtocolSent { get; internal set; }

        /// <summary>
        /// Server name capture, or null when <c>CaptureSni</c> is off for the listener.
        /// </summary>
        public TlsSniCapture? Sni { get; internal set; }

        /// <summary>
        /// When the dial to the serving origin started (<see cref="Stopwatch"/> timestamp, host name lookup included), or 0.
        /// Each dial attempt overwrites it, so after a connect it belongs to the connected origin.
        /// </summary>
        public long OriginConnectStartTimestamp { get; internal set; } = 0;

        /// <summary>
        /// When the serving origin was connected and the PROXY v2 header sent (<see cref="Stopwatch"/> timestamp), or 0.
        /// </summary>
        public long OriginConnectedTimestamp { get; internal set; } = 0;

        /// <summary>
        /// Connections open on the listener's TCP endpoint when this one was accepted, itself included (analytics peak
        /// concurrency); 0 when not counted.
        /// </summary>
        public long Concurrent { get; internal set; } = 0;

        /// <summary>
        /// Bytes read from the client and written to the origin.
        /// </summary>
        public long BytesClientToOrigin => Interlocked.Read(ref _BytesClientToOrigin);

        /// <summary>
        /// Bytes read from the origin and written to the client.
        /// </summary>
        public long BytesOriginToClient => Interlocked.Read(ref _BytesOriginToClient);

        /// <summary>
        /// The reason the service asked the connection to close, or null while it is open or when it ended by itself.
        /// </summary>
        public TcpCloseReasonEnum? CloseRequestedReason
        {
            get
            {
                int value = Volatile.Read(ref _CloseReason);
                return value < 0 ? null : (TcpCloseReasonEnum)value;
            }
        }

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
        /// The close reason a drain deadline applies: <see cref="TcpCloseReasonEnum.ShutDown"/> when the listener stopped
        /// or the instance is shutting down, otherwise <see cref="TcpCloseReasonEnum.Drained"/>.
        /// </summary>
        public TcpCloseReasonEnum DrainReason => (TcpCloseReasonEnum)Volatile.Read(ref _DrainReason);

        /// <summary>
        /// Cancelled when the connection must close. Never null until disposed.
        /// </summary>
        public CancellationToken Token => _Cts.Token;

        #endregion

        #region Internal-Members

        internal Socket Client { get; }

        internal Socket? OriginSocket { get; set; }

        internal Activity? RelaySpan { get; set; }

        // Why no origin was connected (the last dial failure, or NoHealthyOrigin), and the last origin tried.
        internal TcpCloseReasonEnum? DialFailure { get; set; }

        internal string? LastTriedOrigin { get; set; }

        // The listener's settings as its host was started with (PROXY protocol settings are read at startup), or null.
        internal Settings.TcpListenerSettings? ListenerSettings { get; set; }

        // Client bytes read while looking for an optional PROXY header that was not there; relayed before anything else.
        internal byte[]? ClientPrefix { get; set; }

        // The last read or write error of the client's stream and of an origin's stream (TcpSocketStream), so a session
        // handler's exception can be told apart from a reset it only passed on.
        internal System.IO.IOException? LastClientStreamError
        {
            get => Volatile.Read(ref _LastClientStreamError);
            set => Volatile.Write(ref _LastClientStreamError, value);
        }

        internal System.IO.IOException? LastOriginStreamError
        {
            get => Volatile.Read(ref _LastOriginStreamError);
            set => Volatile.Write(ref _LastOriginStreamError, value);
        }

        // True when a TCP session handler (E8) serves the connection instead of the byte relay.
        internal bool IsHandlerSession { get; set; }

        // The session handler's context (E8), kept for the completion summary's State (E6); null for the byte relay.
        internal TcpSessionContext? HandlerContext { get; set; }

        // The origin a session handler's open origin connection uses (the latest dial), or null when it has none open.
        // The sweep drains the session when this origin drains or leaves the endpoint.
        internal OriginServer? HandlerOrigin
        {
            get => Volatile.Read(ref _HandlerOrigin);
            set => Volatile.Write(ref _HandlerOrigin, value);
        }

        // How a relay through TcpRelay.PumpAsync inside a session handler ended (ClientFin, OriginFin, ClientRst,
        // OriginRst), or null. The first value kept.
        internal TcpCloseReasonEnum? ObservedReason
        {
            get
            {
                int value = Volatile.Read(ref _ObservedReason);
                return value < 0 ? null : (TcpCloseReasonEnum)value;
            }
        }

        #endregion

        #region Private-Members

        private readonly CancellationTokenSource _Cts;
        private long _BytesClientToOrigin = 0;
        private long _BytesOriginToClient = 0;
        private long _LastActivityTicks;
        private long _DrainDeadlineTicks = 0;
        private int _DrainReason = (int)TcpCloseReasonEnum.Drained;
        private int _UndrainCancelsDrain = 0;
        private int _CloseReason = -1;
        private int _FirstFin = 0;
        private int _Disposed = 0;
        private int _ObservedReason = -1;
        private OriginServer? _HandlerOrigin = null;
        private CancellationTokenSource? _DrainCts = null;
        private System.IO.IOException? _LastClientStreamError = null;
        private System.IO.IOException? _LastOriginStreamError = null;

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
            AcceptedTimestamp = Stopwatch.GetTimestamp();
            _LastActivityTicks = AcceptedUtc.Ticks;
            _Cts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
            try { PeerEndPoint = client.RemoteEndPoint as IPEndPoint; } catch (SocketException) { } catch (ObjectDisposedException) { }
            ClientEndPoint = PeerEndPoint;
            try { LocalEndPoint = client.LocalEndPoint as IPEndPoint; } catch (SocketException) { } catch (ObjectDisposedException) { }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Ask the connection to close. The first reason given is kept. Thread-safe; does nothing after disposal.
        /// </summary>
        /// <param name="reason">Close reason.</param>
        public void RequestClose(TcpCloseReasonEnum reason)
        {
            Interlocked.CompareExchange(ref _CloseReason, (int)reason, -1);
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
            CancellationTokenSource? drain = Interlocked.Exchange(ref _DrainCts, null);
            drain?.Dispose();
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

        // A byte moved that is not counted (a session handler's origin traffic); resets the idle clock only.
        internal void NoteActivity()
        {
            Interlocked.Exchange(ref _LastActivityTicks, DateTime.UtcNow.Ticks);
        }

        // Keeps the first relay end a session handler's PumpAsync observed.
        internal void NoteObserved(TcpCloseReasonEnum reason)
        {
            Interlocked.CompareExchange(ref _ObservedReason, (int)reason, -1);
        }

        // The token a session handler watches for a drain (E8): cancelled when the drain starts, before the deadline.
        // Created once, only for handler sessions, so relayed connections allocate nothing for it.
        internal CancellationToken CreateDrainToken()
        {
            CancellationTokenSource cts = new CancellationTokenSource();
            CancellationTokenSource? existing = Interlocked.CompareExchange(ref _DrainCts, cts, null);
            if (existing != null)
            {
                cts.Dispose();
                cts = existing;
            }
            if (DrainDeadlineUtc.HasValue) CancelDrainToken(cts);
            return cts.Token;
        }

        // Records the first side to end its stream (1 client, 2 origin), when its FIN is read and before it is passed on.
        internal void NoteFin(bool client)
        {
            Interlocked.CompareExchange(ref _FirstFin, client ? 1 : 2, 0);
        }

        // True when the client ended its stream first.
        internal bool ClientFinFirst => Volatile.Read(ref _FirstFin) == 1;

        internal DateTime LastActivityUtc => new DateTime(Interlocked.Read(ref _LastActivityTicks), DateTimeKind.Utc);

        // Milliseconds since accept, at full timer resolution.
        internal double ElapsedMs(long nowTimestamp)
        {
            return Stopwatch.GetElapsedTime(AcceptedTimestamp, nowTimestamp).TotalMilliseconds;
        }

        // Start draining: the connection closes at the deadline unless it ends first, with the given reason. A drain
        // already started keeps its earlier deadline and reason.
        internal void BeginDrain(DateTime deadlineUtc, TcpCloseReasonEnum reason)
        {
            if (Interlocked.CompareExchange(ref _DrainDeadlineTicks, deadlineUtc.Ticks, 0) == 0)
            {
                Volatile.Write(ref _DrainReason, (int)reason);
                CancellationTokenSource? drain = Volatile.Read(ref _DrainCts);
                if (drain != null) CancelDrainToken(drain);
            }
        }

        // A drain started by an origin drain with options (7.2.0, OriginDrainOptions): an undrain before the deadline
        // cancels it. Set right after BeginDrain by the sweep; cleared by CancelDrain.
        internal bool UndrainCancelsDrain
        {
            get => Volatile.Read(ref _UndrainCancelsDrain) == 1;
            set => Volatile.Write(ref _UndrainCancelsDrain, value ? 1 : 0);
        }

        // Cancel a drain that has not closed the connection yet (7.2.0: its origin was undrained before the deadline). A
        // session handler's DrainToken stays cancelled; DrainDeadlineUtc reads null again. Returns true when a drain was
        // cancelled.
        internal bool CancelDrain()
        {
            if (Interlocked.Exchange(ref _UndrainCancelsDrain, 0) == 0) return false;
            long ticks = Interlocked.Read(ref _DrainDeadlineTicks);
            if (ticks == 0) return false;
            Volatile.Write(ref _DrainReason, (int)TcpCloseReasonEnum.Drained);
            return Interlocked.CompareExchange(ref _DrainDeadlineTicks, 0, ticks) == ticks;
        }

        private static void CancelDrainToken(CancellationTokenSource cts)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (AggregateException)
            {
                // A handler's drain callback threw; the drain goes on.
            }
        }

        // Close gracefully: end the stream to the peer (FIN), then read and discard what the peer still sends until it
        // ends its stream too, and close. Reading to the peer's end matters: closing a socket with unread data sends a
        // reset on Linux. A peer that has not ended its stream within the timeout (it never reads, or keeps the
        // connection open after the FIN) or that fails is reset, so the wait is bounded. Returns true for a FIN close.
        internal static async Task<bool> CloseGracefullyAsync(Socket socket, int timeoutMs)
        {
            bool ended = false;
            try
            {
                // Already shut down when the stream to this peer was ended by a half-close.
                socket.Shutdown(SocketShutdown.Send);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            byte[] buffer = ArrayPool<byte>.Shared.Rent(4096);
            try
            {
                using (CancellationTokenSource cts = new CancellationTokenSource(Math.Max(1, timeoutMs)))
                {
                    while (true)
                    {
                        int read = await socket.ReceiveAsync(new Memory<byte>(buffer), SocketFlags.None, cts.Token).ConfigureAwait(false);
                        if (read == 0)
                        {
                            ended = true;
                            break;
                        }
                    }
                }
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            CloseSocket(socket, !ended);
            return ended;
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
