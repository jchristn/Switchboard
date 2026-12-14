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
    /// Since 7.4.0 an origin with <see cref="Switchboard.Core.Policies.OriginConnectionSettings.Srv"/> is expanded from the
    /// SRV records of its name instead (<see cref="SrvResolver"/>): one instance per target address and port, named
    /// <c>origin@address:port</c>, carrying the record's priority and weight, and refreshed when the records' time to live
    /// runs out (within the origin's <c>Srv.MinRefreshSeconds</c> and <c>Srv.MaxRefreshSeconds</c>).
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
        /// Resolver for the SRV records of origins with <c>Connection.Srv</c> (7.4.0). Default is
        /// <see cref="DnsOriginSrvResolver"/>. Never null; tests assign their own. A target the SRV resolver returns without
        /// addresses is resolved with <see cref="Resolver"/>.
        /// </summary>
        public IOriginSrvResolver SrvResolver
        {
            get => _SrvResolver;
            set => _SrvResolver = value ?? throw new ArgumentNullException(nameof(SrvResolver));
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
        private IOriginSrvResolver _SrvResolver = new DnsOriginSrvResolver();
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

        #region Internal-Methods

        // Test seam: when the origin's next lookup is due (null when none is scheduled or the origin is not expanded).
        internal DateTime? NextRefreshUtc(OriginServer origin)
        {
            _Gate.Wait();
            try
            {
                return _States.TryGetValue(origin, out OriginExpansionState? state) ? state.NextRefreshUtc : null;
            }
            finally
            {
                _Gate.Release();
            }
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

                    if (!origin.Connection.Expands)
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
                        || !String.Equals(state.Hostname, SourceKey(origin), StringComparison.OrdinalIgnoreCase)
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

        // What an expanded origin is resolved from: its hostname, or "srv:" and its SRV name. A change drains the old instances.
        private static string SourceKey(OriginServer origin)
        {
            Switchboard.Core.Policies.OriginSrvSettings? srv = origin.Connection.Srv;
            return srv != null ? "srv:" + (srv.Name ?? "") : origin.Hostname;
        }

        // Resolve one origin and reconcile its instances. Returns true when the instance list changed.
        private async Task<bool> RefreshOriginAsync(OriginServer origin, OriginExpansionState state, CancellationToken token)
        {
            if (origin.Connection.Srv != null) return await RefreshSrvOriginAsync(origin, origin.Connection.Srv, state, token).ConfigureAwait(false);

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
            return Apply(origin, addresses.Select(a => new OriginInstanceSpec { Address = a }).ToList(), hostnameChanged);
        }

        // Look up one origin's SRV records (7.4.0), resolve their targets, and reconcile its instances. Returns true when the
        // instance list changed. A failed or empty lookup keeps the current instances, as for A and AAAA expansion.
        private async Task<bool> RefreshSrvOriginAsync(OriginServer origin, Switchboard.Core.Policies.OriginSrvSettings srv, OriginExpansionState state, CancellationToken token)
        {
            string name = srv.Name ?? "";
            string source = SourceKey(origin);
            bool sourceChanged = state.Hostname != null && !String.Equals(state.Hostname, source, StringComparison.OrdinalIgnoreCase);
            state.Hostname = source;
            int retrySeconds = Math.Max(srv.MinRefreshSeconds, Math.Min(_RetrySeconds, srv.MaxRefreshSeconds));

            List<OriginInstanceSpec> specs;
            int? ttl;
            long started = Stopwatch.GetTimestamp();
            using (Activity? activity = SwitchboardTelemetry.StartDnsActivity(origin.Identifier, name))
            {
                activity?.SetTag("dns.question.type", "SRV");
                string? failure = null;
                try
                {
                    if (String.IsNullOrEmpty(name)) throw new ArgumentException("Connection.Srv has no Name.");
                    SrvLookupResult lookup = await _SrvResolver.ResolveAsync(srv, token).ConfigureAwait(false);
                    ttl = lookup.TtlSeconds;
                    specs = await BuildSrvSpecsAsync(origin, lookup, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e) when (e is Switchboard.Core.Dns.DnsQueryException || e is Switchboard.Core.Dns.DnsFormatException
                    || e is SocketException || e is ArgumentException || e is OperationCanceledException || e is InvalidOperationException)
                {
                    failure = e.Message;
                    specs = new List<OriginInstanceSpec>();
                    ttl = null;
                    SwitchboardTelemetry.RecordDnsResolution(origin.Identifier, "failure", Stopwatch.GetElapsedTime(started).TotalSeconds);
                    activity?.SetStatus(ActivityStatusCode.Error, e.GetType().Name);
                }

                if (failure == null && specs.Count == 0)
                {
                    failure = "no SRV targets with addresses";
                    SwitchboardTelemetry.RecordDnsResolution(origin.Identifier, "empty", Stopwatch.GetElapsedTime(started).TotalSeconds);
                    activity?.SetStatus(ActivityStatusCode.Error, "no targets");
                }

                if (failure != null)
                {
                    Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.DnsResolutionFailures, null, null, null, origin.Identifier));
                    if (!state.LastFailed)
                        _Logging.Warn(_Header + "SRV lookup of " + name + " for origin " + origin.Identifier + " failed: " + failure + "; keeping " + origin.Instances.Count + " instance(s)");
                    state.LastFailed = true;
                    state.NextRefreshUtc = DateTime.UtcNow.AddSeconds(retrySeconds);
                    return false;
                }

                SwitchboardTelemetry.RecordDnsResolution(origin.Identifier, "success", Stopwatch.GetElapsedTime(started).TotalSeconds);
                activity?.SetTag("dns.answer.count", specs.Count);
                activity?.SetStatus(ActivityStatusCode.Ok);
            }

            if (state.LastFailed) _Logging.Info(_Header + "SRV lookup of " + name + " succeeds again for origin " + origin.Identifier);
            state.LastFailed = false;
            int refresh = Math.Clamp(ttl ?? srv.MaxRefreshSeconds, srv.MinRefreshSeconds, Math.Max(srv.MinRefreshSeconds, srv.MaxRefreshSeconds));
            state.NextRefreshUtc = DateTime.UtcNow.AddSeconds(refresh);

            return Apply(origin, specs, sourceChanged);
        }

        // Turn an SRV lookup into instance specs: one per target address and port, ordered by priority, then key, capped at
        // MaxAddresses. Targets returned without addresses are resolved with Resolver; one that fails is left out. The
        // priority becomes a rank (0 for the lowest value), and the weight a factor whose average over a priority's instances
        // is 1: the target's weight split over its addresses, with a weight of 0 among positive weights getting a hundredth
        // of the smallest positive weight (RFC 2782: a very small chance).
        private async Task<List<OriginInstanceSpec>> BuildSrvSpecsAsync(OriginServer origin, SrvLookupResult lookup, CancellationToken token)
        {
            Dictionary<string, List<IPAddress>> resolved = new Dictionary<string, List<IPAddress>>(StringComparer.OrdinalIgnoreCase);
            List<OriginInstanceSpec> specs = new List<OriginInstanceSpec>();
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<OriginInstanceSpec, int> perTarget = new Dictionary<OriginInstanceSpec, int>(ReferenceEqualityComparer.Instance);

            foreach (SrvTargetRecord record in lookup.Records.OrderBy(r => r.Priority).ThenBy(r => r.Target, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Port))
            {
                if (record == null || String.IsNullOrEmpty(record.Target) || record.Port <= 0 || record.Port > 65535) continue;
                List<IPAddress> addresses;
                if (record.Addresses != null && record.Addresses.Count > 0)
                {
                    addresses = Normalize(record.Addresses, Int32.MaxValue);
                }
                else if (!resolved.TryGetValue(record.Target, out List<IPAddress>? cached))
                {
                    try
                    {
                        addresses = Normalize(await _Resolver.ResolveAsync(record.Target, token).ConfigureAwait(false), Int32.MaxValue);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception e) when (e is SocketException || e is ArgumentException || e is OperationCanceledException || e is InvalidOperationException)
                    {
                        _Logging.Debug(_Header + "SRV target " + record.Target + " of origin " + origin.Identifier + " does not resolve: " + e.Message);
                        addresses = new List<IPAddress>();
                    }
                    resolved[record.Target] = addresses;
                }
                else
                {
                    addresses = cached;
                }

                List<OriginInstanceSpec> fromRecord = new List<OriginInstanceSpec>();
                foreach (IPAddress address in addresses)
                {
                    OriginInstanceSpec spec = new OriginInstanceSpec
                    {
                        Address = address,
                        Port = record.Port,
                        Target = record.Target.TrimEnd('.'),
                        Priority = record.Priority,
                        Weight = record.Weight
                    };
                    // The same address and port from two records keeps the first (lowest priority).
                    if (keys.Add(spec.Key)) fromRecord.Add(spec);
                }
                foreach (OriginInstanceSpec spec in fromRecord) perTarget[spec] = fromRecord.Count;
                specs.AddRange(fromRecord);
            }

            int max = origin.Connection.MaxAddresses;
            if (specs.Count > max) specs.RemoveRange(max, specs.Count - max);

            List<int> priorities = specs.Select(sp => sp.Priority).Distinct().OrderBy(pr => pr).ToList();
            foreach (IGrouping<int, OriginInstanceSpec> group in specs.GroupBy(sp => sp.Priority))
            {
                int rank = priorities.IndexOf(group.Key);
                List<OriginInstanceSpec> members = group.ToList();
                int minPositive = members.Where(m => m.Weight > 0).Select(m => m.Weight).DefaultIfEmpty(0).Min();
                double Share(OriginInstanceSpec m)
                {
                    double weight = minPositive == 0 ? 1.0 : (m.Weight > 0 ? m.Weight : minPositive / 100.0);
                    return weight / perTarget[m];
                }
                double total = members.Sum(Share);
                foreach (OriginInstanceSpec m in members)
                {
                    m.Rank = rank;
                    m.Scale = total > 0 ? Share(m) * members.Count / total : 1.0;
                }
            }

            return specs;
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

        // Reconcile the instance list with the resolved addresses (or SRV address and port pairs). Returns true when it changed.
        private bool Apply(OriginServer origin, List<OriginInstanceSpec> specs, bool drainAll)
        {
            Dictionary<string, OriginServer> existing = new Dictionary<string, OriginServer>(StringComparer.Ordinal);
            foreach (OriginServer instance in origin.Instances)
                if (instance.Address != null) existing[InstanceKey(instance)] = instance;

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
            foreach (OriginInstanceSpec spec in specs)
            {
                string key = spec.Key;
                current.Add(key);
                if (existing.TryGetValue(key, out OriginServer? instance))
                {
                    if (instance.ApplyAddressRemoved(false))
                    {
                        LogInstance(origin, instance, "restored", "address is back in DNS");
                        changed = true;
                    }
                    ApplySrv(instance, spec);
                    next.Add(instance);
                    continue;
                }

                OriginServer created = CreateInstance(origin, spec);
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

        // The key that matches an existing instance to a spec: its address, or for an SRV instance its address and port.
        private static string InstanceKey(OriginServer instance)
        {
            return OriginInstanceSpec.KeyOf(instance.Address!, instance.SrvTarget != null ? instance.Port : null);
        }

        private static OriginServer CreateInstance(OriginServer origin, OriginInstanceSpec spec)
        {
            if (spec.Port == null) return CreateInstance(origin, spec.Address);
            OriginServer instance = new OriginServer
            {
                Identifier = origin.Identifier + "@" + spec.Key,
                Hostname = origin.Hostname,
                Port = spec.Port.Value
            };
            instance.Parent = origin;
            instance.Address = spec.Address;
            ApplySrv(instance, spec);
            CopySettings(origin, instance);
            return instance;
        }

        // Carry an SRV record's details to its instance (they can change between lookups without changing the instance).
        private static void ApplySrv(OriginServer instance, OriginInstanceSpec spec)
        {
            if (spec.Port == null) return;
            instance.SrvTarget = spec.Target;
            instance.SrvPriority = spec.Priority;
            instance.SrvWeight = spec.Weight;
            instance.SrvPriorityRank = spec.Rank;
            instance.SrvWeightScale = spec.Scale;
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
            // An SRV instance (7.4.0) keeps its record's port.
            if (to.SrvTarget == null) to.Port = from.Port;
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
