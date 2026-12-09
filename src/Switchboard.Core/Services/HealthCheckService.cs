namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Reflection;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RestWrapper;
    using SerializationHelper;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Timestamps;
    using UrlMatcher;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Health check service.
    /// </summary>
    public class HealthCheckService : IDisposable
    {
#pragma warning disable CS1998 // Async method lacks 'await' operators and will run synchronously

        #region Public-Members

        /// <summary>
        /// Logging module.
        /// </summary>
        public LoggingModule Logging
        {
            get => _Logging;
            set => _Logging = value ?? throw new ArgumentNullException(nameof(Logging));
        }

        /// <summary>
        /// Analytics recorder for the named counters this service counts (ANALYTICS.md, Counters); null counts nothing.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder Analytics { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly string _Header = "[HealthCheckService] ";
        private static readonly TimeSpan _HistoryRetention = TimeSpan.FromHours(24);
        internal const int MaxHistorySamples = 200;
        private SwitchboardSettings _Settings = null;
        private LoggingModule _Logging = null;
        private Serializer _Serializer = null;
        private Random _Random = new Random(Guid.NewGuid().GetHashCode());
        private bool _IsDisposed = false;

        private CancellationTokenSource _TokenSource = new CancellationTokenSource();
        private readonly object _MonitorsLock = new object();
        // One monitor per unique health-check target (method + scheme + host + port + URL). Every origin
        // that resolves to the same target subscribes to that single monitor, so the target is probed
        // once and the result is applied to all subscribing origins. Keyed by the target signature.
        private readonly Dictionary<string, OriginMonitor> _Monitors = new Dictionary<string, OriginMonitor>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Health check service.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="logging">Logging.</param>
        /// <param name="serializer">Serializer.</param>
        public HealthCheckService(
            SwitchboardSettings settings,
            LoggingModule logging,
            Serializer serializer)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));

            Reconcile();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Reconcile the running health monitors against the current set of origin servers in settings.
        /// Origins are grouped by their health-check target so each unique target is probed once and the
        /// result is applied to every origin sharing it. Starts monitors for newly seen targets, stops
        /// monitors whose targets are gone, and re-subscribes origins whose target changed. Existing
        /// monitors keep running so their health state is preserved. Thread-safe.
        /// </summary>
        public void SyncOrigins()
        {
            Reconcile();
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_IsDisposed)
            {
                if (disposing)
                {
                    try { _TokenSource.Cancel(); } catch { }

                    lock (_MonitorsLock)
                    {
                        // Under the lock, so a Reconcile running now cannot start a monitor once this returns.
                        _IsDisposed = true;
                        foreach (OriginMonitor monitor in _Monitors.Values)
                        {
                            try { monitor.Cts.Cancel(); } catch { }
                            try { monitor.Cts.Dispose(); } catch { }
                        }
                        _Monitors.Clear();
                    }

                    _TokenSource.Dispose();
                    _Random = null;
                    _Serializer = null;
                    _Logging = null;
                    _Settings = null;
                }

                _IsDisposed = true;
            }
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Private-Methods

        // Group origins by health-check target and reconcile the running monitors: start monitors for
        // new targets, stop monitors whose target no longer has any origin, and update the subscriber
        // list of existing monitors. When an origin joins an existing monitor it inherits that monitor's
        // current health snapshot so all origins sharing a target stay consistent. Thread-safe.
        private void Reconcile()
        {
            if (_IsDisposed) return;

            lock (_MonitorsLock)
            {
                // Checked again under the lock: Dispose marks the service disposed under it, so no monitor starts after.
                if (_IsDisposed) return;

                Dictionary<string, List<OriginServer>> desired = new Dictionary<string, List<OriginServer>>();
                if (_Settings?.Origins != null)
                {
                    // Resolve HealthFrom first: an origin that follows another runs no health check of its own.
                    foreach (string unresolved in OriginStateResolver.Resolve(_Settings.Origins))
                        _Logging?.Debug(_Header + "origin " + unresolved + " has a HealthFrom that cannot be followed; it runs its own health check");

                    // An origin expanded from DNS is checked through its instances, each at its own address; a
                    // HealthFrom between expanded origins pairs instances by address.
                    List<OriginServer> checkable = new List<OriginServer>();
                    foreach (OriginServer origin in _Settings.Origins)
                    {
                        if (origin == null) continue;
                        IReadOnlyList<OriginServer> instances = origin.Instances;
                        if (instances.Count == 0)
                        {
                            checkable.Add(origin);
                            continue;
                        }
                        OriginStateResolver.ResolveInstances(origin);
                        checkable.AddRange(instances);
                    }

                    foreach (OriginServer origin in checkable)
                    {
                        if (origin == null || String.IsNullOrEmpty(origin.Hostname)) continue;
                        if (origin.HealthSource != null) continue;

                        string key = MonitorKey(origin);
                        if (!desired.TryGetValue(key, out List<OriginServer> list))
                        {
                            list = new List<OriginServer>();
                            desired[key] = list;
                        }
                        list.Add(origin);
                    }
                }

                // Stop monitors whose target no longer has any origin.
                foreach (string key in new List<string>(_Monitors.Keys))
                {
                    if (!desired.ContainsKey(key))
                    {
                        OriginMonitor stale = _Monitors[key];
                        try { stale.Cts.Cancel(); } catch { }
                        try { stale.Cts.Dispose(); } catch { }
                        _Monitors.Remove(key);
                        _Logging?.Debug(_Header + "stopped health monitor for " + key);
                    }
                }

                // Start new monitors and update the subscriber list of existing ones.
                foreach (KeyValuePair<string, List<OriginServer>> kvp in desired)
                {
                    if (_Monitors.TryGetValue(kvp.Key, out OriginMonitor existing))
                    {
                        lock (existing.OriginsLock)
                        {
                            OriginServer reference = existing.Origins.Count > 0 ? existing.Origins[0] : null;

                            // An origin newly joining an existing target inherits the current health snapshot
                            // so its badge and history line up with its peers immediately rather than starting
                            // from an empty window.
                            if (reference != null)
                            {
                                foreach (OriginServer origin in kvp.Value)
                                {
                                    if (!existing.Origins.Contains(origin)) CopyHealthState(reference, origin);
                                }
                            }

                            existing.Origins = new List<OriginServer>(kvp.Value);
                        }
                    }
                    else
                    {
                        OriginMonitor monitor = new OriginMonitor
                        {
                            Origins = new List<OriginServer>(kvp.Value),
                            Cts = CancellationTokenSource.CreateLinkedTokenSource(_TokenSource.Token)
                        };
                        _Monitors[kvp.Key] = monitor;

                        string keyCopy = kvp.Key;
                        OriginMonitor monitorCopy = monitor;
                        CancellationToken token = monitor.Cts.Token;
                        _ = Task.Run(() => MonitorLoop(keyCopy, monitorCopy, token), token);
                        _Logging?.Debug(_Header + "started health monitor for " + keyCopy + " (" + kvp.Value.Count + " origin(s))");
                    }
                }
            }
        }

        // Probe a single health-check target on an interval and apply the result to every origin that
        // currently subscribes to it. The subscriber list is re-read each iteration so reconciliation
        // (origins added, removed, or edited onto/off this target) takes effect without restarting the
        // monitor. The probe interval is the smallest interval among the current subscribers.
        private async Task MonitorLoop(string key, OriginMonitor monitor, CancellationToken token)
        {
            _Logging?.Debug(_Header + "starting health monitor for " + key);

            // Monitors are keyed by the probe target including its rules, so the rules are fixed for the
            // lifetime of this loop. A configured status set disables redirects so 3xx can be matched.
            HealthCheckRules initialRules;
            lock (monitor.OriginsLock) initialRules = monitor.Origins.Count > 0 ? monitor.Origins[0].HealthCheckRules : new HealthCheckRules();
            SocketsHttpHandler handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = HealthProbeEvaluator.FollowRedirects(initialRules),
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
            OriginServer tlsOrigin;
            lock (monitor.OriginsLock) tlsOrigin = monitor.Origins.Count > 0 ? monitor.Origins[0] : null;
            string tlsHost = tlsOrigin != null ? OriginTls.HostHeader(tlsOrigin) : null;
            if (tlsOrigin != null && tlsOrigin.Address != null)
                OriginHttpClientCache.PinAddress(handler, tlsOrigin.Address);
            // A Tcp origin is probed with a TCP connect and ignores Ssl, so it gets no TLS client.
            if (tlsOrigin != null && tlsOrigin.Ssl && tlsOrigin.Type != OriginTypeEnum.Tcp)
            {
                try
                {
                    OriginHttpClientCache.ApplyTls(handler, tlsOrigin.Connection?.Tls, tlsOrigin.Hostname);
                }
                catch (OriginTlsException e)
                {
                    // Probes then fail TLS validation and the origin is marked unhealthy, which is what it is.
                    _Logging?.Warn(_Header + "origin " + tlsOrigin.Identifier + ": " + e.Message);
                    handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) => false;
                }
            }

            using (HttpClient client = new HttpClient(handler, true))
            {
                client.Timeout = TimeSpan.FromMilliseconds(initialRules.TimeoutMs);

                while (!token.IsCancellationRequested)
                {
                    long iterationStartMs = Environment.TickCount64;
                    DateTime probeStartUtc = DateTime.UtcNow;

                    // Defensive: only the monitor currently registered for this key may probe and fan out.
                    // If this monitor was superseded (or ever leaked) it stops here, guaranteeing exactly
                    // one active health check per target so each origin records one sample per interval.
                    lock (_MonitorsLock)
                    {
                        if (!_Monitors.TryGetValue(key, out OriginMonitor current) || !ReferenceEquals(current, monitor))
                            break;
                    }

                    OriginServer[] subscribers;
                    lock (monitor.OriginsLock) subscribers = monitor.Origins.ToArray();

                    if (subscribers.Length == 0)
                    {
                        try { await Task.Delay(1000, token); } catch (OperationCanceledException) { break; }
                        continue;
                    }

                    OriginServer probe = subscribers[0];
                    HealthCheckRules rules = probe.HealthCheckRules ?? new HealthCheckRules();
                    string url = probe.Type == OriginTypeEnum.Tcp
                        ? "tcp://" + probe.Hostname + ":" + probe.Port
                        : HealthProbeEvaluator.BuildUrl(probe.Ssl, probe.Hostname, probe.Port, probe.HealthCheckUrl, rules);

                    bool success = false;
                    bool cancelled = false;
                    string error = null;
                    string reason = null;

                    try
                    {
                        if (probe.Type == OriginTypeEnum.Tcp)
                        {
                            // A Tcp origin's default check is a TCP connect. Only HealthCheckRules.TimeoutMs applies.
                            await ProbeTcpAsync(probe.Address != null ? probe.Address.ToString() : probe.Hostname, probe.Port, rules.TimeoutMs, token).ConfigureAwait(false);
                            success = true;
                        }
                        else
                        {
                            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethodConverter(probe.HealthCheckMethod), url))
                            {
                                // Probe with the protocol the gateway uses for this origin (MatchClient probes with HTTP/1.1).
                                (Version probeVersion, HttpVersionPolicy probePolicy) = OriginProtocolSelector.Select(probe.Connection, probe.Ssl, null);
                                request.Version = probeVersion;
                                request.VersionPolicy = probePolicy;
                                if (!String.IsNullOrWhiteSpace(rules.HostHeader)) request.Headers.Host = rules.HostHeader.Trim();
                                else if (tlsHost != null) request.Headers.Host = tlsHost;
                                foreach (KeyValuePair<string, string> header in rules.Headers)
                                {
                                    if (String.IsNullOrWhiteSpace(header.Key)) continue;
                                    request.Headers.TryAddWithoutValidation(header.Key, header.Value ?? "");
                                }

                                using (HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token))
                                {
                                    string body = null;
                                    if (HealthProbeEvaluator.NeedsBody(rules))
                                        body = await ReadBodyAsync(response, token).ConfigureAwait(false);
                                    success = HealthProbeEvaluator.Evaluate((int)response.StatusCode, body, rules, out error, out reason);
                                }
                            }
                        }
                    }
                    catch (HttpRequestException hre) { error = hre.Message; reason = ClassifyProbeException(hre); }
                    catch (HttpIOException ioe) { error = ioe.Message; reason = TelemetryLabels.HealthReason.ConnectionError; }
                    catch (SocketException se) { error = se.Message; reason = ClassifyProbeException(se); }
                    catch (TaskCanceledException) { if (token.IsCancellationRequested) cancelled = true; else { error = "Timeout"; reason = TelemetryLabels.HealthReason.Timeout; } }
                    catch (OperationCanceledException) { if (token.IsCancellationRequested) cancelled = true; else { error = "Timeout"; reason = TelemetryLabels.HealthReason.Timeout; } }
                    catch (Exception e) { error = e.Message; reason = TelemetryLabels.HealthReason.Error; }

                    if (!success && reason == null) reason = TelemetryLabels.HealthReason.Error;

                    if (cancelled) break;

                    // Fan the single probe result out to every origin subscribing to this target.
                    foreach (OriginServer origin in subscribers)
                    {
                        if (success) RecordSuccess(origin, probeStartUtc);
                        else RecordFailure(origin, error, reason, probeStartUtc);
                    }

                    if (success)
                        _Logging?.Debug(_Header + "health check succeeded for " + url + " (" + subscribers.Length + " origin(s))");
                    else
                        _Logging?.Debug(_Header + "health check failed for " + url + " (" + subscribers.Length + " origin(s)) reason " + reason + ": " + error);

                    int interval = Int32.MaxValue;
                    foreach (OriginServer origin in subscribers)
                        if (origin.HealthCheckIntervalMs < interval) interval = origin.HealthCheckIntervalMs;
                    if (interval == Int32.MaxValue) interval = 10000;

                    // Delay by the interval minus the time this iteration already took, so every origin is
                    // checked on the same fixed cadence regardless of how long the probe took (a slow or
                    // timing-out target no longer accrues samples more slowly than a fast, healthy one).
                    int elapsedMs = (int)Math.Min(Int32.MaxValue, Environment.TickCount64 - iterationStartMs);
                    int delayMs = Math.Max(0, interval - elapsedMs);

                    try { await Task.Delay(delayMs, token); } catch (OperationCanceledException) { break; }
                }
            }

            _Logging?.Debug(_Header + "stopping health monitor for " + key);
        }

        /// <summary>
        /// The log line for an origin that returned to routing early from passive ejection. Slow start is mentioned
        /// only for an origin that is not <see cref="OriginTypeEnum.Tcp"/> and has <c>SlowStartMs</c> set: TCP origin
        /// selection ignores <c>SlowStartMs</c>.
        /// </summary>
        /// <param name="origin">Origin.</param>
        /// <returns>Message, without the service header.</returns>
        internal static string EarlyReturnMessage(OriginServer origin)
        {
            return "origin " + origin.Identifier + " returned to routing early from passive ejection after "
                + origin.HealthyThreshold + " consecutive passing health checks"
                + (origin.Type != OriginTypeEnum.Tcp && origin.SlowStartMs > 0 ? ", with slow start over " + origin.SlowStartMs + "ms" : "");
        }

        // Build the target signature for an origin's health check: method, scheme, host, port, URL, and
        // rules. Origins that produce the same signature are probed by a single shared monitor.
        private static string MonitorKey(OriginServer origin)
        {
            if (origin.Type == OriginTypeEnum.Tcp)
            {
                string tcpHost = (origin.Hostname ?? String.Empty).Trim().ToLowerInvariant();
                return "TCP|" + tcpHost + ":" + origin.Port + "|" + (origin.HealthCheckRules?.TimeoutMs ?? 1000) + AddressKey(origin);
            }

            string scheme = origin.Ssl ? "https" : "http";
            string host = (origin.Hostname ?? String.Empty).Trim().ToLowerInvariant();
            string path = origin.HealthCheckUrl ?? "/";
            return origin.HealthCheckMethod + "|" + scheme + "://" + host + ":" + origin.Port + path
                + "|" + PolicyCloner.Serialize(origin.HealthCheckRules)
                + "|" + (origin.Connection?.Protocol ?? OriginProtocolEnum.Http11) + "|" + (origin.Connection?.ProtocolFallback ?? true)
                + "|" + OriginTls.Key(origin.Connection?.Tls) + AddressKey(origin);
        }

        // An expanded instance is probed at its own address, so instances of one hostname never share a monitor.
        private static string AddressKey(OriginServer origin)
        {
            return origin.Address != null ? "|@" + origin.Address.ToString() : "";
        }

        // Connect to host:port and close the connection at once. Throws SocketException when the connection is
        // refused or the name does not resolve, and OperationCanceledException (with the outer token not
        // cancelled) when the connect takes longer than timeoutMs.
        private static async Task ProbeTcpAsync(string host, int port, int timeoutMs, CancellationToken token)
        {
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp))
            {
                timeout.CancelAfter(timeoutMs);
                socket.NoDelay = true;
                await socket.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
                try { socket.Shutdown(SocketShutdown.Both); } catch (SocketException) { }
            }
        }

        private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken token)
        {
            using (Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                int read;
                while (ms.Length < HealthProbeEvaluator.MaxBodyBytes
                    && (read = await stream.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, HealthProbeEvaluator.MaxBodyBytes - ms.Length), token).ConfigureAwait(false)) > 0)
                {
                    ms.Write(buffer, 0, read);
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        // Copy the runtime health snapshot (state, counters, timestamps, and rolling history) from one
        // origin to another so an origin joining an existing target is immediately consistent with its peers.
        private static void CopyHealthState(OriginServer from, OriginServer to)
        {
            if (ReferenceEquals(from, to)) return;

            lock (from.Lock)
            {
                List<HealthCheckRecord> historyCopy = new List<HealthCheckRecord>(from.CheckHistory.Count);
                foreach (HealthCheckRecord record in from.CheckHistory)
                    historyCopy.Add(new HealthCheckRecord(record.TimestampUtc, record.Success));

                lock (to.Lock)
                {
                    to.Healthy = from.Healthy;
                    to.HealthCheckSuccess = from.HealthCheckSuccess;
                    to.HealthCheckFailure = from.HealthCheckFailure;
                    to.LastError = from.LastError;
                    to.FirstCheckUtc = from.FirstCheckUtc;
                    to.LastCheckUtc = from.LastCheckUtc;
                    to.LastHealthyUtc = from.LastHealthyUtc;
                    to.LastUnhealthyUtc = from.LastUnhealthyUtc;
                    to.LastStateChangeUtc = from.LastStateChangeUtc;
                    to.TotalUptimeMs = from.TotalUptimeMs;
                    to.TotalDowntimeMs = from.TotalDowntimeMs;
                    to.CheckHistory.Clear();
                    to.CheckHistory.AddRange(historyCopy);
                }
            }
        }

        // Record a successful health check against the origin and flip it healthy once the healthy
        // threshold is reached. Updates the rolling history, timestamps, and banked uptime/downtime
        // under the origin's lock. A passively ejected origin returns early once HealthyThreshold checks
        // begun after the ejection pass in a row (PassiveEjection.RecordHealthCheck).
        private void RecordSuccess(OriginServer origin, DateTime probeStartUtc)
        {
            DateTime now = DateTime.UtcNow;
            bool returnedEarly = false;

            lock (origin.Lock)
            {
                if (origin.FirstCheckUtc == null)
                {
                    origin.FirstCheckUtc = now;
                    origin.LastStateChangeUtc = now;
                }

                origin.LastCheckUtc = now;
                AppendHistory(origin, now, true);

                if (origin.HealthCheckSuccess < 99) origin.HealthCheckSuccess++;
                origin.HealthCheckFailure = 0;
                origin.LastError = null;

                if (!origin.Healthy && origin.HealthCheckSuccess >= origin.HealthyThreshold)
                {
                    if (origin.LastStateChangeUtc.HasValue)
                    {
                        long downtimeMs = (long)(now - origin.LastStateChangeUtc.Value).TotalMilliseconds;
                        if (downtimeMs > 0) origin.TotalDowntimeMs += downtimeMs;
                    }

                    origin.Healthy = true;
                    origin.LastHealthyUtc = now;
                    origin.LastStateChangeUtc = now;
                    _Logging?.Info(_Header + "origin " + origin.Identifier + " is now healthy");
                }

                // Only the origin's own check counts; a monitored origin owns its state (HealthFrom followers are
                // not monitored), so an early return also returns every origin that follows it.
                if (ReferenceEquals(origin.StateOwner, origin))
                    returnedEarly = PassiveEjection.RecordHealthCheck(origin, true, probeStartUtc, now);
            }

            SwitchboardTelemetry.RecordHealthCheck(origin.Identifier, true);
            CountOrigin(Switchboard.Core.Analytics.AnalyticsCounterNames.HealthChecks, origin);

            if (returnedEarly)
            {
                _Logging?.Info(_Header + EarlyReturnMessage(origin));
                SwitchboardTelemetry.RecordEjectionEarlyReturn(origin.Identifier);
                CountOrigin(Switchboard.Core.Analytics.AnalyticsCounterNames.EarlyReturns, origin);
            }
        }

        // Record a failed health check against the origin and flip it unhealthy once the unhealthy
        // threshold is reached. Captures the error message and banks uptime on transition, under lock.
        private void RecordFailure(OriginServer origin, string errorMessage, string reason, DateTime probeStartUtc)
        {
            DateTime now = DateTime.UtcNow;

            lock (origin.Lock)
            {
                if (origin.FirstCheckUtc == null)
                {
                    origin.FirstCheckUtc = now;
                    origin.LastStateChangeUtc = now;
                }

                origin.LastCheckUtc = now;
                AppendHistory(origin, now, false);

                if (origin.HealthCheckFailure < 99) origin.HealthCheckFailure++;
                origin.HealthCheckSuccess = 0;
                origin.LastError = errorMessage;

                if (origin.Healthy && origin.HealthCheckFailure >= origin.UnhealthyThreshold)
                {
                    if (origin.LastStateChangeUtc.HasValue)
                    {
                        long uptimeMs = (long)(now - origin.LastStateChangeUtc.Value).TotalMilliseconds;
                        if (uptimeMs > 0) origin.TotalUptimeMs += uptimeMs;
                    }

                    origin.Healthy = false;
                    origin.LastUnhealthyUtc = now;
                    origin.LastStateChangeUtc = now;
                    _Logging?.Warn(_Header + "origin " + origin.Identifier + " is now unhealthy: " + (errorMessage ?? "check failed"));
                }

                // A failing check restarts the count toward an early return from passive ejection.
                if (ReferenceEquals(origin.StateOwner, origin))
                    PassiveEjection.RecordHealthCheck(origin, false, probeStartUtc, now);
            }

            SwitchboardTelemetry.RecordHealthCheck(origin.Identifier, false, reason);
            CountOrigin(Switchboard.Core.Analytics.AnalyticsCounterNames.HealthChecks, origin);
            CountOrigin(Switchboard.Core.Analytics.AnalyticsCounterNames.HealthCheckFailures, origin);
        }

        // Count an origin's analytics counter; a DNS instance counts under its origin.
        private void CountOrigin(string name, OriginServer origin)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder recorder = Analytics;
            if (recorder == null || origin == null) return;
            recorder.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(name, null, null, null, origin.Parent?.Identifier ?? origin.Identifier));
        }

        /// <summary>
        /// Map a health-probe transport failure to a bounded metric reason: <c>dns_error</c>, <c>tls_error</c>,
        /// <c>timeout</c>, or <c>connection_error</c> (refused, reset, closed mid-response, too many redirects).
        /// </summary>
        /// <param name="e">The exception thrown by the probe.</param>
        /// <returns>Reason label value.</returns>
        public static string ClassifyProbeException(Exception e)
        {
            for (Exception current = e; current != null; current = current.InnerException)
            {
                if (current is System.Security.Authentication.AuthenticationException) return TelemetryLabels.HealthReason.TlsError;
                if (current is TimeoutException) return TelemetryLabels.HealthReason.Timeout;
                if (current is SocketException se)
                {
                    if (se.SocketErrorCode == SocketError.HostNotFound
                        || se.SocketErrorCode == SocketError.NoData
                        || se.SocketErrorCode == SocketError.TryAgain)
                        return TelemetryLabels.HealthReason.DnsError;
                    return TelemetryLabels.HealthReason.ConnectionError;
                }
            }

            if (e is HttpRequestException hre && hre.HttpRequestError == HttpRequestError.NameResolutionError) return TelemetryLabels.HealthReason.DnsError;
            if (e is HttpRequestException hre2 && hre2.HttpRequestError == HttpRequestError.SecureConnectionError) return TelemetryLabels.HealthReason.TlsError;
            return TelemetryLabels.HealthReason.ConnectionError;
        }

        // Append a check result to the rolling FIFO history. Prunes records older than the 24-hour
        // retention window, then bounds the window to the most recent MaxHistorySamples entries so the
        // oldest samples fall off once the queue is full. Caller must hold origin.Lock.
        private void AppendHistory(OriginServer origin, DateTime now, bool success)
        {
            origin.CheckHistory.Add(new HealthCheckRecord(now, success));

            DateTime cutoff = now - _HistoryRetention;
            origin.CheckHistory.RemoveAll(r => r.TimestampUtc < cutoff);

            int overflow = origin.CheckHistory.Count - MaxHistorySamples;
            if (overflow > 0) origin.CheckHistory.RemoveRange(0, overflow);
        }

        private System.Net.Http.HttpMethod HttpMethodConverter(WatsonWebserver.Core.HttpMethod method)
        {
            switch (method)
            {
                case WatsonWebserver.Core.HttpMethod.GET:
                    return System.Net.Http.HttpMethod.Get;
                case WatsonWebserver.Core.HttpMethod.HEAD:
                    return System.Net.Http.HttpMethod.Head;
                case WatsonWebserver.Core.HttpMethod.PUT:
                    return System.Net.Http.HttpMethod.Put;
                case WatsonWebserver.Core.HttpMethod.POST:
                    return System.Net.Http.HttpMethod.Post;
                case WatsonWebserver.Core.HttpMethod.DELETE:
                    return System.Net.Http.HttpMethod.Delete;
                case WatsonWebserver.Core.HttpMethod.PATCH:
                    return System.Net.Http.HttpMethod.Patch;
                case WatsonWebserver.Core.HttpMethod.OPTIONS:
                    return System.Net.Http.HttpMethod.Options;
                case WatsonWebserver.Core.HttpMethod.TRACE:
                    return System.Net.Http.HttpMethod.Trace;
                default:
                    throw new ArgumentException($"Unsupported HTTP method: {method}");
            }
        }

        // A single shared health-check monitor: the probe loop's cancellation source and the mutable set
        // of origins that subscribe to this monitor's target (guarded by OriginsLock).
        private sealed class OriginMonitor
        {
            internal CancellationTokenSource Cts;
            internal List<OriginServer> Origins = new List<OriginServer>();
            internal readonly object OriginsLock = new object();
        }

        #endregion

#pragma warning restore CS1998 // Async method lacks 'await' operators and will run synchronously
    }
}
