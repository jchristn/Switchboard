#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Buffers;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The TCP proxy (v7). For each connection a <see cref="TcpListenerHost"/> accepts, it:
    /// <list type="number">
    /// <item>finds the TCP endpoint that serves the listener (<see cref="SwitchboardSettings.TcpEndpoints"/>, read
    /// per connection, so a configuration reload applies to the next connection);</item>
    /// <item>on a listener with <c>AcceptProxyProtocol</c>, reads and removes the load balancer's PROXY protocol v2 header
    /// from a trusted peer, so the client address below is the real client's (v7.1, E9), and closes the connection when
    /// the header is required and missing, malformed, or late, or the peer is not trusted;</item>
    /// <item>checks the endpoint's IP filter against the client address;</item>
    /// <item>when the endpoint names a session handler (<see cref="TcpEndpoint.Handler"/>, v7.1, E8), hands the connection
    /// to the handler the embedding application registered under that key (<see cref="SwitchboardCallbacks.TcpSessionHandlers"/>)
    /// instead of the steps below; the handler dials origins through <see cref="TcpSessionContext.DialOriginAsync"/>,
    /// which applies the same origin choice, failover, and PROXY protocol header;</item>
    /// <item>chooses origins once (<see cref="TcpOriginSelector"/>) and connects to them in order within
    /// <c>ConnectTimeoutMs</c> each (host name lookup included), so a refused or silent origin fails over to the next
    /// one;</item>
    /// <item>writes the PROXY protocol v2 header when the endpoint asks for it;</item>
    /// <item>relays bytes both ways with pooled buffers until both sides finish, either side resets, or a limit
    /// closes the connection, reading the TLS server name from the client's first bytes when the listener's
    /// <c>CaptureSni</c> is on (<see cref="TlsSniCapture"/>);</item>
    /// <item>classifies the close (<see cref="TcpCloseReasonEnum"/>) and hands a <see cref="TcpSessionRecord"/> to the
    /// <see cref="TcpSessionCaptureService"/> when the TCP history policy keeps it.</item>
    /// </list>
    /// Half-close: when one side ends its stream (sends FIN), the proxy ends the stream to the other side and keeps
    /// relaying the opposite direction until it ends too; the side that ended first is the close reason
    /// (<c>ClientFin</c>, <c>OriginFin</c>). A reset or error on either side resets both (<c>ClientRst</c>,
    /// <c>OriginRst</c>). A connection closed by a drain or shutdown ends both streams with a FIN and is reset only when a
    /// side has not ended its stream within <see cref="GracefulCloseTimeoutMs"/>. A background sweep (every 200 ms) applies <c>IdleTimeoutMs</c> (no byte in either direction),
    /// <c>MaxConnectionLifetimeMs</c>, and drains: a connection whose endpoint was deleted or moved to another
    /// listener, whose origin left the endpoint, or whose origin is draining is closed <c>DrainTimeoutMs</c> after the
    /// change (after the origin's drain started, for an origin drain) unless it ends first. Thread-safe.
    /// </summary>
    public sealed class TcpProxyService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Size of each pooled relay buffer, in bytes. Value is 65536.
        /// </summary>
        public const int BufferSize = 65536;

        /// <summary>
        /// Interval of the sweep that applies idle, lifetime, and drain limits, in milliseconds. Value is 200.
        /// </summary>
        public const int SweepIntervalMs = 200;

        /// <summary>
        /// Longest wait, in milliseconds, for a peer to end its stream after a drain or shutdown closed the connection
        /// with a FIN. A side that has not ended its stream by then (for example, one that never reads) is reset. Value
        /// is 1000.
        /// </summary>
        public const int GracefulCloseTimeoutMs = 1000;

        /// <summary>
        /// How long, in milliseconds, a TCP session handler (v7.1, E8) has to return after the proxy closes its connection
        /// (idle timeout, lifetime limit, drain deadline, shutdown) and cancels its token. A handler still running then has
        /// its client and origin sockets reset, so its reads and writes fail; one still running
        /// <see cref="HandlerAbandonMs"/> after that is left to finish on its own and the connection is recorded as
        /// closed. Value is 1000.
        /// </summary>
        public const int HandlerExitGraceMs = 1000;

        /// <summary>
        /// How long, in milliseconds, after its sockets were reset a TCP session handler that still has not returned is
        /// waited for before it is abandoned (see <see cref="HandlerExitGraceMs"/>). Value is 5000.
        /// </summary>
        public const int HandlerAbandonMs = 5000;

        /// <summary>
        /// Connections currently open (from accept to close), across every listener. Thread-safe.
        /// </summary>
        public int OpenConnections => _Connections.Count;

        /// <summary>
        /// The instance id on live sessions (<see cref="TcpActiveSession.InstanceId"/>): the session capture service's,
        /// else <c>Analytics.InstanceId</c> as resolved by <see cref="AnalyticsSettings.ResolveInstanceId"/>.
        /// </summary>
        public string InstanceId { get; }

        /// <summary>
        /// The TCP session history writer, or null when there is none (no database). Set before the first connection.
        /// </summary>
        public TcpSessionCaptureService? Sessions { get; }

        /// <summary>
        /// Relayed connections whose close log line was written (and whose open line was too, unless only the close
        /// line was kept because the connection did not close cleanly), since startup. Thread-safe.
        /// </summary>
        public long ConnectionLogsWritten => Interlocked.Read(ref _LogsWritten);

        /// <summary>
        /// Relayed connections whose open and close log lines were not written because the connection fell outside
        /// its <c>History</c> sample, since startup. Thread-safe.
        /// </summary>
        public long ConnectionLogsSampledOut => Interlocked.Read(ref _LogsSampledOut);

        /// <summary>
        /// Relayed connections whose open and close log lines were not written because their <c>History</c> policy is
        /// disabled, since startup. Thread-safe.
        /// </summary>
        public long ConnectionLogsDisabled => Interlocked.Read(ref _LogsDisabled);

        /// <summary>
        /// Analytics recorder: one record per connection at close (ANALYTICS.md), the TCP origin connect setup, and the
        /// <c>TcpFailovers</c> counter. Null records nothing.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder? Analytics { get; set; } = null;

        /// <summary>
        /// New identifiers of running listeners renamed since startup (shared with the gateway and the management API). A
        /// listener's TCP endpoint is the one whose <c>Listener</c> names its running identifier or the one it was renamed
        /// to; connections, sessions, telemetry, and analytics keep the running identifier. Default is an empty map; null
        /// is ignored.
        /// </summary>
        public ListenerAliasMap ListenerAliases
        {
            get => _ListenerAliases;
            set => _ListenerAliases = value ?? _ListenerAliases;
        }

        /// <summary>
        /// The embedding application's callbacks, read once per accepted connection for its TCP session handler
        /// (<see cref="SwitchboardCallbacks.TcpSessionHandlers"/>, v7.1, E8) and its completion summary
        /// (<see cref="SwitchboardCallbacks.TcpSessionCompleted"/>, E6). <see cref="SwitchboardDaemon"/> sets it to its own
        /// <see cref="SwitchboardDaemon.Callbacks"/> when it creates the proxy (at start) and whenever that is assigned, so
        /// an assignment applies to connections accepted afterwards. Null resolves no handler. Default is null. Thread-safe.
        /// </summary>
        public SwitchboardCallbacks? Callbacks
        {
            get => Volatile.Read(ref _Callbacks);
            set => Volatile.Write(ref _Callbacks, value);
        }

        /// <summary>
        /// The completion queue for <see cref="SwitchboardCallbacks.TcpSessionCompleted"/> (plan item E6), shared with the
        /// gateway. The daemon replaces the proxy's own instance with the one it owns and drains at shutdown. Never null.
        /// </summary>
        internal CompletionDispatcher Completion
        {
            get => _Completion;
            set => _Completion = value ?? _Completion;
        }

        #endregion

        #region Private-Members

        private const string _Header = "[TcpProxyService] ";
        private readonly SwitchboardSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly ConcurrentDictionary<long, TcpProxyConnection> _Connections = new ConcurrentDictionary<long, TcpProxyConnection>();
        private readonly ConcurrentDictionary<string, IpAddressMatcher> _Matchers = new ConcurrentDictionary<string, IpAddressMatcher>(StringComparer.Ordinal);
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly Task _SweepTask;
        private long _NextId = 0;
        private long _LogsWritten = 0;
        private long _LogsSampledOut = 0;
        private long _LogsDisabled = 0;
        private int _Disposed = 0;
        private ListenerAliasMap _ListenerAliases = new ListenerAliasMap();
        private SwitchboardCallbacks? _Callbacks = null;
        private CompletionDispatcher _Completion = new CompletionDispatcher();
        private readonly ConcurrentDictionary<string, byte> _WarnedHandlerKeys = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start the sweep.
        /// </summary>
        /// <param name="settings">Settings; <see cref="SwitchboardSettings.TcpEndpoints"/> and
        /// <see cref="SwitchboardSettings.Origins"/> are read live. Cannot be null.</param>
        /// <param name="logging">Logging; may be null.</param>
        /// <param name="sessions">TCP session history writer; null records no sessions.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> is null.</exception>
        public TcpProxyService(SwitchboardSettings settings, LoggingModule? logging, TcpSessionCaptureService? sessions = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            Sessions = sessions;
            InstanceId = sessions?.InstanceId ?? _Settings.Analytics.ResolveInstanceId(_Settings.Management.Port);
            _SweepTask = Task.Run(() => SweepLoopAsync(_Cts.Token));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The TCP endpoint that serves a listener now, or null: the one whose <c>Listener</c> names the listener's running
        /// identifier, else the one that names the identifier it was renamed to (<see cref="ListenerAliases"/>). Thread-safe.
        /// </summary>
        /// <param name="listenerId">Listener identifier; null returns null.</param>
        /// <returns>The endpoint, or null.</returns>
        public TcpEndpoint? FindEndpoint(string? listenerId)
        {
            if (String.IsNullOrEmpty(listenerId)) return null;
            List<TcpEndpoint>? endpoints = _Settings.TcpEndpoints;
            if (endpoints == null) return null;
            TcpEndpoint? found = endpoints.FirstOrDefault(e => e != null && String.Equals(e.Listener, listenerId, StringComparison.OrdinalIgnoreCase));
            if (found != null) return found;
            string? alias = _ListenerAliases.AliasFor(listenerId);
            if (alias == null) return null;
            return endpoints.FirstOrDefault(e => e != null && String.Equals(e.Listener, alias, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The identifier of the TCP endpoint that serves a listener now, or null. Thread-safe.
        /// </summary>
        /// <param name="listenerId">Listener identifier.</param>
        /// <returns>Identifier, or null.</returns>
        public string? EndpointIdentifierFor(string? listenerId)
        {
            return FindEndpoint(listenerId)?.Identifier;
        }

        /// <summary>
        /// True when a TCP session handler factory is registered under a key in the current <see cref="Callbacks"/>
        /// (v7.1, E8). Thread-safe.
        /// </summary>
        /// <param name="key">Handler key; null or empty returns false.</param>
        /// <returns>True when a connection to an endpoint naming the key would be served by a handler.</returns>
        public bool HasHandler(string? key)
        {
            return ResolveHandler(key) != null;
        }

        /// <summary>
        /// A snapshot of the open connections. Thread-safe.
        /// </summary>
        /// <returns>Connections. Never null.</returns>
        public List<TcpProxyConnection> Snapshot()
        {
            return _Connections.Values.ToList();
        }

        /// <summary>
        /// The open connections as live session rows (<c>/tcp-sessions/active</c>). Thread-safe.
        /// </summary>
        /// <returns>Rows, in no particular order. Never null.</returns>
        public List<TcpActiveSession> ActiveSessions()
        {
            DateTime now = DateTime.UtcNow;
            long nowTimestamp = Stopwatch.GetTimestamp();
            List<TcpActiveSession> rows = new List<TcpActiveSession>(_Connections.Count);
            foreach (TcpProxyConnection c in _Connections.Values)
            {
                IPEndPoint? origin = c.OriginEndPoint;
                rows.Add(new TcpActiveSession
                {
                    ConnectionGUID = c.ConnectionGUID,
                    InstanceId = InstanceId,
                    ListenerId = c.ListenerId,
                    TcpEndpointIdentifier = c.Endpoint?.Identifier,
                    OriginIdentifier = c.Origin?.Identifier,
                    ClientAddress = AddressOf(c.ClientEndPoint),
                    ClientPort = c.ClientEndPoint?.Port ?? 0,
                    PeerAddress = c.ProxyProtocolReceived ? AddressOf(c.PeerEndPoint) : null,
                    ProxyProtocolReceived = c.ProxyProtocolReceived,
                    OriginAddress = AddressOf(origin),
                    OriginPort = origin?.Port,
                    ConnectedUtc = c.AcceptedUtc,
                    OriginConnectedUtc = c.OriginConnectedUtc,
                    AgeMs = Math.Round(c.ElapsedMs(nowTimestamp), 3),
                    BytesFromClient = c.BytesClientToOrigin,
                    BytesToClient = c.BytesOriginToClient,
                    ProxyProtocol = c.ProxyProtocolSent,
                    SniHostname = c.Sni?.HostName,
                    Draining = c.DrainDeadlineUtc.HasValue
                });
            }
            return rows;
        }

        /// <summary>
        /// Open connections relayed for one endpoint (including connections still choosing an origin). Thread-safe.
        /// </summary>
        /// <param name="endpointIdentifier">Endpoint identifier.</param>
        /// <returns>Count.</returns>
        public int CountForEndpoint(string endpointIdentifier)
        {
            return _Connections.Values.Count(c => c.Endpoint != null && String.Equals(c.Endpoint.Identifier, endpointIdentifier, StringComparison.Ordinal));
        }

        /// <summary>
        /// Open connections of one endpoint that are draining (will be closed at their drain deadline). Thread-safe.
        /// </summary>
        /// <param name="endpointIdentifier">Endpoint identifier.</param>
        /// <returns>Count.</returns>
        public int DrainingForEndpoint(string endpointIdentifier)
        {
            return _Connections.Values.Count(c => c.DrainDeadlineUtc.HasValue && c.Endpoint != null
                && String.Equals(c.Endpoint.Identifier, endpointIdentifier, StringComparison.Ordinal));
        }

        /// <summary>
        /// Take a connection a listener accepted. Returns at once; the connection is handled in the background.
        /// After <see cref="Dispose"/> the connection is closed. No inbound PROXY protocol header is read (use the
        /// overload that takes the listener's settings). Thread-safe.
        /// </summary>
        /// <param name="listenerId">Listener identifier. Cannot be null.</param>
        /// <param name="client">Accepted socket; owned by the service from here on. Cannot be null.</param>
        /// <param name="release">Called once when the connection closes (the listener's open count); may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="listenerId"/> or <paramref name="client"/> is null.</exception>
        public void Accept(string listenerId, Socket client, Action? release)
        {
            Accept(listenerId, client, release, null);
        }

        /// <summary>
        /// Take a connection a listener accepted, with the settings the listener was started with. Returns at once; the
        /// connection is handled in the background. When the listener's <c>AcceptProxyProtocol</c> is not <c>None</c>,
        /// the load balancer's PROXY protocol v2 header is read and removed before anything is relayed (v7.1, E9). After
        /// <see cref="Dispose"/> the connection is closed. Thread-safe.
        /// </summary>
        /// <param name="listenerId">Listener identifier. Cannot be null.</param>
        /// <param name="client">Accepted socket; owned by the service from here on. Cannot be null.</param>
        /// <param name="release">Called once when the connection closes (the listener's open count); may be null.</param>
        /// <param name="listener">The listener's settings as started (the PROXY protocol settings are read from it); null
        /// reads no PROXY header.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="listenerId"/> or <paramref name="client"/> is null.</exception>
        public void Accept(string listenerId, Socket client, Action? release, TcpListenerSettings? listener)
        {
            ArgumentNullException.ThrowIfNull(listenerId);
            ArgumentNullException.ThrowIfNull(client);

            if (Volatile.Read(ref _Disposed) == 1)
            {
                TcpProxyConnection.CloseSocket(client, true);
                release?.Invoke();
                return;
            }

            TcpProxyConnection connection = new TcpProxyConnection(Interlocked.Increment(ref _NextId), listenerId, client, _Cts.Token);
            connection.ListenerSettings = listener;
            if (CaptureSniFor(listenerId)) connection.Sni = new TlsSniCapture(connection.AcceptedTimestamp);
            _Connections[connection.Id] = connection;

            // Analytics gauges ConnectionsOpen, ConnectionsPeak, ConnectionsOpened, ConnectionsClosed (listener, protocol).
            TcpEndpoint? acceptEndpoint = FindEndpoint(listenerId);
            Switchboard.Core.Analytics.AnalyticsOpenCell? openCell = Analytics?.Connections.Cell(
                listenerId,
                acceptEndpoint != null && acceptEndpoint.ProxyProtocol == TcpProxyProtocolEnum.V2
                    ? nameof(AnalyticsProtocolEnum.TcpProxyV2)
                    : nameof(AnalyticsProtocolEnum.Tcp));
            openCell?.Open();
            Switchboard.Core.Analytics.AnalyticsOpenCell? inFlightCell = Analytics?.InFlight.Cell(listenerId, acceptEndpoint?.Identifier);
            connection.Concurrent = inFlightCell?.Open() ?? 0;
            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleAsync(connection).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // Nothing escapes the background task; an unexpected failure closes the connection.
                    _Logging?.Warn(_Header + "connection " + connection.ConnectionGUID + " failed: " + e.GetType().Name + ": " + e.Message);
                }
                finally
                {
                    openCell?.Close();
                    inFlightCell?.Close();
                    _Connections.TryRemove(connection.Id, out _);
                    connection.Dispose();
                    release?.Invoke();
                }
            });
        }

        /// <summary>
        /// Record a connection the listener closed at accept because <c>MaxConnections</c> was reached
        /// (<see cref="TcpCloseReasonEnum.RejectedLimit"/>): its analytics record, and a TCP session when the TCP history
        /// policy keeps it. Call before closing the socket. Thread-safe; never throws.
        /// </summary>
        /// <param name="listenerId">Listener identifier.</param>
        /// <param name="client">The rejected socket; its addresses are read, it is not closed.</param>
        public void RecordRejectedLimit(string listenerId, Socket client)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder? recorder = Analytics;
            if (recorder != null && recorder.Enabled)
            {
                long now = Stopwatch.GetTimestamp();
                RecordAnalytics(recorder, listenerId, FindEndpoint(listenerId), null, TcpCloseReasonEnum.RejectedLimit, now, 0, 0, 0, 0, 0);
            }

            Action<TcpSessionSummary>? completed = Volatile.Read(ref _Callbacks)?.TcpSessionCompleted;
            if ((Sessions == null && completed == null) || client == null) return;
            TcpSessionRecord? rejected = null;
            try
            {
                IPEndPoint? remote = null;
                try { remote = client.RemoteEndPoint as IPEndPoint; } catch (SocketException) { } catch (ObjectDisposedException) { }
                TcpEndpoint? endpoint = FindEndpoint(listenerId);
                HistoryPolicy policy = ResolveLogPolicy(endpoint, listenerId);
                DateTime now = DateTime.UtcNow;
                rejected = new TcpSessionRecord
                {
                    ConnectionGUID = Guid.NewGuid(),
                    ListenerId = listenerId ?? "",
                    TcpEndpointIdentifier = endpoint?.Identifier,
                    ClientAddress = AddressOf(remote),
                    ClientPort = remote?.Port ?? 0,
                    ConnectedUtc = now,
                    ClosedUtc = now,
                    DurationMs = 0,
                    CloseReason = TcpCloseReasonEnum.RejectedLimit,
                    Outcome = TcpOutcomeEnum.Rejected
                };
                Sessions?.Submit(rejected, HistoryPolicyResolver.Decide(policy, true, Random.Shared.NextDouble()));
            }
            catch (Exception e)
            {
                _Logging?.Debug(_Header + "could not record a rejected connection on listener " + listenerId + ": " + e.Message);
            }

            if (completed != null) ReportCompletion(completed, rejected, null, null);
        }

        /// <summary>
        /// Start draining the open connections of one listener (its host stopped accepting): each closes when it ends by
        /// itself, or at its endpoint's <c>DrainTimeoutMs</c> capped at <c>Shutdown.DrainTimeoutMs</c>, with the close
        /// reason <see cref="TcpCloseReasonEnum.ShutDown"/>. Thread-safe.
        /// </summary>
        /// <param name="listenerId">Listener identifier; null or empty does nothing.</param>
        public void DrainListener(string? listenerId)
        {
            if (String.IsNullOrEmpty(listenerId)) return;
            TimeSpan cap = TimeSpan.FromMilliseconds(Math.Max(0, _Settings.Shutdown?.DrainTimeoutMs ?? 0));
            DateTime now = DateTime.UtcNow;
            foreach (TcpProxyConnection c in _Connections.Values)
            {
                if (!String.Equals(c.ListenerId, listenerId, StringComparison.OrdinalIgnoreCase)) continue;
                TimeSpan drain = TimeSpan.FromMilliseconds(c.Endpoint?.DrainTimeoutMs ?? 0);
                StartDrain(c, now + (drain < cap ? drain : cap), TcpCloseReasonEnum.ShutDown, "listener " + listenerId + " stopped accepting");
            }
            Sweep();
        }

        /// <summary>
        /// Wait until no connection is open, or the timeout passes. Thread-safe.
        /// </summary>
        /// <param name="timeout">Longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when every connection closed in time.</returns>
        public async Task<bool> WaitForIdleAsync(TimeSpan timeout, CancellationToken token = default)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (!_Connections.IsEmpty)
            {
                if (DateTime.UtcNow >= deadline) return false;
                await Task.Delay(25, token).ConfigureAwait(false);
            }
            return true;
        }

        /// <summary>
        /// Close every connection at once (<see cref="TcpCloseReasonEnum.ShutDown"/>) and stop the sweep, then wait for the
        /// connections to finish closing, so their session records and completion summaries are handed on before the
        /// history writer and the completion queue stop. A plain relay is waited for up to 2 seconds. A TCP session handler
        /// is waited for through its whole exit window: <see cref="HandlerExitGraceMs"/> to return, then its sockets are
        /// reset and it gets <see cref="HandlerAbandonMs"/> more before it is abandoned and its session recorded (so
        /// Dispose can take up to about 9 seconds when a handler ignores its token). Thread-safe and idempotent.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;
            bool handlers = false;
            foreach (TcpProxyConnection c in _Connections.Values)
            {
                // A connection still being set up counts when its listener's endpoint names a handler.
                if (c.IsHandlerSession || !String.IsNullOrEmpty(FindEndpoint(c.ListenerId)?.Handler)) handlers = true;
                c.RequestClose(TcpCloseReasonEnum.ShutDown);
            }
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _SweepTask.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }

            // A handler session ends after its exit grace, the socket reset, its abandon window, and a graceful close.
            int waitMs = handlers ? HandlerExitGraceMs + HandlerAbandonMs + GracefulCloseTimeoutMs + 2000 : 2000;
            if (!WaitForIdleAsync(TimeSpan.FromMilliseconds(waitMs)).GetAwaiter().GetResult())
                _Logging?.Warn(_Header + _Connections.Count + " connection(s) still closing after " + waitMs + " ms at shutdown");
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task HandleAsync(TcpProxyConnection connection)
        {
            string listenerId = connection.ListenerId;
            double roll = Random.Shared.NextDouble();
            Activity? acceptSpan = TcpTelemetry.StartSpan("accept", ActivityKind.Server);
            try
            {
                acceptSpan?.SetTag("switchboard.listener", listenerId);
                acceptSpan?.SetTag("switchboard.tcp.connection_guid", connection.ConnectionGUID.ToString());
                if (IncludeClientAddress && connection.ClientEndPoint != null)
                    acceptSpan?.SetTag("client.address", connection.ClientEndPoint.Address.ToString());

                TcpEndpoint? live = FindEndpoint(listenerId);
                if (live == null)
                {
                    TcpTelemetry.RecordConnection(listenerId, null, null, TcpTelemetry.Outcome.NoEndpoint);
                    acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.NoEndpoint);
                    _Logging?.Debug(_Header + "connection " + connection.ConnectionGUID + " on listener " + listenerId + " closed: no TCP endpoint serves the listener");
                    SubmitSession(connection, null, TcpCloseReasonEnum.NoEndpoint, roll);
                    return;
                }

                // A snapshot: the connection keeps the settings it opened with.
                TcpEndpoint endpoint = live.Clone();
                connection.Endpoint = endpoint;
                acceptSpan?.SetTag("switchboard.endpoint", endpoint.Identifier);

                // The load balancer's PROXY header (E9) is read and removed first: the IP filter, the SNI capture, and the
                // relay see the client's stream and address, not the balancer's.
                TcpCloseReasonEnum? headerClose = await ConsumeProxyHeaderAsync(connection, endpoint, acceptSpan).ConfigureAwait(false);
                if (headerClose.HasValue)
                {
                    if (headerClose.Value == TcpCloseReasonEnum.ProxyProtocolRejected)
                    {
                        TcpTelemetry.RecordConnection(listenerId, endpoint.Identifier, null, TcpTelemetry.Outcome.RejectedProxyProtocol);
                        acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.RejectedProxyProtocol);
                        _Logging?.Debug(_Header + "connection " + connection.ConnectionGUID + " on listener " + listenerId + " closed: PROXY protocol header "
                            + ProxyProtocolV2.LabelOf(connection.ProxyProtocolResult ?? ProxyProtocolInboundResultEnum.Invalid));
                    }
                    if (TcpCloseReasons.ToOutcome(headerClose.Value) == TcpOutcomeEnum.Drained)
                        await TcpProxyConnection.CloseGracefullyAsync(connection.Client, GracefulCloseTimeoutMs).ConfigureAwait(false);
                    else
                        TcpProxyConnection.CloseSocket(connection.Client, true);
                    SubmitSession(connection, endpoint, headerClose.Value, roll);
                    return;
                }

                if (IncludeClientAddress && connection.ProxyProtocolReceived && connection.ClientEndPoint != null)
                {
                    acceptSpan?.SetTag("client.address", connection.ClientEndPoint.Address.ToString());
                    if (connection.PeerEndPoint != null) acceptSpan?.SetTag("network.peer.address", connection.PeerEndPoint.Address.ToString());
                }

                // The IP filter runs before origin choice.
                if (!IsClientAllowed(endpoint, connection.ClientEndPoint))
                {
                    TcpTelemetry.RecordConnection(listenerId, endpoint.Identifier, null, TcpTelemetry.Outcome.RejectedFilter);
                    acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.RejectedFilter);
                    _Logging?.Debug(_Header + "connection " + connection.ConnectionGUID + " to endpoint " + endpoint.Identifier + " rejected by the IP filter");
                    TcpProxyConnection.CloseSocket(connection.Client, true);
                    SubmitSession(connection, endpoint, TcpCloseReasonEnum.RejectedFilter, roll);
                    return;
                }

                // A session handler (E8) serves the connection instead of the byte relay. A key with no registered factory
                // fails closed (D2): the connection is closed at once and counted.
                string? handlerKey = endpoint.Handler;
                if (handlerKey != null)
                {
                    ITcpSessionHandlerFactory? factory = ResolveHandler(handlerKey);
                    if (factory == null)
                    {
                        TcpTelemetry.RecordConnection(listenerId, endpoint.Identifier, null, TcpTelemetry.Outcome.HandlerNotRegistered);
                        TcpTelemetry.RecordHandlerSession(TcpTelemetry.HandlerOutcome.NotRegistered);
                        HookTelemetry.End(null, HookTelemetry.HookName.TcpSession, HookTelemetry.Outcome.NotRegistered, -1, HookTelemetry.Reason.NotRegistered);
                        acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.HandlerNotRegistered);
                        WarnHandlerNotRegistered(connection, endpoint, handlerKey);
                        TcpProxyConnection.CloseSocket(connection.Client, true);
                        SubmitSession(connection, endpoint, TcpCloseReasonEnum.HandlerError, roll);
                        return;
                    }

                    acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.Handled);
                    ActivityContext parent = acceptSpan?.Context ?? default;
                    acceptSpan?.Dispose();
                    acceptSpan = null;
                    TcpCloseReasonEnum handled = await RunHandlerAsync(connection, endpoint, live, handlerKey, factory, roll, parent).ConfigureAwait(false);
                    SubmitSession(connection, endpoint, handled, roll);
                    return;
                }

                OriginServer? origin = (await ConnectAsync(connection, endpoint, live, connection.Token).ConfigureAwait(false))?.Origin;
                if (origin == null)
                {
                    TcpCloseReasonEnum reason;
                    if (connection.Token.IsCancellationRequested)
                    {
                        // Closed while dialing (shutdown or drain); not a dial failure.
                        reason = connection.CloseRequestedReason ?? TcpCloseReasonEnum.ShutDown;
                    }
                    else
                    {
                        reason = connection.DialFailure ?? TcpCloseReasonEnum.NoHealthyOrigin;
                        TcpTelemetry.RecordConnectDuration(listenerId, endpoint.Identifier, connection.LastTriedOrigin,
                            connection.ElapsedMs(Stopwatch.GetTimestamp()) / 1000.0, TcpCloseReasons.LabelOf(reason));
                    }

                    TcpTelemetry.RecordConnection(listenerId, endpoint.Identifier, null, TcpTelemetry.Outcome.NoOrigin);
                    acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.NoOrigin);
                    acceptSpan?.SetTag("switchboard.tcp.close_reason", TcpCloseReasons.LabelOf(reason));
                    _Logging?.Warn(_Header + "connection " + connection.ConnectionGUID + " to endpoint " + endpoint.Identifier + " closed ("
                        + TcpCloseReasons.LabelOf(reason) + "): no origin available or reachable");
                    if (TcpCloseReasons.ToOutcome(reason) == TcpOutcomeEnum.Drained)
                        await TcpProxyConnection.CloseGracefullyAsync(connection.Client, GracefulCloseTimeoutMs).ConfigureAwait(false);
                    else
                        TcpProxyConnection.CloseSocket(connection.Client, true);
                    SubmitSession(connection, endpoint, reason, roll);
                    return;
                }

                acceptSpan?.SetTag("switchboard.origin", origin.Identifier);
                acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.Relayed);
                acceptSpan?.Dispose();
                acceptSpan = null;

                try
                {
                    TcpCloseReasonEnum reason = await RelayAsync(connection, endpoint, origin, roll).ConfigureAwait(false);
                    SubmitSession(connection, endpoint, reason, roll);
                }
                finally
                {
                    origin.TcpConnectionClosed();
                }
            }
            finally
            {
                acceptSpan?.Dispose();
            }
        }

        // E9: on a listener with AcceptProxyProtocol, decide trust from the peer, read the header from a trusted peer, and
        // take the client's address from it. Returns null to go on, or the reason to close the connection with:
        // ProxyProtocolRejected, or the close requested while reading (shutdown). Counted once per connection on
        // switchboard_proxy_protocol_inbound_total. No allocation and no read when the listener accepts no header.
        private async Task<TcpCloseReasonEnum?> ConsumeProxyHeaderAsync(TcpProxyConnection connection, TcpEndpoint endpoint, Activity? span)
        {
            TcpListenerSettings? listener = connection.ListenerSettings;
            if (listener == null || listener.AcceptProxyProtocol == TcpAcceptProxyProtocolEnum.None) return null;

            bool optional = listener.AcceptProxyProtocol == TcpAcceptProxyProtocolEnum.V2Optional;
            IPEndPoint? peer = connection.PeerEndPoint;
            bool trusted = peer != null && TrustedProxiesMatcher(listener).Contains(peer.Address);
            ProxyProtocolInboundResultEnum result;
            if (!trusted)
            {
                result = ProxyProtocolInboundResultEnum.Untrusted;
            }
            else
            {
                ProxyProtocolV2ReadResult read;
                try
                {
                    read = await ProxyProtocolV2.ReadAsync(connection.Client, optional, listener.ProxyHeaderTimeoutMs, connection.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Closed while waiting for the header (shutdown or drain); not the peer's fault.
                    return connection.CloseRequestedReason ?? TcpCloseReasonEnum.ShutDown;
                }

                result = read.Result;
                if (read.Header != null)
                {
                    connection.ProxyProtocolReceived = true;
                    if (read.Header.Source != null)
                    {
                        connection.ClientEndPoint = read.Header.Source;
                        connection.LocalEndPoint = read.Header.Destination;
                    }
                }
                else if (read.Prefix.Length > 0)
                {
                    connection.ClientPrefix = read.Prefix;
                }

                // The server name window starts when the client's own bytes can start.
                if (connection.Sni != null) connection.Sni = new TlsSniCapture(Stopwatch.GetTimestamp());
            }

            connection.ProxyProtocolResult = result;
            string label = ProxyProtocolV2.LabelOf(result);
            TcpTelemetry.RecordProxyProtocolInbound(connection.ListenerId, label);
            span?.SetTag("switchboard.tcp.proxy_protocol", label);

            bool pass = result == ProxyProtocolInboundResultEnum.Accepted
                || result == ProxyProtocolInboundResultEnum.Local
                || result == ProxyProtocolInboundResultEnum.Absent
                || (result == ProxyProtocolInboundResultEnum.Untrusted && optional);
            return pass ? null : TcpCloseReasonEnum.ProxyProtocolRejected;
        }

        private IpAddressMatcher TrustedProxiesMatcher(TcpListenerSettings listener)
        {
            List<string> entries = listener.TrustedProxies;
            string key = String.Join(",", entries);
            return _Matchers.GetOrAdd(key, _ => new IpAddressMatcher(entries));
        }

        // Client addresses go to logs and spans only where request history would record them.
        private bool IncludeClientAddress => _Settings.RequestHistory != null && _Settings.RequestHistory.Enable;

        private TcpListenerSettings? ListenerSettings(string listenerId)
        {
            List<TcpListenerSettings>? listeners = _Settings.Listeners?.Tcp;
            if (listeners == null) return null;
            string? alias = _ListenerAliases.AliasFor(listenerId);
            foreach (TcpListenerSettings l in listeners)
            {
                if (l == null) continue;
                if (String.Equals(l.Id, listenerId, StringComparison.OrdinalIgnoreCase)) return l;
                if (alias != null && String.Equals(l.Id, alias, StringComparison.OrdinalIgnoreCase)) return l;
            }
            return null;
        }

        private bool CaptureSniFor(string listenerId)
        {
            TcpListenerSettings? listener = ListenerSettings(listenerId);
            return listener == null || listener.CaptureSni;
        }

        // The TCP history policy (session records and log lines): the endpoint's History, then the listener's, then the
        // default (record everything).
        private HistoryPolicy ResolveLogPolicy(TcpEndpoint? endpoint, string listenerId)
        {
            return HistoryPolicyResolver.Resolve(endpoint?.History, ListenerSettings(listenerId)?.History);
        }

        // Every connection ends here once: its analytics record, its TCP session record, then its completion summary (E6).
        private void SubmitSession(TcpProxyConnection connection, TcpEndpoint? endpoint, TcpCloseReasonEnum reason, double roll)
        {
            RecordClosed(connection, endpoint, reason);

            TcpSessionCaptureService? sessions = Sessions;
            Action<TcpSessionSummary>? completed = Volatile.Read(ref _Callbacks)?.TcpSessionCompleted;
            if (sessions == null && completed == null) return;
            TcpSessionRecord? record = null;
            try
            {
                record = BuildRecord(connection, endpoint, reason);
                if (sessions != null)
                {
                    HistoryPolicy policy = ResolveLogPolicy(endpoint, connection.ListenerId);
                    HistoryDecisionEnum decision = HistoryPolicyResolver.Decide(policy, TcpCloseReasons.IsError(reason), roll);
                    sessions.Submit(record, decision);
                }
            }
            catch (Exception e)
            {
                _Logging?.Debug(_Header + "could not record TCP session " + connection.ConnectionGUID + ": " + e.Message);
            }

            if (completed != null) ReportCompletion(completed, record, endpoint?.Handler, connection.HandlerContext?.State);
        }

        // Queue the connection's summary for the application's callback (E6), or count it as dropped when no record could
        // be built. Called only when a callback is assigned.
        private void ReportCompletion(Action<TcpSessionSummary> callback, TcpSessionRecord? record, string? handlerKey, object? state)
        {
            if (record == null)
            {
                HookTelemetry.RecordCompletionDropped(HookTelemetry.CompletionKind.TcpSession);
                return;
            }

            TcpSessionSummary summary = new TcpSessionSummary
            {
                ConnectionId = record.ConnectionGUID,
                ListenerId = record.ListenerId ?? "",
                EndpointId = record.TcpEndpointIdentifier,
                HandlerKey = handlerKey,
                OriginId = record.OriginIdentifier,
                ClientAddress = record.ClientAddress,
                ClientPort = record.ClientPort,
                PeerAddress = record.PeerAddress,
                ProxyProtocolReceived = record.ProxyProtocolReceived,
                SniHostname = record.SniHostname,
                ConnectedUtc = record.ConnectedUtc,
                ClosedUtc = record.ClosedUtc,
                DurationMs = record.DurationMs,
                BytesFromClient = record.BytesFromClient,
                BytesToClient = record.BytesToClient,
                ConnectAttempts = record.ConnectAttempts,
                CloseReason = record.CloseReason,
                Outcome = record.Outcome,
                State = state
            };
            int capacity = Volatile.Read(ref _Callbacks)?.CompletionQueueCapacity ?? SwitchboardCallbacks.DefaultCompletionQueueCapacity;
            _Completion.Enqueue(callback, summary, capacity);
        }

        private static TcpSessionRecord BuildRecord(TcpProxyConnection connection, TcpEndpoint? endpoint, TcpCloseReasonEnum reason)
        {
            long nowTimestamp = Stopwatch.GetTimestamp();
            double durationMs = connection.ElapsedMs(nowTimestamp);
            IPEndPoint? origin = connection.OriginConnectedUtc.HasValue ? connection.OriginEndPoint : null;
            return new TcpSessionRecord
            {
                ConnectionGUID = connection.ConnectionGUID,
                ListenerId = connection.ListenerId,
                TcpEndpointIdentifier = endpoint?.Identifier,
                OriginIdentifier = origin != null ? connection.Origin?.Identifier : null,
                ClientAddress = AddressOf(connection.ClientEndPoint),
                ClientPort = connection.ClientEndPoint?.Port ?? 0,
                PeerAddress = connection.ProxyProtocolReceived ? AddressOf(connection.PeerEndPoint) : null,
                ProxyProtocolReceived = connection.ProxyProtocolReceived,
                OriginAddress = AddressOf(origin),
                OriginPort = origin?.Port,
                ConnectedUtc = connection.AcceptedUtc,
                OriginConnectedUtc = connection.OriginConnectedUtc,
                ClosedUtc = connection.AcceptedUtc.AddTicks(TimeSpan.FromMilliseconds(durationMs).Ticks),
                ConnectLatencyMs = connection.ConnectLatencyMs,
                DnsMs = connection.DnsMs,
                TcpConnectMs = connection.TcpConnectMs,
                ProxyHeaderMs = connection.ProxyHeaderMs,
                ConnectAttempts = connection.ConnectAttempts,
                DurationMs = Math.Round(durationMs, 3),
                BytesFromClient = connection.BytesClientToOrigin,
                BytesToClient = connection.BytesOriginToClient,
                CloseReason = reason,
                Outcome = TcpCloseReasons.ToOutcome(reason),
                ProxyProtocol = connection.ProxyProtocolSent,
                SniHostname = connection.Sni?.HostName
            };
        }

        private static string? AddressOf(IPEndPoint? endPoint)
        {
            if (endPoint == null) return null;
            IPAddress address = endPoint.Address.IsIPv4MappedToIPv6 ? endPoint.Address.MapToIPv4() : endPoint.Address;
            return address.ToString();
        }

        private bool IsClientAllowed(TcpEndpoint endpoint, IPEndPoint? client)
        {
            IpFilterPolicy filter = endpoint.IpFilter;
            if (!filter.Enabled) return true;
            if (client == null) return false;

            string key = String.Join(",", filter.Cidrs);
            IpAddressMatcher matcher = _Matchers.GetOrAdd(key, _ => new IpAddressMatcher(filter.Cidrs));
            if (_Matchers.Count > 1024) _Matchers.Clear();

            bool listed = matcher.Contains(client.Address);
            return filter.Mode == IpFilterModeEnum.Allow ? listed : !listed;
        }

        // Try the candidates in order. The origin's connection count is taken before the attempt, so concurrent
        // connections cannot pass MaxParallelRequests together; a failed attempt gives it back. Candidates come from the
        // live endpoint, whose round-robin cursor is shared by every connection; the snapshot's own cursor starts over
        // on every clone, which sent every new connection to the first origin. When no origin connects (null),
        // connection.DialFailure says why: the last dial failure, or NoHealthyOrigin when none could be tried. The
        // successful attempt carries its own socket; only the plain relay also keeps it on the connection
        // (OriginSocket), since a handler session may hold several origin connections.
        private async Task<TcpDialAttempt?> ConnectAsync(TcpProxyConnection connection, TcpEndpoint endpoint, TcpEndpoint live, CancellationToken token)
        {
            // Hash (7.4.0) orders by the client address: the PROXY v2 source when one was accepted, else the peer.
            string? hashKey = live.LoadBalancing == LoadBalancingMode.Hash ? connection.ClientEndPoint?.Address.ToString() : null;
            List<OriginServer> candidates = TcpOriginSelector.Candidates(live, _Settings.Origins, DateTime.UtcNow, null, hashKey);
            string? firstFailed = null;
            OriginServer? failed = null;
            foreach (OriginServer origin in candidates)
            {
                if (token.IsCancellationRequested) return null;
                if (failed != null)
                {
                    // Moving on after a dial failure; the analytics counter names the origin that failed.
                    Switchboard.Core.Analytics.AnalyticsRecorder? recorder = Analytics;
                    recorder?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(
                        Switchboard.Core.Analytics.AnalyticsCounterNames.TcpFailovers,
                        connection.ListenerId,
                        null,
                        endpoint.Identifier,
                        failed.Parent?.Identifier ?? failed.Identifier));
                    failed = null;
                }

                origin.TcpConnectionOpened();
                // Checked after the count is taken (7.4.1): a drain that started since the candidates were listed, for example
                // while an earlier candidate was dialed, gets no new connection once it reports none open.
                if (origin.TcpConnections > origin.MaxParallelRequests || origin.IsDraining)
                {
                    origin.TcpConnectionClosed();
                    continue;
                }

                connection.ConnectAttempts++;
                connection.LastTriedOrigin = origin.Identifier;
                TcpDialAttempt attempt = await TryConnectAsync(connection, endpoint, origin, token).ConfigureAwait(false);
                if (attempt.Socket == null)
                {
                    origin.TcpConnectionClosed();
                    if (attempt.Failure != null)
                    {
                        connection.DialFailure = DialFailureReason(attempt.Failure);
                        if (firstFailed == null) firstFailed = origin.Identifier;
                        failed = origin;
                    }
                    continue;
                }

                attempt.Origin = origin;
                if (!connection.IsHandlerSession) connection.OriginSocket = attempt.Socket;
                connection.Origin = origin;
                connection.OriginEndPoint = attempt.RemoteEndPoint;
                connection.DnsMs = attempt.DnsMs;
                connection.TcpConnectMs = attempt.TcpConnectMs;
                if (firstFailed != null) TcpTelemetry.RecordFailover(connection.ListenerId, endpoint.Identifier, firstFailed, origin.Identifier);
                return attempt;
            }

            if (connection.DialFailure == null) connection.DialFailure = TcpCloseReasonEnum.NoHealthyOrigin;
            return null;
        }

        private static TcpCloseReasonEnum DialFailureReason(string failure)
        {
            if (failure == TcpTelemetry.ConnectFailure.Timeout) return TcpCloseReasonEnum.ConnectTimeout;
            if (failure == TcpTelemetry.ConnectFailure.DnsError) return TcpCloseReasonEnum.DnsError;
            return TcpCloseReasonEnum.ConnectRefused;
        }

        private async Task<TcpDialAttempt> TryConnectAsync(TcpProxyConnection connection, TcpEndpoint endpoint, OriginServer origin, CancellationToken token)
        {
            TcpDialAttempt attempt = new TcpDialAttempt();
            Activity? span = TcpTelemetry.StartSpan("connect", ActivityKind.Client);
            span?.SetTag("switchboard.endpoint", endpoint.Identifier);
            span?.SetTag("switchboard.origin", origin.Identifier);
            span?.SetTag("server.address", origin.Hostname);
            span?.SetTag("server.port", origin.Port);

            Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            string? failure = null;
            try
            {
                socket.NoDelay = true;
                connection.OriginConnectStartTimestamp = Stopwatch.GetTimestamp();
                using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(endpoint.ConnectTimeoutMs);
                    try
                    {
                        // The host name lookup is timed on its own, within the same ConnectTimeoutMs.
                        IPAddress[] addresses;
                        if (origin.Address != null)
                        {
                            addresses = new IPAddress[] { origin.Address };
                        }
                        else if (IPAddress.TryParse(IpAddressMatcher.StripZoneAndBrackets(origin.Hostname), out IPAddress? literal))
                        {
                            addresses = new IPAddress[] { literal };
                        }
                        else
                        {
                            long dnsStart = Stopwatch.GetTimestamp();
                            addresses = await Dns.GetHostAddressesAsync(origin.Hostname, timeout.Token).ConfigureAwait(false);
                            attempt.DnsMs = Stopwatch.GetElapsedTime(dnsStart).TotalMilliseconds;
                            if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
                        }

                        long connectStart = Stopwatch.GetTimestamp();
                        await socket.ConnectAsync(addresses, origin.Port, timeout.Token).ConfigureAwait(false);
                        attempt.TcpConnectMs = Stopwatch.GetElapsedTime(connectStart).TotalMilliseconds;
                        try { attempt.RemoteEndPoint = socket.RemoteEndPoint as IPEndPoint; } catch (SocketException) { }
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        failure = TcpTelemetry.ConnectFailure.Timeout;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // The connection is closing; not the origin's fault.
                socket.Dispose();
                span?.Dispose();
                return attempt;
            }
            catch (SocketException e)
            {
                failure = e.SocketErrorCode switch
                {
                    SocketError.ConnectionRefused => TcpTelemetry.ConnectFailure.Refused,
                    SocketError.TimedOut => TcpTelemetry.ConnectFailure.Timeout,
                    SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => TcpTelemetry.ConnectFailure.DnsError,
                    _ => TcpTelemetry.ConnectFailure.Error
                };
            }
            catch (ObjectDisposedException)
            {
                failure = TcpTelemetry.ConnectFailure.Error;
            }

            if (failure != null)
            {
                socket.Dispose();
                attempt.Failure = failure;
                attempt.TcpConnectMs = null;
                attempt.RemoteEndPoint = null;
                TcpTelemetry.RecordConnectFailure(connection.ListenerId, endpoint.Identifier, origin.Identifier, failure);
                TcpOriginSelector.RecordConnectResult(origin, false, _Logging, Analytics);
                span?.SetStatus(ActivityStatusCode.Error, failure);
                span?.SetTag("error.type", failure);
                span?.Dispose();
                _Logging?.Debug(_Header + "connection " + connection.ConnectionGUID + ": connect to origin " + origin.Identifier + " failed (" + failure + ")");
                return attempt;
            }

            TcpOriginSelector.RecordConnectResult(origin, true, _Logging, Analytics);
            span?.Dispose();
            attempt.Socket = socket;
            return attempt;
        }

        private async Task<TcpCloseReasonEnum> RelayAsync(TcpProxyConnection connection, TcpEndpoint endpoint, OriginServer origin, double logRoll)
        {
            Socket client = connection.Client;
            Socket server = connection.OriginSocket!;
            string listenerId = connection.ListenerId;

            TcpTelemetry.RecordConnection(listenerId, endpoint.Identifier, origin.Identifier, TcpTelemetry.Outcome.Relayed);
            TcpTelemetry.RecordActive(listenerId, endpoint.Identifier, origin.Identifier, 1);

            // One roll per connection, shared by the session record and both log lines, so a sampled connection logs both
            // lines; a connection that does not close cleanly can still keep the close line.
            HistoryPolicy logPolicy = ResolveLogPolicy(endpoint, listenerId);
            HistoryDecisionEnum openDecision = LogOpen(connection, endpoint, "origin " + origin.Identifier, logPolicy, logRoll);

            TcpCloseReasonEnum? observed = null;
            try
            {
                await SendProxyHeaderAsync(connection, endpoint, origin, server, connection.Token).ConfigureAwait(false);
                MarkOriginConnected(connection, endpoint, origin);

                // The relay is the shared TcpRelay (also behind TcpRelay.PumpAsync for session handlers) over socket streams
                // that count bytes as they are written on. Bytes read while looking for an optional PROXY header that was
                // not there are the client's: the client stream returns them first, and the SNI capture sees them first.
                TagList upTags = TcpTelemetry.BytesTags(listenerId, endpoint.Identifier, origin.Identifier, TcpTelemetry.Direction.ClientToOrigin);
                TagList downTags = TcpTelemetry.BytesTags(listenerId, endpoint.Identifier, origin.Identifier, TcpTelemetry.Direction.OriginToClient);
                byte[]? prefix = connection.ClientPrefix;
                connection.ClientPrefix = null;
                TcpSocketStream clientStream = new TcpSocketStream(client, connection, true, false, true, upTags, downTags, prefix);
                TcpSocketStream originStream = new TcpSocketStream(server, connection, false, false, true, upTags, downTags, null);
                observed = await TcpRelay.RunAsync(clientStream, originStream, connection.Token).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                observed = TcpCloseReasonEnum.OriginRst;
            }
            catch (ObjectDisposedException)
            {
                observed = TcpCloseReasonEnum.OriginRst;
            }
            catch (OperationCanceledException)
            {
            }

            // A close the service asked for (idle, lifetime, drain, shutdown) wins.
            TcpCloseReasonEnum reason = connection.CloseRequestedReason ?? observed ?? TcpCloseReasonEnum.ClientRst;
            TcpOutcomeEnum outcome = TcpCloseReasons.ToOutcome(reason);
            if (outcome == TcpOutcomeEnum.Drained)
            {
                // A drain or shutdown ends both streams with a FIN, so clients reconnect without an error; a side that
                // does not end its stream within GracefulCloseTimeoutMs is reset.
                await Task.WhenAll(
                    TcpProxyConnection.CloseGracefullyAsync(client, GracefulCloseTimeoutMs),
                    TcpProxyConnection.CloseGracefullyAsync(server, GracefulCloseTimeoutMs)).ConfigureAwait(false);
            }
            else
            {
                bool reset = outcome != TcpOutcomeEnum.Clean;
                TcpProxyConnection.CloseSocket(client, reset);
                TcpProxyConnection.CloseSocket(server, reset);
            }

            double seconds = connection.ElapsedMs(Stopwatch.GetTimestamp()) / 1000.0;
            string label = TcpCloseReasons.LabelOf(reason);
            TcpTelemetry.RecordActive(listenerId, endpoint.Identifier, origin.Identifier, -1);
            TcpTelemetry.RecordDuration(listenerId, endpoint.Identifier, origin.Identifier, seconds, label);
            TcpTelemetry.RecordConnectionBytes(connection.BytesClientToOrigin, connection.BytesOriginToClient);
            LogClose(connection, endpoint, "origin " + origin.Identifier, label, seconds, reason, openDecision, logPolicy, logRoll);
            return reason;
        }

        // The PROXY protocol v2 header toward an origin, when the endpoint asks for it, carrying the client's address.
        private async Task SendProxyHeaderAsync(TcpProxyConnection connection, TcpEndpoint endpoint, OriginServer origin, Socket server, CancellationToken token)
        {
            if (endpoint.ProxyProtocol != TcpProxyProtocolEnum.V2 || connection.ClientEndPoint == null || connection.LocalEndPoint == null) return;
            long headerStart = Stopwatch.GetTimestamp();
            byte[] header = ProxyProtocolV2.Build(connection.ClientEndPoint, connection.LocalEndPoint, connection.ListenerId);
            await SendAllAsync(server, header, header.Length, token).ConfigureAwait(false);
            connection.ProxyHeaderMs = Stopwatch.GetElapsedTime(headerStart).TotalMilliseconds;
            connection.ProxyProtocolSent = true;
            Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(
                Switchboard.Core.Analytics.AnalyticsCounterNames.ProxyV2HeaderBytes,
                connection.ListenerId,
                null,
                endpoint.Identifier,
                origin.Parent?.Identifier ?? origin.Identifier), header.Length);
        }

        // Connected: origin connected and the PROXY v2 header sent. Recorded once per connection (a session handler's
        // first successful dial).
        private void MarkOriginConnected(TcpProxyConnection connection, TcpEndpoint endpoint, OriginServer origin)
        {
            long connectedTimestamp = Stopwatch.GetTimestamp();
            double latencyMs = connection.ElapsedMs(connectedTimestamp);
            connection.ConnectLatencyMs = Math.Round(latencyMs, 3);
            connection.OriginConnectedUtc = connection.AcceptedUtc.AddTicks(TimeSpan.FromMilliseconds(latencyMs).Ticks);
            TcpTelemetry.RecordConnectDuration(connection.ListenerId, endpoint.Identifier, origin.Identifier, latencyMs / 1000.0, TcpTelemetry.ConnectOutcome.Connected);
            connection.OriginConnectedTimestamp = connectedTimestamp;
            RecordOriginConnectSetup(connection, endpoint, origin);
        }

        // The open log line of a relayed or handled connection, when its history policy keeps it.
        private HistoryDecisionEnum LogOpen(TcpProxyConnection connection, TcpEndpoint endpoint, string target, HistoryPolicy logPolicy, double logRoll)
        {
            HistoryDecisionEnum openDecision = HistoryPolicyResolver.Decide(logPolicy, false, logRoll);
            if (openDecision == HistoryDecisionEnum.Record)
            {
                _Logging?.Info(_Header + "connection " + connection.ConnectionGUID + " opened: listener " + connection.ListenerId + ", endpoint " + endpoint.Identifier
                    + ", " + target
                    + (IncludeClientAddress && connection.ClientEndPoint != null ? ", client " + connection.ClientEndPoint : ""));
            }
            return openDecision;
        }

        // The close log line and the log counters. A sampled-out connection that did not close cleanly can keep the line.
        private void LogClose(
            TcpProxyConnection connection,
            TcpEndpoint endpoint,
            string target,
            string label,
            double seconds,
            TcpCloseReasonEnum reason,
            HistoryDecisionEnum openDecision,
            HistoryPolicy logPolicy,
            double logRoll)
        {
            HistoryDecisionEnum closeDecision = openDecision == HistoryDecisionEnum.SampledOut
                ? HistoryPolicyResolver.Decide(logPolicy, TcpCloseReasons.IsError(reason), logRoll)
                : openDecision;
            if (closeDecision == HistoryDecisionEnum.Record)
            {
                Interlocked.Increment(ref _LogsWritten);
                _Logging?.Info(_Header + "connection " + connection.ConnectionGUID + " closed (" + label + "): endpoint " + endpoint.Identifier
                    + ", " + target + ", duration " + seconds.ToString("0.###") + "s, bytes client to origin "
                    + connection.BytesClientToOrigin + ", origin to client " + connection.BytesOriginToClient);
            }
            else if (closeDecision == HistoryDecisionEnum.Disabled)
            {
                Interlocked.Increment(ref _LogsDisabled);
            }
            else
            {
                Interlocked.Increment(ref _LogsSampledOut);
            }
        }

        private ITcpSessionHandlerFactory? ResolveHandler(string? key)
        {
            if (String.IsNullOrEmpty(key)) return null;
            SwitchboardCallbacks? callbacks = Callbacks;
            if (callbacks == null) return null;
            return callbacks.TcpSessionHandlers.TryGetValue(key, out ITcpSessionHandlerFactory? factory) ? factory : null;
        }

        // D2: warn once per endpoint and key (then at Debug), so a standalone server that loads an embedded configuration
        // says why its connections close, without a line per connection.
        private void WarnHandlerNotRegistered(TcpProxyConnection connection, TcpEndpoint endpoint, string key)
        {
            string text = "connection " + connection.ConnectionGUID + " to endpoint " + endpoint.Identifier + " closed: no TCP session handler is registered under key '"
                + key + "' (" + HookHandlerValidator.WarningCode + "); register a factory in SwitchboardCallbacks.TcpSessionHandlers or clear the endpoint's Handler";
            if (_WarnedHandlerKeys.Count > 1024) _WarnedHandlerKeys.Clear();
            if (_WarnedHandlerKeys.TryAdd(endpoint.Identifier + "|" + key, 0)) _Logging?.Warn(_Header + text);
            else _Logging?.Debug(_Header + text);
        }

        // E8: run the endpoint's session handler for one connection and close it when the handler is done. Returns the
        // close reason.
        private async Task<TcpCloseReasonEnum> RunHandlerAsync(
            TcpProxyConnection connection,
            TcpEndpoint endpoint,
            TcpEndpoint live,
            string key,
            ITcpSessionHandlerFactory factory,
            double logRoll,
            ActivityContext parent)
        {
            string listenerId = connection.ListenerId;
            connection.IsHandlerSession = true;
            TcpTelemetry.RecordConnection(listenerId, endpoint.Identifier, null, TcpTelemetry.Outcome.Handled);
            TcpTelemetry.RecordActive(listenerId, endpoint.Identifier, null, 1);
            HistoryPolicy logPolicy = ResolveLogPolicy(endpoint, listenerId);
            HistoryDecisionEnum openDecision = LogOpen(connection, endpoint, "handler " + key, logPolicy, logRoll);

            // The client stream counts what the handler reads from and writes to the client; origin streams count nothing
            // (their traffic only resets the idle clock), so the session's byte counts are the client's.
            TagList upTags = TcpTelemetry.BytesTags(listenerId, endpoint.Identifier, null, TcpTelemetry.Direction.ClientToOrigin);
            TagList downTags = TcpTelemetry.BytesTags(listenerId, endpoint.Identifier, null, TcpTelemetry.Direction.OriginToClient);
            byte[]? prefix = connection.ClientPrefix;
            connection.ClientPrefix = null;
            TcpSocketStream clientStream = new TcpSocketStream(connection.Client, connection, true, true, true, upTags, downTags, prefix);
            CancellationToken drainToken = connection.CreateDrainToken();
            TcpSessionContext context = new TcpSessionContext(this, connection, endpoint, live, key, clientStream, drainToken);
            connection.HandlerContext = context;

            Activity? span = HookTelemetry.Start(HookTelemetry.HookName.TcpSession, endpoint.Identifier, parent);
            span?.SetTag("switchboard.listener", listenerId);
            span?.SetTag("switchboard.tcp.connection_guid", connection.ConnectionGUID.ToString());

            ITcpSessionHandler? handler = null;
            Task? run = null;
            Exception? failure = null;
            try
            {
                handler = factory.Create(context);
                if (handler == null) throw new InvalidOperationException("The TCP session handler factory registered under key '" + key + "' returned null.");
                run = handler.RunAsync(context, connection.Token);
                if (run == null) throw new InvalidOperationException("The TCP session handler registered under key '" + key + "' returned a null task.");
                failure = await AwaitHandlerAsync(run, connection, context, clientStream, key).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                failure = e;
            }

            bool abandoned = run != null && !run.IsCompleted;
            string outcome;
            TcpCloseReasonEnum reason = ClassifyHandlerEnd(connection, failure, out outcome);
            TcpOutcomeEnum group = TcpCloseReasons.ToOutcome(reason);

            if (outcome == TcpTelemetry.HandlerOutcome.Error && failure != null)
            {
                // D4: the request ID and the exception type only; never the message, which may carry what the client sent.
                _Logging?.Warn(_Header + "connection " + connection.ConnectionGUID + " to endpoint " + endpoint.Identifier + ": TCP session handler '" + key
                    + "' failed (" + failure.GetType().FullName + "); the connection was reset");
            }

            // Close: a FIN when the handler ended the session or the proxy drained it (a final reply is not lost to a
            // reset), else a reset. Origin connections the handler left open close the same way.
            bool gentle = group == TcpOutcomeEnum.Drained || reason == TcpCloseReasonEnum.HandlerClosed;
            context.End(!gentle && group != TcpOutcomeEnum.Clean);
            if (gentle) await TcpProxyConnection.CloseGracefullyAsync(connection.Client, GracefulCloseTimeoutMs).ConfigureAwait(false);
            else TcpProxyConnection.CloseSocket(connection.Client, group != TcpOutcomeEnum.Clean);

            if (handler != null && !abandoned) await DisposeHandlerAsync(handler, connection, key).ConfigureAwait(false);

            double seconds = connection.ElapsedMs(Stopwatch.GetTimestamp()) / 1000.0;
            string label = TcpCloseReasons.LabelOf(reason);
            string? lastOrigin = connection.OriginConnectedUtc.HasValue ? connection.Origin?.Identifier : null;
            TcpTelemetry.RecordActive(listenerId, endpoint.Identifier, null, -1);
            TcpTelemetry.RecordDuration(listenerId, endpoint.Identifier, lastOrigin, seconds, label);
            TcpTelemetry.RecordConnectionBytes(connection.BytesClientToOrigin, connection.BytesOriginToClient);
            TcpTelemetry.RecordHandlerSession(outcome);
            bool error = outcome == TcpTelemetry.HandlerOutcome.Error;
            if (span != null)
            {
                span.SetTag("switchboard.tcp.close_reason", label);
                span.SetTag("switchboard.tcp.handler_outcome", outcome);
                if (lastOrigin != null) span.SetTag("switchboard.origin", lastOrigin);
                if (error) span.SetTag("error.type", failure?.GetType().FullName ?? "handler_error");
            }

            // The session's time is on switchboard_tcp_connection_duration_seconds, so the hook histogram is skipped (-1).
            HookTelemetry.End(span, HookTelemetry.HookName.TcpSession, error ? HookTelemetry.Outcome.Error : HookTelemetry.Outcome.Ok, -1, error ? HookTelemetry.Reason.Exception : null);

            LogClose(connection, endpoint, "handler " + key + (lastOrigin != null ? ", origin " + lastOrigin : ""), label, seconds, reason, openDecision, logPolicy, logRoll);
            return reason;
        }

        // Wait for the handler. When the proxy closes the connection (its token is cancelled), the handler gets
        // HandlerExitGraceMs to return; then its sockets are reset so its reads and writes fail, and after HandlerAbandonMs
        // more it is abandoned. Returns the handler's exception, or null.
        private async Task<Exception?> AwaitHandlerAsync(Task run, TcpProxyConnection connection, TcpSessionContext context, TcpSocketStream clientStream, string key)
        {
            if (!run.IsCompleted)
            {
                TaskCompletionSource closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using (connection.Token.Register(() => closing.TrySetResult()))
                {
                    await Task.WhenAny(run, closing.Task).ConfigureAwait(false);
                }

                if (!run.IsCompleted)
                {
                    await Task.WhenAny(run, Task.Delay(HandlerExitGraceMs)).ConfigureAwait(false);
                    if (!run.IsCompleted)
                    {
                        clientStream.Abort();
                        context.AbortOrigins();
                        await Task.WhenAny(run, Task.Delay(HandlerAbandonMs)).ConfigureAwait(false);
                        if (!run.IsCompleted)
                        {
                            _Logging?.Warn(_Header + "connection " + connection.ConnectionGUID + ": TCP session handler '" + key + "' did not return "
                                + (HandlerExitGraceMs + HandlerAbandonMs) + " ms after the connection closed; it was abandoned");
                            _ = run.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                            return null;
                        }
                    }
                }
            }

            try
            {
                await run.ConfigureAwait(false);
                return null;
            }
            catch (Exception e)
            {
                return e;
            }
        }

        // The close reason of a handler session and its switchboard_tcp_handler_sessions_total outcome. A close the proxy
        // asked for wins; then the end of a relay the handler ran; then the handler's exception: a failed dial keeps the
        // dial's reason, a reset of the client or an origin stream is ClientRst or OriginRst, anything else HandlerError.
        private static TcpCloseReasonEnum ClassifyHandlerEnd(TcpProxyConnection connection, Exception? failure, out string outcome)
        {
            TcpCloseReasonEnum? requested = connection.CloseRequestedReason;
            if (requested.HasValue)
            {
                outcome = TcpTelemetry.HandlerOutcome.Stopped;
                return requested.Value;
            }

            if (failure == null)
            {
                TcpCloseReasonEnum ended = connection.ObservedReason ?? TcpCloseReasonEnum.HandlerClosed;
                outcome = ended == TcpCloseReasonEnum.ClientRst || ended == TcpCloseReasonEnum.OriginRst
                    ? TcpTelemetry.HandlerOutcome.Reset
                    : TcpTelemetry.HandlerOutcome.Closed;
                return ended;
            }

            TcpOriginDialException? dial = Find<TcpOriginDialException>(failure);
            if (dial != null)
            {
                outcome = TcpTelemetry.HandlerOutcome.NoOrigin;
                return dial.Reason;
            }

            if (Contains(failure, connection.LastClientStreamError))
            {
                outcome = TcpTelemetry.HandlerOutcome.Reset;
                return TcpCloseReasonEnum.ClientRst;
            }

            if (Contains(failure, connection.LastOriginStreamError))
            {
                outcome = TcpTelemetry.HandlerOutcome.Reset;
                return TcpCloseReasonEnum.OriginRst;
            }

            outcome = TcpTelemetry.HandlerOutcome.Error;
            return TcpCloseReasonEnum.HandlerError;
        }

        private static T? Find<T>(Exception? e) where T : Exception
        {
            for (int depth = 0; e != null && depth < 8; depth++)
            {
                if (e is T match) return match;
                if (e is AggregateException aggregate && aggregate.InnerExceptions.Count == 1) e = aggregate.InnerExceptions[0];
                else e = e.InnerException;
            }
            return null;
        }

        private static bool Contains(Exception? e, Exception? target)
        {
            if (target == null) return false;
            for (int depth = 0; e != null && depth < 8; depth++)
            {
                if (ReferenceEquals(e, target)) return true;
                if (e is AggregateException aggregate && aggregate.InnerExceptions.Count == 1) e = aggregate.InnerExceptions[0];
                else e = e.InnerException;
            }
            return false;
        }

        private async Task DisposeHandlerAsync(ITcpSessionHandler handler, TcpProxyConnection connection, string key)
        {
            try
            {
                if (handler is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                else if (handler is IDisposable disposable) disposable.Dispose();
            }
            catch (Exception e)
            {
                _Logging?.Debug(_Header + "connection " + connection.ConnectionGUID + ": disposing TCP session handler '" + key + "' failed (" + e.GetType().FullName + ")");
            }
        }

        // TcpSessionContext.DialOriginAsync: the relay's origin choice, failover, passive ejection, connection caps, and
        // PROXY v2 header, for one more origin connection of a handler session. The context runs one dial at a time (the
        // connection's dial bookkeeping is shared); the socket comes from the dial attempt itself.
        internal async Task<TcpOriginConnection> DialForHandlerAsync(TcpSessionContext context, CancellationToken token)
        {
            TcpProxyConnection connection = context.Connection;
            TcpEndpoint endpoint = context.Endpoint;
            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(connection.Token, token))
            {
                linked.Token.ThrowIfCancellationRequested();
                connection.DialFailure = null;
                TcpDialAttempt? dialed = await ConnectAsync(connection, endpoint, context.LiveEndpoint, linked.Token).ConfigureAwait(false);
                OriginServer? origin = dialed?.Origin;
                if (dialed == null || origin == null)
                {
                    linked.Token.ThrowIfCancellationRequested();
                    TcpCloseReasonEnum reason = connection.DialFailure ?? TcpCloseReasonEnum.NoHealthyOrigin;
                    string label = TcpCloseReasons.LabelOf(reason);
                    if (!connection.OriginConnectedUtc.HasValue)
                    {
                        TcpTelemetry.RecordConnectDuration(connection.ListenerId, endpoint.Identifier, connection.LastTriedOrigin,
                            connection.ElapsedMs(Stopwatch.GetTimestamp()) / 1000.0, label);
                    }
                    _Logging?.Warn(_Header + "connection " + connection.ConnectionGUID + " to endpoint " + endpoint.Identifier + ": TCP session handler dial failed ("
                        + label + "): no origin available or reachable");
                    throw new TcpOriginDialException(reason, "No origin of TCP endpoint '" + endpoint.Identifier + "' could be connected (" + label + ").");
                }

                Socket socket = dialed.Socket!;
                try
                {
                    await SendProxyHeaderAsync(connection, endpoint, origin, socket, linked.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is SocketException || e is ObjectDisposedException || e is OperationCanceledException)
                {
                    TcpProxyConnection.CloseSocket(socket, true);
                    origin.TcpConnectionClosed();
                    linked.Token.ThrowIfCancellationRequested();
                    throw new TcpOriginDialException(TcpCloseReasonEnum.OriginRst, "Origin '" + origin.Identifier + "' failed while the PROXY protocol header was sent.", e);
                }

                if (!connection.OriginConnectedUtc.HasValue) MarkOriginConnected(connection, endpoint, origin);
                TcpSocketStream stream = new TcpSocketStream(socket, connection, false, false, false, default, default, null);
                TcpOriginConnection result = new TcpOriginConnection(stream, origin, dialed.RemoteEndPoint, context);
                if (!context.Opened(result))
                {
                    result.Close(true);
                    throw new OperationCanceledException("The TCP session ended while an origin was dialed.");
                }
                return result;
            }
        }

        // One analytics record per connection, written when it closes. The origin counts only once it was connected.
        private void RecordClosed(TcpProxyConnection connection, TcpEndpoint? endpoint, TcpCloseReasonEnum closeReason)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder? recorder = Analytics;
            if (recorder == null || !recorder.Enabled) return;
            OriginServer? origin = connection.OriginConnectedUtc.HasValue ? connection.Origin : null;
            RecordAnalytics(
                recorder,
                connection.ListenerId,
                endpoint,
                origin,
                closeReason,
                connection.AcceptedTimestamp,
                origin != null ? connection.OriginConnectStartTimestamp : 0,
                origin != null ? connection.OriginConnectedTimestamp : 0,
                connection.BytesClientToOrigin,
                connection.BytesOriginToClient,
                connection.Concurrent);

            // A slow TCP connection is judged by its time to origin connected; its duration is not latency.
            if (origin == null || connection.OriginConnectedTimestamp == 0) return;
            double ttfbMs = Stopwatch.GetElapsedTime(connection.AcceptedTimestamp, connection.OriginConnectedTimestamp).TotalMilliseconds;
            if (!recorder.IsSlow(ttfbMs)) return;
            double totalMs = Stopwatch.GetElapsedTime(connection.AcceptedTimestamp).TotalMilliseconds;
            SlowRequest slow = new SlowRequest
            {
                InstanceId = InstanceId,
                CreatedUtc = connection.AcceptedUtc,
                ListenerId = connection.ListenerId,
                Protocol = endpoint != null && endpoint.ProxyProtocol == TcpProxyProtocolEnum.V2 ? AnalyticsProtocolEnum.TcpProxyV2 : AnalyticsProtocolEnum.Tcp,
                TcpEndpointIdentifier = endpoint?.Identifier,
                OriginIdentifier = origin.Parent?.Identifier ?? origin.Identifier,
                StatusClass = TcpCloseReasons.ToStatusClass(closeReason),
                CloseReason = closeReason,
                Outcome = TcpCloseReasons.ToOutcome(closeReason),
                TtfbMs = ttfbMs,
                OriginMs = connection.OriginConnectStartTimestamp != 0
                    ? Stopwatch.GetElapsedTime(connection.OriginConnectStartTimestamp, connection.OriginConnectedTimestamp).TotalMilliseconds
                    : null,
                TotalMs = totalMs,
                BytesIn = connection.BytesClientToOrigin,
                BytesOut = connection.BytesOriginToClient,
                ClientIp = connection.ClientEndPoint?.Address.ToString(),
                ConnectionGUID = connection.ConnectionGUID
            };
            recorder.AddSlowRequest(slow, DateTime.UtcNow);
        }

        private static void RecordAnalytics(
            Switchboard.Core.Analytics.AnalyticsRecorder recorder,
            string listenerId,
            TcpEndpoint? endpoint,
            OriginServer? origin,
            TcpCloseReasonEnum closeReason,
            long acceptedTicks,
            long connectStartTicks,
            long connectedTicks,
            long bytesIn,
            long bytesOut,
            long concurrent)
        {
            long end = Stopwatch.GetTimestamp();
            long totalUs = Switchboard.Core.Analytics.AnalyticsRecorder.TicksToMicroseconds(end - acceptedTicks);
            long ttfbUs = Switchboard.Core.Analytics.AnalyticsRecorder.TicksToMicroseconds((connectedTicks != 0 ? connectedTicks : end) - acceptedTicks);
            long originUs = connectStartTicks != 0 && connectedTicks >= connectStartTicks
                ? Switchboard.Core.Analytics.AnalyticsRecorder.TicksToMicroseconds(connectedTicks - connectStartTicks)
                : -1;
            Switchboard.Core.Analytics.AnalyticsSeriesKey key = new Switchboard.Core.Analytics.AnalyticsSeriesKey(
                listenerId,
                endpoint != null && endpoint.ProxyProtocol == TcpProxyProtocolEnum.V2
                    ? AnalyticsProtocolEnum.TcpProxyV2
                    : AnalyticsProtocolEnum.Tcp,
                null,
                null,
                endpoint?.Identifier ?? Switchboard.Core.Analytics.AnalyticsSeriesKey.None,
                origin != null ? (origin.Parent?.Identifier ?? origin.Identifier) : Switchboard.Core.Analytics.AnalyticsSeriesKey.None,
                null,
                TcpCloseReasons.ToStatusClass(closeReason),
                0,
                null,
                closeReason);
            recorder.Record(key, totalUs, ttfbUs, originUs, -1, bytesIn, bytesOut, concurrent);
        }

        // The TCP origin connect setup: accept to origin connected with the PROXY v2 header sent.
        private void RecordOriginConnectSetup(TcpProxyConnection connection, TcpEndpoint endpoint, OriginServer origin)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder? recorder = Analytics;
            if (recorder == null || !recorder.Enabled) return;
            string protocol = endpoint.ProxyProtocol == TcpProxyProtocolEnum.V2
                ? nameof(AnalyticsProtocolEnum.TcpProxyV2)
                : nameof(AnalyticsProtocolEnum.Tcp);
            recorder.RecordSetup(
                new Switchboard.Core.Analytics.AnalyticsSetupKey(
                    LatencyKindEnum.TcpOriginConnect,
                    connection.ListenerId,
                    endpoint.Identifier,
                    origin.Parent?.Identifier ?? origin.Identifier,
                    protocol,
                    null,
                    null),
                Switchboard.Core.Analytics.AnalyticsRecorder.TicksToMicroseconds(connection.OriginConnectedTimestamp - connection.AcceptedTimestamp));
        }

        private static async Task SendAllAsync(Socket socket, byte[] buffer, int count, CancellationToken token)
        {
            int sent = 0;
            while (sent < count)
            {
                sent += await socket.SendAsync(new ReadOnlyMemory<byte>(buffer, sent, count - sent), SocketFlags.None, token).ConfigureAwait(false);
            }
        }

        private async Task SweepLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(SweepIntervalMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                try
                {
                    Sweep();
                }
                catch (Exception e)
                {
                    _Logging?.Warn(_Header + "sweep failed: " + e.Message);
                }
            }
        }

        private void Sweep()
        {
            if (_Connections.IsEmpty) return;
            DateTime now = DateTime.UtcNow;
            List<TcpEndpoint> endpoints = _Settings.TcpEndpoints ?? new List<TcpEndpoint>();

            foreach (TcpProxyConnection c in _Connections.Values)
            {
                TcpEndpoint? snapshot = c.Endpoint;
                if (snapshot == null || (c.Origin == null && !c.IsHandlerSession)) continue;

                if (snapshot.MaxConnectionLifetimeMs > 0 && (now - c.AcceptedUtc).TotalMilliseconds >= snapshot.MaxConnectionLifetimeMs)
                {
                    c.RequestClose(TcpCloseReasonEnum.LifetimeExceeded);
                    continue;
                }

                if (snapshot.IdleTimeoutMs > 0 && (now - c.LastActivityUtc).TotalMilliseconds >= snapshot.IdleTimeoutMs)
                {
                    c.RequestClose(TcpCloseReasonEnum.IdleTimeout);
                    continue;
                }

                // 7.2.0: an origin drain started with options is cancelled by an undrain before its deadline.
                if (c.DrainDeadlineUtc.HasValue && c.UndrainCancelsDrain && now < c.DrainDeadlineUtc.Value)
                {
                    OriginServer? drained = c.IsHandlerSession ? c.HandlerOrigin : c.Origin;
                    if (drained != null && drained.DrainSource == null && c.CancelDrain())
                        _Logging?.Debug(_Header + "connection " + c.ConnectionGUID + " no longer draining: origin " + drained.Identifier + " was undrained");
                }

                if (!c.DrainDeadlineUtc.HasValue)
                {
                    TcpEndpoint? current = endpoints.FirstOrDefault(e => e != null && String.Equals(e.Identifier, snapshot.Identifier, StringComparison.Ordinal));
                    // A session handler's connection follows the origin it has open now, if any (E8).
                    OriginServer? serving = c.IsHandlerSession ? c.HandlerOrigin : c.Origin;
                    if (current == null)
                    {
                        StartDrain(c, now.AddMilliseconds(snapshot.DrainTimeoutMs), TcpCloseReasonEnum.Drained, "its endpoint was deleted");
                    }
                    else if (!_ListenerAliases.Answers(c.ListenerId, current.Listener))
                    {
                        StartDrain(c, now.AddMilliseconds(current.DrainTimeoutMs), TcpCloseReasonEnum.Drained, "its endpoint moved to another listener");
                    }
                    else if (serving != null && !current.OriginServers.Contains(serving.Parent?.Identifier ?? serving.Identifier, StringComparer.Ordinal))
                    {
                        StartDrain(c, now.AddMilliseconds(current.DrainTimeoutMs), TcpCloseReasonEnum.Drained, "its origin left the endpoint");
                    }
                    else if (serving != null)
                    {
                        OriginServer? source = serving.DrainSource;
                        if (source != null)
                        {
                            // A drain with a deadline (7.2.0, OriginDrainOptions.DeadlineMs) overrides the endpoint's DrainTimeoutMs.
                            DateTime startedUtc = source.DrainStartedUtc ?? now;
                            OriginDrainOptions? options = source.DrainOptions;
                            int drainMs = options?.DeadlineMs ?? current.DrainTimeoutMs;
                            StartDrain(c, startedUtc.AddMilliseconds(drainMs), TcpCloseReasonEnum.Drained, "origin " + source.Identifier + " is draining");
                            if (options != null) c.UndrainCancelsDrain = true;
                        }
                    }
                }

                if (c.DrainDeadlineUtc.HasValue && now >= c.DrainDeadlineUtc.Value)
                    c.RequestClose(c.DrainReason);
            }
        }

        private void StartDrain(TcpProxyConnection connection, DateTime deadlineUtc, TcpCloseReasonEnum reason, string cause)
        {
            if (connection.DrainDeadlineUtc.HasValue) return;
            connection.BeginDrain(deadlineUtc, reason);
            _Logging?.Debug(_Header + "connection " + connection.ConnectionGUID + " draining because " + cause + "; closes by " + deadlineUtc.ToString("o"));
        }

        #endregion
    }
}
