#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Expands origins with <see cref="Switchboard.Core.Policies.OriginConnectionSettings.ExpandAddresses"/> into one
    /// virtual instance per DNS address (D1). Each instance is an <see cref="OriginServer"/> named
    /// <c>origin@address</c>, published through <see cref="OriginServer.Instances"/>, with its own health, passive
    /// ejection, drain state, and connection pool. An address that leaves DNS drains and is removed once idle; a
    /// new address joins and ramps up with the origin's slow start. Instances copy the origin's settings on every
    /// pass, so a configuration change reaches them within <see cref="PassIntervalMs"/>. Instances are runtime-only.
    /// Thread-safe: passes are serialized.
    /// </summary>
    public class OriginAddressExpansionService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Resolver used for each refresh. Default is <see cref="SystemOriginAddressResolver"/>. Never null; tests
        /// assign their own and call <see cref="RefreshAsync(CancellationToken)"/>.
        /// </summary>
        public IOriginAddressResolver Resolver
        {
            get => _Resolver;
            set => _Resolver = value ?? throw new ArgumentNullException(nameof(Resolver));
        }

        /// <summary>
        /// Health check service told to re-subscribe its monitors when instances change. May be null.
        /// </summary>
        public HealthCheckService? HealthCheckService { get; set; } = null;

        /// <summary>
        /// Invoked with an instance identifier when the instance is removed (its address left DNS and it went idle,
        /// or expansion was turned off), so pooled connections to it can be released. May be null.
        /// </summary>
        public Action<string>? InstanceRemoved { get; set; } = null;

        /// <summary>
        /// Analytics recorder for the named counters this service counts (ANALYTICS.md, Counters); null counts nothing.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder? Analytics { get; set; } = null;

        /// <summary>
        /// Milliseconds between passes of the background loop. Each pass resolves the origins whose refresh is due,
        /// copies settings to instances, removes idle drained instances, and updates each expanded origin's health
        /// summary. Default is 1000. Minimum is 100. Maximum is 60,000. Values are clamped.
        /// </summary>
        public int PassIntervalMs
        {
            get => _PassIntervalMs;
            set => _PassIntervalMs = Math.Clamp(value, 100, 60000);
        }

        /// <summary>
        /// Seconds before a failed resolution is retried, or the refresh interval when that is shorter. Also the
        /// retry interval while an origin with <c>DnsRefreshSeconds</c> 0 has never resolved. Default is 10.
        /// Minimum is 1. Maximum is 3,600. Values are clamped.
        /// </summary>
        public int RetrySeconds
        {
            get => _RetrySeconds;
            set => _RetrySeconds = Math.Clamp(value, 1, 3600);
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[OriginAddressExpansionService] ";
        private readonly SwitchboardSettings _Settings;
        private readonly LoggingModule _Logging;
        private IOriginAddressResolver _Resolver = new SystemOriginAddressResolver();
        private int _PassIntervalMs = 1000;
        private int _RetrySeconds = 10;
        private readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private readonly Dictionary<OriginServer, OriginExpansionState> _States = new Dictionary<OriginServer, OriginExpansionState>(ReferenceEqualityComparer.Instance);
        private readonly CancellationTokenSource _TokenSource = new CancellationTokenSource();
        private Task? _Loop = null;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Nothing runs until <see cref="Start"/> or <see cref="RefreshAsync(CancellationToken)"/>.
        /// </summary>
        /// <param name="settings">Live settings; their origin list is read on every pass. Cannot be null.</param>
        /// <param name="logging">Logging module. Cannot be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public OriginAddressExpansionService(SwitchboardSettings settings, LoggingModule logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the background loop. Calling it again does nothing.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown after disposal.</exception>
        public void Start()
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            if (_Loop != null) return;
            CancellationToken token = _TokenSource.Token;
            _Loop = Task.Run(() => LoopAsync(token), token);
        }

        /// <summary>
        /// Resolve every expanded origin now, whether or not its refresh is due, and apply the result.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public Task RefreshAsync(CancellationToken token = default)
        {
            return PassAsync(true, token);
        }

        /// <summary>
        /// Run one pass: resolve the expanded origins whose refresh is due, copy settings to instances, remove idle
        /// drained instances, and update health summaries.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public Task PassAsync(CancellationToken token = default)
        {
            return PassAsync(false, token);
        }

        /// <summary>
        /// Dispose: stop the loop. Instances stay on their origins.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Dispose.
        /// </summary>
        /// <param name="disposing">True when disposing managed resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_Disposed) return;
            if (disposing)
            {
                try { _TokenSource.Cancel(); } catch (ObjectDisposedException) { }
                _TokenSource.Dispose();
            }
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await PassAsync(false, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception e)
                {
                    _Logging.Warn(_Header + "pass failed: " + e.Message);
                }

                try { await Task.Delay(_PassIntervalMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private async Task PassAsync(bool force, CancellationToken token)
        {
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                bool changed = false;
                List<OriginServer> origins = _Settings.Origins != null ? _Settings.Origins.ToList() : new List<OriginServer>();
                HashSet<OriginServer> seen = new HashSet<OriginServer>(ReferenceEqualityComparer.Instance);
                DateTime now = DateTime.UtcNow;

                foreach (OriginServer origin in origins)
                {
                    token.ThrowIfCancellationRequested();
                    if (origin == null || String.IsNullOrEmpty(origin.Identifier)) continue;

                    if (!origin.Connection.ExpandAddresses)
                    {
                        if (origin.Instances.Count > 0)
                        {
                            foreach (OriginServer instance in origin.Instances) RemoveInstance(origin, instance, "expansion turned off");
                            origin.Instances = Array.Empty<OriginServer>();
                            changed = true;
                        }
                        continue;
                    }

                    seen.Add(origin);
                    if (!_States.TryGetValue(origin, out OriginExpansionState? state))
                    {
                        state = new OriginExpansionState();
                        _States[origin] = state;
                    }

                    bool due = force
                        || !String.Equals(state.Hostname, origin.Hostname, StringComparison.OrdinalIgnoreCase)
                        || (state.NextRefreshUtc.HasValue && now >= state.NextRefreshUtc.Value)
                        || (!state.NextRefreshUtc.HasValue && state.Hostname == null);
                    if (due)
                    {
                        if (await RefreshOriginAsync(origin, state, token).ConfigureAwait(false)) changed = true;
                    }

                    if (Sweep(origin)) changed = true;
                }

                // Forget origins that were removed from the configuration or no longer expand.
                foreach (OriginServer gone in _States.Keys.Where(o => !seen.Contains(o)).ToList())
                    _States.Remove(gone);

                if (changed)
                {
                    foreach (OriginServer origin in origins)
                    {
                        if (origin == null || origin.Instances.Count == 0) continue;
                        foreach (string unpaired in OriginStateResolver.ResolveInstances(origin))
                            _Logging.Debug(_Header + "instance " + unpaired + " has no instance at the same address in its HealthFrom source; it runs its own health check");
                    }
                    HealthCheckService?.SyncOrigins();
                }
            }
            finally
            {
                _Gate.Release();
            }
        }

        // Resolve one origin and reconcile its instances. Returns true when the instance list changed.
        private async Task<bool> RefreshOriginAsync(OriginServer origin, OriginExpansionState state, CancellationToken token)
        {
            string hostname = origin.Hostname;
            int refreshSeconds = origin.Connection.DnsRefreshSeconds;
            bool hostnameChanged = state.Hostname != null && !String.Equals(state.Hostname, hostname, StringComparison.OrdinalIgnoreCase);
            state.Hostname = hostname;

            List<IPAddress> addresses;
            long started = Stopwatch.GetTimestamp();
            using (Activity? activity = SwitchboardTelemetry.StartDnsActivity(origin.Identifier, hostname))
            {
                try
                {
                    IReadOnlyList<IPAddress> resolved = await _Resolver.ResolveAsync(hostname, token).ConfigureAwait(false);
                    addresses = Normalize(resolved, origin.Connection.MaxAddresses);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e) when (e is SocketException || e is ArgumentException || e is OperationCanceledException || e is InvalidOperationException)
                {
                    double failedSeconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
                    SwitchboardTelemetry.RecordDnsResolution(origin.Identifier, "failure", failedSeconds);
                    Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.DnsResolutionFailures, null, null, null, origin.Identifier));
                    activity?.SetStatus(ActivityStatusCode.Error, e.GetType().Name);
                    if (!state.LastFailed)
                        _Logging.Warn(_Header + "cannot resolve " + hostname + " for origin " + origin.Identifier + ": " + e.Message + "; keeping " + origin.Instances.Count + " instance(s)");
                    state.LastFailed = true;
                    state.NextRefreshUtc = DateTime.UtcNow.AddSeconds(RetryAfter(refreshSeconds));
                    return false;
                }

                double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
                if (addresses.Count == 0)
                {
                    // An empty answer is treated like a failure: cutting every instance on one bad answer would take the
                    // whole service out of rotation.
                    SwitchboardTelemetry.RecordDnsResolution(origin.Identifier, "empty", seconds);
                    Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.DnsResolutionFailures, null, null, null, origin.Identifier));
                    activity?.SetStatus(ActivityStatusCode.Error, "no addresses");
                    if (!state.LastFailed)
                        _Logging.Warn(_Header + hostname + " returned no addresses for origin " + origin.Identifier + "; keeping " + origin.Instances.Count + " instance(s)");
                    state.LastFailed = true;
                    state.NextRefreshUtc = DateTime.UtcNow.AddSeconds(RetryAfter(refreshSeconds));
                    return false;
                }

                SwitchboardTelemetry.RecordDnsResolution(origin.Identifier, "success", seconds);
                activity?.SetTag("dns.answer.count", addresses.Count);
                activity?.SetStatus(ActivityStatusCode.Ok);
            }

            if (state.LastFailed) _Logging.Info(_Header + hostname + " resolves again for origin " + origin.Identifier);
            state.LastFailed = false;
            state.NextRefreshUtc = refreshSeconds > 0 ? DateTime.UtcNow.AddSeconds(refreshSeconds) : null;

            // A new hostname means new machines: the old instances drain like addresses that left DNS.
            return Apply(origin, addresses, hostnameChanged);
        }

        private int RetryAfter(int refreshSeconds)
        {
            return refreshSeconds > 0 ? Math.Min(refreshSeconds, _RetrySeconds) : _RetrySeconds;
        }

        private static List<IPAddress> Normalize(IReadOnlyList<IPAddress>? resolved, int max)
        {
            List<IPAddress> result = new List<IPAddress>();
            if (resolved == null) return result;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (IPAddress address in resolved)
            {
                if (address == null) continue;
                if (address.AddressFamily != AddressFamily.InterNetwork && address.AddressFamily != AddressFamily.InterNetworkV6) continue;
                IPAddress normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
                if (seen.Add(normalized.ToString())) result.Add(normalized);
            }
            result.Sort((a, b) => String.CompareOrdinal(a.ToString(), b.ToString()));
            if (result.Count > max) result.RemoveRange(max, result.Count - max);
            return result;
        }

        // Reconcile the instance list with the resolved addresses. Returns true when it changed.
        private bool Apply(OriginServer origin, List<IPAddress> addresses, bool drainAll)
        {
            Dictionary<string, OriginServer> existing = new Dictionary<string, OriginServer>(StringComparer.Ordinal);
            foreach (OriginServer instance in origin.Instances)
                if (instance.Address != null) existing[instance.Address.ToString()] = instance;

            if (drainAll)
            {
                // Old machines are a different hostname's: keep them only until idle.
                foreach (OriginServer instance in existing.Values)
                    if (instance.ApplyAddressRemoved(true)) LogInstance(origin, instance, "draining", "hostname changed");
                existing = existing.Where(kvp => kvp.Value.AddressRemoved)
                    .ToDictionary(kvp => "old|" + kvp.Key, kvp => kvp.Value, StringComparer.Ordinal);
            }

            bool changed = false;
            List<OriginServer> next = new List<OriginServer>();
            HashSet<string> current = new HashSet<string>(StringComparer.Ordinal);
            foreach (IPAddress address in addresses)
            {
                string key = address.ToString();
                current.Add(key);
                if (existing.TryGetValue(key, out OriginServer? instance))
                {
                    if (instance.ApplyAddressRemoved(false))
                    {
                        LogInstance(origin, instance, "restored", "address is back in DNS");
                        changed = true;
                    }
                    next.Add(instance);
                    continue;
                }

                OriginServer created = CreateInstance(origin, address);
                next.Add(created);
                LogInstance(origin, created, "added", "new address");
                changed = true;
            }

            foreach (KeyValuePair<string, OriginServer> kvp in existing)
            {
                if (current.Contains(kvp.Key)) continue;
                OriginServer instance = kvp.Value;
                if (instance.ApplyAddressRemoved(true))
                {
                    LogInstance(origin, instance, "draining", "address left DNS");
                    changed = true;
                }
                next.Add(instance);
            }

            if (changed || next.Count != origin.Instances.Count)
            {
                next.Sort((a, b) => String.CompareOrdinal(a.Identifier, b.Identifier));
                // Instances that share an identifier (a hostname change back and forth) keep one entry.
                origin.Instances = next.GroupBy(i => i.Identifier, StringComparer.Ordinal).Select(g => g.First()).ToList();
                changed = true;
            }
            return changed;
        }

        // Copy settings to instances, drop drained instances that are idle, and summarize health on the origin.
        // Returns true when the instance list changed.
        private bool Sweep(OriginServer origin)
        {
            IReadOnlyList<OriginServer> instances = origin.Instances;
            if (instances.Count == 0) return false;

            List<OriginServer> keep = new List<OriginServer>(instances.Count);
            bool anyHealthy = false;
            foreach (OriginServer instance in instances)
            {
                if (instance.AddressRemoved && instance.InFlightRequests == 0 && instance.TcpConnections == 0)
                {
                    RemoveInstance(origin, instance, "drained and idle");
                    continue;
                }

                CopySettings(origin, instance);
                keep.Add(instance);
                if (!instance.AddressRemoved && instance.StateOwner.Healthy) anyHealthy = true;
            }

            lock (origin.Lock)
            {
                origin.Healthy = anyHealthy;
            }

            if (keep.Count == instances.Count) return false;
            origin.Instances = keep;
            return true;
        }

        private void RemoveInstance(OriginServer origin, OriginServer instance, string reason)
        {
            LogInstance(origin, instance, "removed", reason);
            try { InstanceRemoved?.Invoke(instance.Identifier); }
            catch (Exception e) { _Logging.Warn(_Header + "instance removal callback failed for " + instance.Identifier + ": " + e.Message); }
        }

        private void LogInstance(OriginServer origin, OriginServer instance, string change, string reason)
        {
            SwitchboardTelemetry.RecordOriginInstanceChange(origin.Identifier, change);
            if (change == "added") Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.DnsAddressesAdded, null, null, null, origin.Identifier));
            else if (change == "removed") Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.DnsAddressesRemoved, null, null, null, origin.Identifier));
            if (change == "draining")
                _Logging.Info(_Header + "instance " + instance.Identifier + " is draining (" + reason + "); " + instance.InFlightRequests + " request(s) in flight");
            else
                _Logging.Info(_Header + "instance " + instance.Identifier + " " + change + " (" + reason + ")");
        }

        /// <summary>
        /// Build the instance of an origin for one address. Exposed for tests.
        /// </summary>
        /// <param name="origin">Expanded origin. Cannot be null.</param>
        /// <param name="address">Address. Cannot be null.</param>
        /// <returns>The instance, named <c>origin@address</c>. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static OriginServer CreateInstance(OriginServer origin, IPAddress address)
        {
            ArgumentNullException.ThrowIfNull(origin);
            ArgumentNullException.ThrowIfNull(address);
            OriginServer instance = new OriginServer
            {
                Identifier = origin.Identifier + "@" + address.ToString(),
                Hostname = origin.Hostname
            };
            instance.Parent = origin;
            instance.Address = address;
            CopySettings(origin, instance);
            return instance;
        }

        private static void CopySettings(OriginServer from, OriginServer to)
        {
            to.Name = from.Name;
            if (!String.Equals(to.Hostname, from.Hostname, StringComparison.Ordinal)) to.Hostname = from.Hostname;
            to.Port = from.Port;
            to.Ssl = from.Ssl;
            to.Type = from.Type;
            if (!ReferenceEquals(to.Labels, from.Labels) && !LabelsEqual(to.Labels, from.Labels)) to.Labels = from.Labels;
            to.HealthCheckIntervalMs = from.HealthCheckIntervalMs;
            to.UnhealthyThreshold = from.UnhealthyThreshold;
            to.HealthyThreshold = from.HealthyThreshold;
            to.HealthCheckMethod = from.HealthCheckMethod;
            to.HealthCheckUrl = from.HealthCheckUrl;
            to.MaxParallelRequests = from.MaxParallelRequests;
            to.RateLimitRequestsThreshold = from.RateLimitRequestsThreshold;
            to.SlowStartMs = from.SlowStartMs;
            to.MaxFailures = from.MaxFailures;
            to.EjectionDurationMs = from.EjectionDurationMs;
            to.MaxEjectionDurationMs = from.MaxEjectionDurationMs;
            to.EjectionBackoffWindowMs = from.EjectionBackoffWindowMs;
            to.LogRequest = from.LogRequest;
            to.LogRequestBody = from.LogRequestBody;
            to.LogResponse = from.LogResponse;
            to.LogResponseBody = from.LogResponseBody;
            to.CaptureRequestBody = from.CaptureRequestBody;
            to.CaptureResponseBody = from.CaptureResponseBody;
            to.CaptureRequestHeaders = from.CaptureRequestHeaders;
            to.CaptureResponseHeaders = from.CaptureResponseHeaders;
            to.MaxCaptureRequestBodySize = from.MaxCaptureRequestBodySize;
            to.MaxCaptureResponseBodySize = from.MaxCaptureResponseBodySize;
            to.HealthCheckRules = from.HealthCheckRules;
            to.Connection = from.Connection;
        }

        private static bool LabelsEqual(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            if (a.Count != b.Count) return false;
            foreach (KeyValuePair<string, string> kvp in a)
                if (!b.TryGetValue(kvp.Key, out string? value) || !String.Equals(value, kvp.Value, StringComparison.Ordinal)) return false;
            return true;
        }

        #endregion
    }
}
