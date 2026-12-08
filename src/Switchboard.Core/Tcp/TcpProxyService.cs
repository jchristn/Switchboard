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
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The TCP proxy (v7). For each connection a <see cref="TcpListenerHost"/> accepts, it:
    /// <list type="number">
    /// <item>finds the TCP endpoint that serves the listener (<see cref="SwitchboardSettings.TcpEndpoints"/>, read
    /// per connection, so a configuration reload applies to the next connection);</item>
    /// <item>checks the endpoint's IP filter against the client address;</item>
    /// <item>chooses origins once (<see cref="TcpOriginSelector"/>) and connects to them in order within
    /// <c>ConnectTimeoutMs</c> each, so a refused or silent origin fails over to the next one;</item>
    /// <item>writes the PROXY protocol v2 header when the endpoint asks for it;</item>
    /// <item>relays bytes both ways with pooled buffers until both sides finish, either side resets, or a limit
    /// closes the connection.</item>
    /// </list>
    /// Half-close: when one side ends its stream (sends FIN), the proxy ends the stream to the other side and keeps
    /// relaying the opposite direction until it ends too. A reset or error on either side resets both.
    /// A background sweep (every 200 ms) applies <c>IdleTimeoutMs</c> (no byte in either direction),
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
        /// Connections currently open (from accept to close), across every listener. Thread-safe.
        /// </summary>
        public int OpenConnections => _Connections.Count;

        /// <summary>
        /// Relayed connections whose close log line was written (and whose open line was too, unless only the close
        /// line was kept because the connection ended with a reset), since startup. Thread-safe.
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

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start the sweep.
        /// </summary>
        /// <param name="settings">Settings; <see cref="SwitchboardSettings.TcpEndpoints"/> and
        /// <see cref="SwitchboardSettings.Origins"/> are read live. Cannot be null.</param>
        /// <param name="logging">Logging; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> is null.</exception>
        public TcpProxyService(SwitchboardSettings settings, LoggingModule? logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            _SweepTask = Task.Run(() => SweepLoopAsync(_Cts.Token));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The TCP endpoint that serves a listener now, or null. Thread-safe.
        /// </summary>
        /// <param name="listenerId">Listener identifier; null returns null.</param>
        /// <returns>The endpoint, or null.</returns>
        public TcpEndpoint? FindEndpoint(string? listenerId)
        {
            if (String.IsNullOrEmpty(listenerId)) return null;
            List<TcpEndpoint>? endpoints = _Settings.TcpEndpoints;
            if (endpoints == null) return null;
            return endpoints.FirstOrDefault(e => e != null && String.Equals(e.Listener, listenerId, StringComparison.OrdinalIgnoreCase));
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
        /// A snapshot of the open connections. Thread-safe.
        /// </summary>
        /// <returns>Connections. Never null.</returns>
        public List<TcpProxyConnection> Snapshot()
        {
            return _Connections.Values.ToList();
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
        /// After <see cref="Dispose"/> the connection is closed. Thread-safe.
        /// </summary>
        /// <param name="listenerId">Listener identifier. Cannot be null.</param>
        /// <param name="client">Accepted socket; owned by the service from here on. Cannot be null.</param>
        /// <param name="release">Called once when the connection closes (the listener's open count); may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="listenerId"/> or <paramref name="client"/> is null.</exception>
        public void Accept(string listenerId, Socket client, Action? release)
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
            _Connections[connection.Id] = connection;
            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleAsync(connection).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // Nothing escapes the background task; an unexpected failure closes the connection.
                    _Logging?.Warn(_Header + "connection " + connection.Id + " failed: " + e.GetType().Name + ": " + e.Message);
                }
                finally
                {
                    _Connections.TryRemove(connection.Id, out _);
                    connection.Dispose();
                    release?.Invoke();
                }
            });
        }

        /// <summary>
        /// Write the analytics record of a connection closed at accept, before it reached the service (the listener's
        /// <c>MaxConnections</c>). Thread-safe.
        /// </summary>
        /// <param name="listenerId">Listener identifier.</param>
        /// <param name="closeReason">Close reason (<see cref="Switchboard.Core.Analytics.AnalyticsTcpCloseReasons"/>).</param>
        public void RecordRejectedAtAccept(string listenerId, string closeReason)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder? recorder = Analytics;
            if (recorder == null || !recorder.Enabled) return;
            TcpEndpoint? endpoint = FindEndpoint(listenerId);
            RecordAnalytics(recorder, listenerId, endpoint, null, closeReason, Stopwatch.GetTimestamp(), 0, 0, 0, 0);
        }

        /// <summary>
        /// Start draining the open connections of one listener (its host stopped accepting): each closes when it ends by
        /// itself, or at its endpoint's <c>DrainTimeoutMs</c> capped at <c>Shutdown.DrainTimeoutMs</c>. Thread-safe.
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
                StartDrain(c, now + (drain < cap ? drain : cap), "listener " + listenerId + " stopped accepting");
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
        /// Close every connection at once and stop the sweep. Thread-safe and idempotent.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;
            foreach (TcpProxyConnection c in _Connections.Values) c.RequestClose(TcpTelemetry.CloseReason.Drained);
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _SweepTask.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            WaitForIdleAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task HandleAsync(TcpProxyConnection connection)
        {
            string listenerId = connection.ListenerId;
            Activity? acceptSpan = TcpTelemetry.StartSpan("accept", ActivityKind.Server);
            try
            {
                acceptSpan?.SetTag("switchboard.listener", listenerId);
                if (IncludeClientAddress && connection.ClientEndPoint != null)
                    acceptSpan?.SetTag("client.address", connection.ClientEndPoint.Address.ToString());

                TcpEndpoint? live = FindEndpoint(listenerId);
                if (live == null)
                {
                    TcpTelemetry.RecordConnection(listenerId, null, null, TcpTelemetry.Outcome.NoEndpoint);
                    RecordClosed(connection, null, null, Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.NoEndpoint);
                    acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.NoEndpoint);
                    _Logging?.Debug(_Header + "connection " + connection.Id + " on listener " + listenerId + " closed: no TCP endpoint serves the listener");
                    return;
                }

                // A snapshot: the connection keeps the settings it opened with.
                TcpEndpoint endpoint = live.Clone();
                connection.Endpoint = endpoint;
                acceptSpan?.SetTag("switchboard.endpoint", endpoint.Identifier);

                // The IP filter runs before origin choice.
                if (!IsClientAllowed(endpoint, connection.ClientEndPoint))
                {
                    TcpTelemetry.RecordConnection(listenerId, endpoint.Identifier, null, TcpTelemetry.Outcome.RejectedFilter);
                    RecordClosed(connection, endpoint, null, Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.RejectedFilter);
                    acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.RejectedFilter);
                    _Logging?.Debug(_Header + "connection " + connection.Id + " to endpoint " + endpoint.Identifier + " rejected by the IP filter");
                    TcpProxyConnection.CloseSocket(connection.Client, true);
                    return;
                }

                OriginServer? origin = await ConnectAsync(connection, endpoint, live).ConfigureAwait(false);
                if (origin == null)
                {
                    TcpTelemetry.RecordConnection(listenerId, endpoint.Identifier, null, TcpTelemetry.Outcome.NoOrigin);
                    RecordClosed(connection, endpoint, null, connection.LastDialFailure ?? Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.NoHealthyOrigin);
                    acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.NoOrigin);
                    _Logging?.Warn(_Header + "connection " + connection.Id + " to endpoint " + endpoint.Identifier + " closed: no origin available or reachable");
                    TcpProxyConnection.CloseSocket(connection.Client, true);
                    return;
                }

                acceptSpan?.SetTag("switchboard.origin", origin.Identifier);
                acceptSpan?.SetTag("switchboard.tcp.outcome", TcpTelemetry.Outcome.Relayed);
                acceptSpan?.Dispose();
                acceptSpan = null;

                try
                {
                    await RelayAsync(connection, endpoint, origin).ConfigureAwait(false);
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

        // Client addresses go to logs and spans only where request history would record them.
        private bool IncludeClientAddress => _Settings.RequestHistory != null && _Settings.RequestHistory.Enable;

        // The connection log policy: the endpoint's History, then the listener's, then the default (log everything).
        private HistoryPolicy ResolveLogPolicy(TcpEndpoint endpoint, string listenerId)
        {
            HistoryPolicy? listenerDefault = null;
            List<TcpListenerSettings>? listeners = _Settings.Listeners?.Tcp;
            if (listeners != null)
            {
                foreach (TcpListenerSettings l in listeners)
                {
                    if (l != null && String.Equals(l.Id, listenerId, StringComparison.OrdinalIgnoreCase))
                    {
                        listenerDefault = l.History;
                        break;
                    }
                }
            }
            return HistoryPolicyResolver.Resolve(endpoint.History, listenerDefault);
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
        // on every clone, which sent every new connection to the first origin.
        private async Task<OriginServer?> ConnectAsync(TcpProxyConnection connection, TcpEndpoint endpoint, TcpEndpoint live)
        {
            List<OriginServer> candidates = TcpOriginSelector.Candidates(live, _Settings.Origins, DateTime.UtcNow);
            OriginServer? failed = null;
            foreach (OriginServer origin in candidates)
            {
                if (connection.Token.IsCancellationRequested) return null;
                if (failed != null)
                {
                    // Moving on after a dial failure; the counter names the origin that failed.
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
                if (origin.TcpConnections > origin.MaxParallelRequests)
                {
                    origin.TcpConnectionClosed();
                    continue;
                }

                Socket? socket = await TryConnectAsync(connection, endpoint, origin).ConfigureAwait(false);
                if (socket == null)
                {
                    origin.TcpConnectionClosed();
                    if (connection.LastDialFailure != null) failed = origin;
                    continue;
                }

                connection.OriginSocket = socket;
                connection.Origin = origin;
                return origin;
            }
            return null;
        }

        private async Task<Socket?> TryConnectAsync(TcpProxyConnection connection, TcpEndpoint endpoint, OriginServer origin)
        {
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
                EndPoint target;
                if (origin.Address != null) target = new IPEndPoint(origin.Address, origin.Port);
                else if (IPAddress.TryParse(IpAddressMatcher.StripZoneAndBrackets(origin.Hostname), out IPAddress? literal)) target = new IPEndPoint(literal, origin.Port);
                else target = new DnsEndPoint(origin.Hostname, origin.Port);

                connection.OriginConnectStartTimestamp = Stopwatch.GetTimestamp();
                using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(connection.Token))
                {
                    timeout.CancelAfter(endpoint.ConnectTimeoutMs);
                    try
                    {
                        await socket.ConnectAsync(target, timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!connection.Token.IsCancellationRequested)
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
                return null;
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
                connection.LastDialFailure = failure == TcpTelemetry.ConnectFailure.Timeout
                    ? Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.ConnectTimeout
                    : failure == TcpTelemetry.ConnectFailure.DnsError
                        ? Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.DnsError
                        : Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.ConnectRefused;
                socket.Dispose();
                TcpTelemetry.RecordConnectFailure(connection.ListenerId, endpoint.Identifier, origin.Identifier, failure);
                TcpOriginSelector.RecordConnectResult(origin, false, _Logging);
                span?.SetStatus(ActivityStatusCode.Error, failure);
                span?.SetTag("error.type", failure);
                span?.Dispose();
                _Logging?.Debug(_Header + "connection " + connection.Id + ": connect to origin " + origin.Identifier + " failed (" + failure + ")");
                return null;
            }

            TcpOriginSelector.RecordConnectResult(origin, true, _Logging);
            span?.Dispose();
            return socket;
        }

        private async Task RelayAsync(TcpProxyConnection connection, TcpEndpoint endpoint, OriginServer origin)
        {
            Socket client = connection.Client;
            Socket server = connection.OriginSocket!;
            string listenerId = connection.ListenerId;
            DateTime started = DateTime.UtcNow;

            TcpTelemetry.RecordConnection(listenerId, endpoint.Identifier, origin.Identifier, TcpTelemetry.Outcome.Relayed);
            TcpTelemetry.RecordActive(listenerId, endpoint.Identifier, origin.Identifier, 1);

            // One roll per connection, so a sampled connection logs both lines; a reset can still keep the close line.
            HistoryPolicy logPolicy = ResolveLogPolicy(endpoint, listenerId);
            double logRoll = Random.Shared.NextDouble();
            HistoryDecisionEnum openDecision = HistoryPolicyResolver.Decide(logPolicy, false, logRoll);
            if (openDecision == HistoryDecisionEnum.Record)
            {
                _Logging?.Info(_Header + "connection " + connection.Id + " opened: listener " + listenerId + ", endpoint " + endpoint.Identifier
                    + ", origin " + origin.Identifier
                    + (IncludeClientAddress && connection.ClientEndPoint != null ? ", client " + connection.ClientEndPoint : ""));
            }

            bool clientEnded = false;
            bool originEnded = false;
            bool clientFirst = false;
            try
            {
                if (endpoint.ProxyProtocol == TcpProxyProtocolEnum.V2 && connection.ClientEndPoint != null && connection.LocalEndPoint != null)
                {
                    byte[] header = ProxyProtocolV2.Build(connection.ClientEndPoint, connection.LocalEndPoint, listenerId);
                    await SendAllAsync(server, header, header.Length, connection.Token).ConfigureAwait(false);
                }

                connection.OriginConnectedTimestamp = Stopwatch.GetTimestamp();
                RecordOriginConnectSetup(connection, endpoint, origin);

                TagList upTags = TcpTelemetry.BytesTags(listenerId, endpoint.Identifier, origin.Identifier, TcpTelemetry.Direction.ClientToOrigin);
                TagList downTags = TcpTelemetry.BytesTags(listenerId, endpoint.Identifier, origin.Identifier, TcpTelemetry.Direction.OriginToClient);
                Task<bool> up = PumpAsync(client, server, connection, true, upTags);
                Task<bool> down = PumpAsync(server, client, connection, false, downTags);

                // When one direction fails, the other is stopped at once (a reset closes the whole connection).
                Task<bool> first = await Task.WhenAny(up, down).ConfigureAwait(false);
                clientFirst = first == up;
                if (!first.Result) connection.RequestClose(TcpTelemetry.CloseReason.Reset);
                bool[] results = await Task.WhenAll(up, down).ConfigureAwait(false);
                clientEnded = results[0];
                originEnded = results[1];
            }
            catch (SocketException)
            {
                connection.RequestClose(TcpTelemetry.CloseReason.Reset);
            }
            catch (ObjectDisposedException)
            {
                connection.RequestClose(TcpTelemetry.CloseReason.Reset);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                string reason = connection.CloseRequestedReason
                    ?? (clientEnded && originEnded ? TcpTelemetry.CloseReason.Completed : TcpTelemetry.CloseReason.Reset);
                bool reset = reason != TcpTelemetry.CloseReason.Completed;
                TcpProxyConnection.CloseSocket(client, reset);
                TcpProxyConnection.CloseSocket(server, reset);

                double seconds = (DateTime.UtcNow - started).TotalSeconds;
                TcpTelemetry.RecordActive(listenerId, endpoint.Identifier, origin.Identifier, -1);
                TcpTelemetry.RecordDuration(listenerId, endpoint.Identifier, origin.Identifier, seconds, reason);
                if (reason == TcpTelemetry.CloseReason.Drained)
                    TcpTelemetry.RecordConnection(listenerId, endpoint.Identifier, origin.Identifier, TcpTelemetry.Outcome.Drained);
                RecordClosed(connection, endpoint, origin, AnalyticsCloseReason(reason, clientFirst));

                HistoryDecisionEnum closeDecision = openDecision == HistoryDecisionEnum.SampledOut
                    ? HistoryPolicyResolver.Decide(logPolicy, reason == TcpTelemetry.CloseReason.Reset, logRoll)
                    : openDecision;
                if (closeDecision == HistoryDecisionEnum.Record)
                {
                    Interlocked.Increment(ref _LogsWritten);
                    _Logging?.Info(_Header + "connection " + connection.Id + " closed (" + reason + "): endpoint " + endpoint.Identifier
                        + ", origin " + origin.Identifier + ", duration " + seconds.ToString("0.###") + "s, bytes client to origin "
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
        }

        // The analytics close reason of a relayed connection, from the telemetry close reason and which side ended first.
        private string AnalyticsCloseReason(string reason, bool clientFirst)
        {
            switch (reason)
            {
                case TcpTelemetry.CloseReason.Completed:
                    return clientFirst ? Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.ClientFin : Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.OriginFin;
                case TcpTelemetry.CloseReason.IdleTimeout:
                    return Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.IdleTimeout;
                case TcpTelemetry.CloseReason.Lifetime:
                    return Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.LifetimeExceeded;
                case TcpTelemetry.CloseReason.Drained:
                    return Volatile.Read(ref _Disposed) == 1 ? Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.ShutDown : Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.Drained;
                default:
                    return clientFirst ? Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.ClientRst : Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.OriginRst;
            }
        }

        // One analytics record per connection, written when it closes.
        private void RecordClosed(TcpProxyConnection connection, TcpEndpoint? endpoint, OriginServer? origin, string closeReason)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder? recorder = Analytics;
            if (recorder == null || !recorder.Enabled) return;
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
                connection.BytesOriginToClient);
        }

        private static void RecordAnalytics(
            Switchboard.Core.Analytics.AnalyticsRecorder recorder,
            string listenerId,
            TcpEndpoint? endpoint,
            OriginServer? origin,
            string closeReason,
            long acceptedTicks,
            long connectStartTicks,
            long connectedTicks,
            long bytesIn,
            long bytesOut)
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
                    ? Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.TcpProxyV2
                    : Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.Tcp,
                null,
                null,
                endpoint?.Identifier ?? Switchboard.Core.Analytics.AnalyticsSeriesKey.None,
                origin != null ? (origin.Parent?.Identifier ?? origin.Identifier) : Switchboard.Core.Analytics.AnalyticsSeriesKey.None,
                null,
                Switchboard.Core.Analytics.AnalyticsTcpCloseReasons.ToStatusClass(closeReason),
                0,
                null,
                closeReason);
            recorder.Record(key, totalUs, ttfbUs, originUs, -1, bytesIn, bytesOut);
        }

        // The TCP origin connect setup: accept to origin connected with the PROXY v2 header sent.
        private void RecordOriginConnectSetup(TcpProxyConnection connection, TcpEndpoint endpoint, OriginServer origin)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder? recorder = Analytics;
            if (recorder == null || !recorder.Enabled) return;
            string protocol = endpoint.ProxyProtocol == TcpProxyProtocolEnum.V2
                ? nameof(Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.TcpProxyV2)
                : nameof(Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.Tcp);
            recorder.RecordSetup(
                new Switchboard.Core.Analytics.AnalyticsSetupKey(
                    Switchboard.Core.Models.Analytics.LatencyKindEnum.TcpOriginConnect,
                    connection.ListenerId,
                    endpoint.Identifier,
                    origin.Parent?.Identifier ?? origin.Identifier,
                    protocol,
                    null,
                    null),
                Switchboard.Core.Analytics.AnalyticsRecorder.TicksToMicroseconds(connection.OriginConnectedTimestamp - connection.AcceptedTimestamp));
        }

        // Relay one direction. Returns true when the source ended its stream normally (the end is passed on with a
        // send shutdown), false on a reset, an error, or a close request.
        private static async Task<bool> PumpAsync(Socket source, Socket destination, TcpProxyConnection connection, bool clientToOrigin, TagList tags)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                CancellationToken token = connection.Token;
                while (true)
                {
                    int read = await source.ReceiveAsync(new Memory<byte>(buffer, 0, BufferSize), SocketFlags.None, token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        try { destination.Shutdown(SocketShutdown.Send); } catch (SocketException) { }
                        return true;
                    }

                    await SendAllAsync(destination, buffer, read, token).ConfigureAwait(false);
                    if (clientToOrigin) connection.AddClientToOrigin(read);
                    else connection.AddOriginToClient(read);
                    TcpTelemetry.RecordBytes(read, in tags);
                }
            }
            catch (SocketException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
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
                if (snapshot == null || c.Origin == null) continue;

                if (snapshot.MaxConnectionLifetimeMs > 0 && (now - c.AcceptedUtc).TotalMilliseconds >= snapshot.MaxConnectionLifetimeMs)
                {
                    c.RequestClose(TcpTelemetry.CloseReason.Lifetime);
                    continue;
                }

                if (snapshot.IdleTimeoutMs > 0 && (now - c.LastActivityUtc).TotalMilliseconds >= snapshot.IdleTimeoutMs)
                {
                    c.RequestClose(TcpTelemetry.CloseReason.IdleTimeout);
                    continue;
                }

                if (!c.DrainDeadlineUtc.HasValue)
                {
                    TcpEndpoint? current = endpoints.FirstOrDefault(e => e != null && String.Equals(e.Identifier, snapshot.Identifier, StringComparison.Ordinal));
                    string originId = c.Origin.Parent?.Identifier ?? c.Origin.Identifier;
                    if (current == null)
                    {
                        StartDrain(c, now.AddMilliseconds(snapshot.DrainTimeoutMs), "its endpoint was deleted");
                    }
                    else if (!String.Equals(current.Listener, c.ListenerId, StringComparison.OrdinalIgnoreCase))
                    {
                        StartDrain(c, now.AddMilliseconds(current.DrainTimeoutMs), "its endpoint moved to another listener");
                    }
                    else if (!current.OriginServers.Contains(originId, StringComparer.Ordinal))
                    {
                        StartDrain(c, now.AddMilliseconds(current.DrainTimeoutMs), "its origin left the endpoint");
                    }
                    else
                    {
                        OriginServer? source = c.Origin.DrainSource;
                        if (source != null)
                        {
                            DateTime startedUtc = source.DrainStartedUtc ?? now;
                            StartDrain(c, startedUtc.AddMilliseconds(current.DrainTimeoutMs), "origin " + source.Identifier + " is draining");
                        }
                    }
                }

                if (c.DrainDeadlineUtc.HasValue && now >= c.DrainDeadlineUtc.Value)
                    c.RequestClose(TcpTelemetry.CloseReason.Drained);
            }
        }

        private void StartDrain(TcpProxyConnection connection, DateTime deadlineUtc, string cause)
        {
            if (connection.DrainDeadlineUtc.HasValue) return;
            connection.BeginDrain(deadlineUtc);
            _Logging?.Debug(_Header + "connection " + connection.Id + " draining because " + cause + "; closes by " + deadlineUtc.ToString("o"));
        }

        #endregion
    }
}
