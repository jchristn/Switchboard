namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Client;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using SyslogLogging;
    using WatsonWebserver.Core;

    /// <summary>
    /// Projects database-managed configuration (created and edited through the management API and
    /// dashboard) into the live in-memory settings the gateway and health-check services consume.
    /// The settings loaded from the configuration file at startup are treated as an immutable
    /// baseline; database-only resources (those not present in the baseline) are merged on top so
    /// dashboard-created origins and endpoints take effect without a restart. A background monitor
    /// polls for changes and reloads only when the projected configuration actually changes.
    /// </summary>
    public class ConfigurationReloadService : IDisposable
    {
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
        /// Health-check service to reconcile after each reload so newly added origins begin health
        /// checks and removed origins stop. May be null (for example during the initial hydrate,
        /// before the health-check service is constructed).
        /// </summary>
        public HealthCheckService HealthCheckService { get; set; } = null;

        /// <summary>
        /// Called after a reload that changed the running configuration (7.4.1), whatever caused it: the background poll, a
        /// requested reload, or <see cref="SwitchboardDaemon.ApplyConfigurationAsync"/>. The daemon marks the OpenAPI
        /// document stale here. Must be cheap and must not call back into this service. Null (the default) does nothing.
        /// </summary>
        internal Action ConfigurationChanged { get; set; } = null;

        /// <summary>
        /// Test seam: runs in <see cref="ReplaceAsync"/> after the rows are committed and before the reload, so a test can
        /// make the post-commit step fail. Null (the default) in production.
        /// </summary>
        internal Func<Task> AfterReplaceCommitted { get; set; } = null;

        /// <summary>
        /// Interval, in milliseconds, at which the background monitor polls the database for
        /// configuration changes. Default is 3000. Minimum is 500.
        /// </summary>
        public int PollIntervalMs
        {
            get => _PollIntervalMs;
            set
            {
                if (value < 500) throw new ArgumentOutOfRangeException(nameof(PollIntervalMs));
                _PollIntervalMs = value;
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[ConfigurationReloadService] ";
        private SwitchboardSettings _Settings = null;
        private SwitchboardClient _Client = null;
        private LoggingModule _Logging = null;
        private int _PollIntervalMs = 3000;

        // The baseline: the settings object's resources at construction, replaced as a whole by ReplaceAsync (7.1.0
        // ApplyConfigurationAsync). Each field is swapped by reference under _ReloadLock and never changed in place, so
        // the IsSettingsFile* lookups read a consistent set without a lock.
        private List<OriginServer> _BaselineOrigins;
        private List<ApiEndpoint> _BaselineEndpoints;
        private List<string> _BaselineBlockedHeaders;
        private HashSet<string> _BaselineOriginIdentifiers;
        private HashSet<string> _BaselineEndpointIdentifiers;
        private List<TcpEndpoint> _BaselineTcpEndpoints;
        private HashSet<string> _BaselineTcpEndpointIdentifiers;

        private readonly object _ReloadLock = new object();
        // One reload or replacement at a time, so a poll never runs between a replacement's commit and its new baseline.
        private readonly SemaphoreSlim _ReloadGate = new SemaphoreSlim(1, 1);
        private string _LastSignature = null;
        // OpenAPI documentation warnings already logged and still true, so a reload logs only what is new.
        private HashSet<string> _LoggedDocumentationWarnings = new HashSet<string>(StringComparer.Ordinal);

        private CancellationTokenSource _TokenSource = new CancellationTokenSource();
        private Task _MonitorTask = null;
        private bool _IsDisposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Settings. The current Origins/Endpoints/BlockedHeaders are captured as the immutable baseline.</param>
        /// <param name="client">Switchboard client for database access.</param>
        /// <param name="logging">Logging.</param>
        public ConfigurationReloadService(
            SwitchboardSettings settings,
            SwitchboardClient client,
            LoggingModule logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Client = client ?? throw new ArgumentNullException(nameof(client));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));

            _BaselineOrigins = _Settings.Origins != null ? new List<OriginServer>(_Settings.Origins) : new List<OriginServer>();
            _BaselineEndpoints = _Settings.Endpoints != null ? new List<ApiEndpoint>(_Settings.Endpoints) : new List<ApiEndpoint>();
            _BaselineBlockedHeaders = _Settings.BlockedHeaders != null ? new List<string>(_Settings.BlockedHeaders) : new List<string>();

            _BaselineOriginIdentifiers = new HashSet<string>(_BaselineOrigins.Where(o => o.Identifier != null).Select(o => o.Identifier));
            _BaselineEndpointIdentifiers = new HashSet<string>(_BaselineEndpoints.Where(e => e.Identifier != null).Select(e => e.Identifier));

            // TCP endpoints (v7): settings-file entries are the baseline; database rows with other identifiers are added.
            _BaselineTcpEndpoints = _Settings.TcpEndpoints != null ? _Settings.TcpEndpoints.Where(t => t != null).ToList() : new List<TcpEndpoint>();
            _BaselineTcpEndpointIdentifiers = new HashSet<string>(_BaselineTcpEndpoints.Select(t => t.Identifier), StringComparer.Ordinal);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the background monitor that reloads configuration when the database changes.
        /// </summary>
        public void StartMonitor()
        {
            if (_MonitorTask != null) return;
            _MonitorTask = Task.Run(() => MonitorLoop(_TokenSource.Token));
        }

        /// <summary>
        /// True when the endpoint is part of the settings-file baseline. Such an endpoint keeps its settings-file
        /// definition at runtime, so changes to its database copy have no effect on this instance.
        /// </summary>
        /// <param name="identifier">Endpoint identifier.</param>
        /// <returns>True for a settings-file endpoint; false otherwise, including for a null or empty identifier.</returns>
        public bool IsSettingsFileEndpoint(string identifier)
        {
            if (String.IsNullOrEmpty(identifier)) return false;
            return _BaselineEndpointIdentifiers.Contains(identifier);
        }

        /// <summary>
        /// True when the origin is part of the settings-file baseline. Such an origin keeps its settings-file definition
        /// at runtime (only its drain state is read from the database), so other changes to its database copy have no
        /// effect on this instance.
        /// </summary>
        /// <param name="identifier">Origin identifier.</param>
        /// <returns>True for a settings-file origin; false otherwise, including for a null or empty identifier.</returns>
        public bool IsSettingsFileOrigin(string identifier)
        {
            if (String.IsNullOrEmpty(identifier)) return false;
            return _BaselineOriginIdentifiers.Contains(identifier);
        }

        /// <summary>
        /// True when the TCP endpoint is part of the settings-file baseline. Such a TCP endpoint keeps its settings-file
        /// definition at runtime, so changes to its database copy have no effect on this instance.
        /// </summary>
        /// <param name="identifier">TCP endpoint identifier.</param>
        /// <returns>True for a settings-file TCP endpoint; false otherwise, including for a null or empty identifier.</returns>
        public bool IsSettingsFileTcpEndpoint(string identifier)
        {
            if (String.IsNullOrEmpty(identifier)) return false;
            return _BaselineTcpEndpointIdentifiers.Contains(identifier);
        }

        /// <summary>
        /// True when the header is in the settings-file baseline of blocked headers (compared without regard to case).
        /// Such a header stays blocked on this instance whatever the database holds.
        /// </summary>
        /// <param name="headerName">Header name.</param>
        /// <returns>True for a settings-file blocked header; false otherwise, including for a null or empty name.</returns>
        public bool IsSettingsFileBlockedHeader(string headerName)
        {
            if (String.IsNullOrEmpty(headerName)) return false;
            return _BaselineBlockedHeaders.Contains(headerName, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Reload configuration from the database into settings, merging database-only resources on
        /// top of the baseline. No-op (returns false) when the projected configuration is unchanged
        /// since the last reload.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if settings were updated; false if nothing changed.</returns>
        public async Task<bool> ReloadAsync(CancellationToken token = default)
        {
            await _ReloadGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await ReloadCoreAsync(token).ConfigureAwait(false);
            }
            finally
            {
                _ReloadGate.Release();
            }
        }

        /// <summary>
        /// Replace the whole configuration (7.1.0, <see cref="SwitchboardDaemon.ApplyConfigurationAsync"/>): write the rows
        /// in one transaction (<see cref="Database.IDatabaseDriver.ReplaceConfigurationAsync"/>), make them the new
        /// baseline in place of the settings object's resources, and reload. Origins whose identifier survives keep their
        /// runtime object, and with it their health, ejection, drain, and DNS-expanded instances. Resources that are not in
        /// the rows are gone from the database and the baseline, so no later reload brings them back. Runs alone: a reload
        /// waits for it.
        /// </summary>
        /// <param name="rows">The configuration in stored form, already validated. Cannot be null.</param>
        /// <param name="token">Cancellation token. Once the rows are committed the rest is not cancelled.</param>
        /// <returns>Null when the running configuration follows the committed rows; otherwise the exception the reload
        /// after the commit threw. The rows and the new baseline stay committed either way (the apply is not undone): the
        /// failure is logged, and the next reload (the background poll, or <see cref="ReloadAsync"/>) projects them, since
        /// the last signature is cleared.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="rows"/> is null.</exception>
        internal async Task<Exception> ReplaceAsync(Database.ConfigurationReplacement rows, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(rows);
            await _ReloadGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await _Client.Database.ReplaceConfigurationAsync(rows, token).ConfigureAwait(false);

                lock (_ReloadLock)
                {
                    Dictionary<string, OriginServer> existing = new Dictionary<string, OriginServer>(StringComparer.Ordinal);
                    if (_Settings.Origins != null)
                    {
                        foreach (OriginServer o in _Settings.Origins)
                            if (o != null && o.Identifier != null) existing[o.Identifier] = o;
                    }

                    List<OriginServer> origins = new List<OriginServer>();
                    foreach (OriginServerConfig cfg in rows.Origins)
                    {
                        OriginServer origin = existing.TryGetValue(cfg.Identifier, out OriginServer reuse)
                            ? reuse
                            : new OriginServer { Identifier = cfg.Identifier };
                        ApplyOriginConfig(origin, cfg);
                        origins.Add(origin);
                    }

                    _BaselineOrigins = origins;
                    _BaselineOriginIdentifiers = new HashSet<string>(origins.Select(o => o.Identifier));
                    _BaselineEndpoints = rows.Endpoints.Select(cfg => ProjectEndpoint(cfg, rows.Routes, rows.Mappings, rows.Rewrites)).ToList();
                    _BaselineEndpointIdentifiers = new HashSet<string>(_BaselineEndpoints.Select(e => e.Identifier));
                    _BaselineTcpEndpoints = rows.TcpEndpoints.Select(t => t.Clone()).ToList();
                    _BaselineTcpEndpointIdentifiers = new HashSet<string>(_BaselineTcpEndpoints.Select(t => t.Identifier), StringComparer.Ordinal);
                    _BaselineBlockedHeaders = new List<string>(rows.BlockedHeaders);

                    // ApplyConfigurationAsync logged and returned the new configuration's warnings already.
                    _LoggedDocumentationWarnings = new HashSet<string>(
                        OpenApiDocumentationValidator.ValidateRunning(_BaselineEndpoints, _Settings.OpenApi?.Schemas).Select(i => i.Code + ": " + i.Message),
                        StringComparer.Ordinal);

                    // The stored rows may project to the same signature as before; the baseline changed, so project again.
                    _LastSignature = null;
                }

                try
                {
                    Func<Task> afterCommit = AfterReplaceCommitted;
                    if (afterCommit != null) await afterCommit().ConfigureAwait(false);
                    await ReloadCoreAsync(CancellationToken.None).ConfigureAwait(false);
                    return null;
                }
                catch (Exception e)
                {
                    // Committed already: report, and let the next reload apply the rows (_LastSignature stays null).
                    lock (_ReloadLock) _LastSignature = null;
                    _Logging?.Warn(_Header + "configuration committed, but loading it into the running configuration failed (" + e.GetType().Name + ": " + e.Message + "); the next reload retries");
                    return e;
                }
            }
            finally
            {
                _ReloadGate.Release();
            }
        }

        private async Task<bool> ReloadCoreAsync(CancellationToken token)
        {
            // The runtime configuration needs every row, so each table is read page by page (1000 rows per query)
            // in creation order, which is the configuration order the gateway evaluates.
            List<OriginServerConfig> originConfigs = await LoadAllAsync<EnumerationQuery, OriginServerConfig>(_Client.OriginServers.EnumerateAsync, token).ConfigureAwait(false);
            List<ApiEndpointConfig> endpointConfigs = await LoadAllAsync<EnumerationQuery, ApiEndpointConfig>(_Client.ApiEndpoints.EnumerateAsync, token).ConfigureAwait(false);
            List<EndpointRoute> routes = await LoadAllAsync<RouteEnumerationQuery, EndpointRoute>(_Client.EndpointRoutes.EnumerateAsync, token).ConfigureAwait(false);
            List<EndpointOriginMapping> mappings = await LoadAllAsync<MappingEnumerationQuery, EndpointOriginMapping>(_Client.EndpointOriginMappings.EnumerateAsync, token).ConfigureAwait(false);
            List<UrlRewrite> rewrites = await LoadAllAsync<RewriteEnumerationQuery, UrlRewrite>(_Client.UrlRewrites.EnumerateAsync, token).ConfigureAwait(false);
            List<BlockedHeader> blockedHeaders = await LoadAllAsync<EnumerationQuery, BlockedHeader>(_Client.BlockedHeaders.EnumerateAsync, token).ConfigureAwait(false);

            List<TcpEndpointConfig> tcpConfigs = await LoadAllAsync<EnumerationQuery, TcpEndpointConfig>(_Client.TcpEndpoints.EnumerateAsync, token).ConfigureAwait(false);

            string signature = ComputeSignature(originConfigs, endpointConfigs, routes, mappings, rewrites, blockedHeaders)
                + TcpEndpointSignature(tcpConfigs);

            lock (_ReloadLock)
            {
                if (String.Equals(signature, _LastSignature, StringComparison.Ordinal)) return false;

                // Preserve existing runtime OriginServer instances (and their health state) by identifier.
                Dictionary<string, OriginServer> existingOrigins = new Dictionary<string, OriginServer>();
                if (_Settings.Origins != null)
                {
                    foreach (OriginServer o in _Settings.Origins)
                        if (o.Identifier != null) existingOrigins[o.Identifier] = o;
                }

                #region Origins

                List<OriginServer> newOrigins = new List<OriginServer>();

                // Baseline origins keep their exact instances.
                foreach (OriginServer baseline in _BaselineOrigins)
                    newOrigins.Add(baseline);

                // Database-only origins are projected and merged.
                foreach (OriginServerConfig cfg in originConfigs)
                {
                    if (cfg.Identifier == null || _BaselineOriginIdentifiers.Contains(cfg.Identifier)) continue;

                    OriginServer origin = existingOrigins.TryGetValue(cfg.Identifier, out OriginServer reuse)
                        ? reuse
                        : new OriginServer { Identifier = cfg.Identifier };

                    ApplyOriginConfig(origin, cfg);
                    newOrigins.Add(origin);
                }

                // Drain state (O3) is read from the database for every origin, settings-file origins included, so
                // a drain started through any instance sharing the database applies here on this reload.
                Dictionary<string, OriginServer> newById = new Dictionary<string, OriginServer>(StringComparer.Ordinal);
                foreach (OriginServer o in newOrigins)
                    if (o.Identifier != null) newById[o.Identifier] = o;
                foreach (OriginServerConfig cfg in originConfigs)
                {
                    if (cfg.Identifier == null || !newById.TryGetValue(cfg.Identifier, out OriginServer drainTarget)) continue;
                    if (drainTarget.ApplyDrain(cfg.Draining, cfg.Draining ? cfg.DrainStartedUtc : null, cfg.Draining ? cfg.DrainOptions : null))
                        LogDrainChange(_Logging, _Header, drainTarget, "configuration reload");
                }

                #endregion

                #region Endpoints

                List<ApiEndpoint> newEndpoints = new List<ApiEndpoint>();

                // Baseline endpoints keep their exact instances.
                foreach (ApiEndpoint baseline in _BaselineEndpoints)
                    newEndpoints.Add(baseline);

                // Database-only endpoints are projected from their config, routes, mappings, and rewrites.
                foreach (ApiEndpointConfig cfg in endpointConfigs)
                {
                    if (cfg.Identifier == null || _BaselineEndpointIdentifiers.Contains(cfg.Identifier)) continue;
                    newEndpoints.Add(ProjectEndpoint(cfg, routes, mappings, rewrites));
                }

                #endregion

                #region Blocked-Headers

                List<string> newBlockedHeaders = new List<string>(_BaselineBlockedHeaders);
                HashSet<string> seenHeaders = new HashSet<string>(_BaselineBlockedHeaders, StringComparer.OrdinalIgnoreCase);
                foreach (BlockedHeader header in blockedHeaders)
                {
                    if (String.IsNullOrEmpty(header.HeaderName)) continue;
                    if (seenHeaders.Add(header.HeaderName)) newBlockedHeaders.Add(header.HeaderName);
                }

                #endregion

                _Settings.Origins = newOrigins;
                _Settings.Endpoints = newEndpoints;
                _Settings.BlockedHeaders = newBlockedHeaders;
                List<TcpEndpoint> newTcpEndpoints = ProjectTcpEndpoints(tcpConfigs);
                _Settings.TcpEndpoints = newTcpEndpoints;
                _LastSignature = signature;

                // Invalid route and rewrite patterns never match; surface them once per configuration change.
                foreach (string invalid in RouteMatcher.FindInvalidPatterns(newEndpoints))
                    _Logging?.Warn(_Header + invalid);

                // Policy problems (invalid CIDRs, regexes, templates, pinning targets) are logged, not fatal:
                // an invalid entry is ignored at request time.
                foreach (string problem in FindPolicyProblems(newEndpoints, newOrigins))
                    _Logging?.Warn(_Header + problem);

                LogDocumentationWarnings(newEndpoints);

                _Logging?.Debug(_Header + "reloaded configuration: "
                    + newOrigins.Count + " origin(s), "
                    + newEndpoints.Count + " endpoint(s), "
                    + newBlockedHeaders.Count + " blocked header(s), "
                    + newTcpEndpoints.Count + " TCP endpoint(s)");
            }

            ConfigurationChanged?.Invoke();
            HealthCheckService?.SyncOrigins();
            return true;
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            if (_IsDisposed) return;

            try { _TokenSource.Cancel(); } catch { }
            try { _TokenSource.Dispose(); } catch { }

            _MonitorTask = null;
            _Settings = null;
            _Client = null;
            _Logging = null;
            _IsDisposed = true;

            GC.SuppressFinalize(this);
        }

        #endregion

        #region Private-Methods

        private static async Task<List<T>> LoadAllAsync<TQuery, T>(
            Func<TQuery, CancellationToken, Task<EnumerationResult<T>>> fetch,
            CancellationToken token) where TQuery : EnumerationQuery, new()
        {
            List<T> items = new List<T>();
            await foreach (T item in EnumerationPager.WalkAsync(fetch, EnumerationPager.CreationOrder<TQuery>(), token).ConfigureAwait(false))
                items.Add(item);
            return items;
        }

        private async Task MonitorLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_PollIntervalMs, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) break;
                    await ReloadAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception e)
                {
                    _Logging?.Warn(_Header + "error during configuration reload: " + e.Message);
                }
            }
        }

        /// <summary>
        /// Validate the policies of every endpoint and origin.
        /// </summary>
        /// <param name="endpoints">Endpoints; may be null.</param>
        /// <param name="origins">Origins; may be null.</param>
        /// <returns>Problems, each prefixed with the endpoint or origin identifier.</returns>
        public static List<string> FindPolicyProblems(IEnumerable<ApiEndpoint> endpoints, IEnumerable<OriginServer> origins)
        {
            List<string> problems = new List<string>();
            if (endpoints != null)
            {
                foreach (ApiEndpoint ep in endpoints)
                {
                    if (ep == null) continue;
                    IEnumerable<string> bound = (ep.OriginBindings != null && ep.OriginBindings.Count > 0)
                        ? ep.OriginBindings.Select(b => b.Identifier)
                        : (ep.OriginServers ?? new List<string>());
                    foreach (string error in PolicyValidator.ValidateEndpoint(ep, bound))
                        problems.Add("endpoint '" + ep.Identifier + "': " + error);
                    foreach (string error in PolicyValidator.ValidateLearnedRefreshInterval(ep.Affinity))
                        problems.Add("endpoint '" + ep.Identifier + "': " + PolicyValidator.InvalidLearnedRefreshIntervalCode + ": " + error + " The time-to-live is restarted on every request meanwhile.");
                }
            }
            if (origins != null)
            {
                foreach (OriginServer origin in origins)
                {
                    if (origin == null) continue;
                    foreach (string error in PolicyValidator.ValidateOrigin(origin, origin.Ssl, origin.Type))
                        problems.Add("origin '" + origin.Identifier + "': " + error);
                }
            }

            // Origin Type, HealthFrom, and Labels, checked across origins and the HTTP endpoints that use them.
            Dictionary<string, List<string>> endpointOrigins = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (endpoints != null)
            {
                foreach (ApiEndpoint ep in endpoints)
                {
                    if (ep == null || String.IsNullOrEmpty(ep.Identifier)) continue;
                    endpointOrigins[ep.Identifier] = (ep.OriginBindings != null && ep.OriginBindings.Count > 0)
                        ? ep.OriginBindings.Select(b => b.Identifier).ToList()
                        : (ep.OriginServers ?? new List<string>());
                }
            }
            problems.AddRange(OriginValidator.FindProblems(origins, endpointOrigins));
            return problems;
        }

        /// <summary>
        /// Log the start or end of an origin's drain at Info severity, once per change.
        /// </summary>
        /// <param name="logging">Logging module; null logs nothing.</param>
        /// <param name="header">Log line prefix. Cannot be null.</param>
        /// <param name="origin">The origin whose drain flag just changed. Cannot be null.</param>
        /// <param name="cause">What changed it (for example "management API"). Cannot be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when origin is null.</exception>
        public static void LogDrainChange(LoggingModule logging, string header, OriginServer origin, string cause)
        {
            ArgumentNullException.ThrowIfNull(origin);
            if (logging == null) return;
            if (origin.Draining)
                logging.Info(header + "origin " + origin.Identifier + " is draining (started " + origin.DrainStartedUtc?.ToString("o") + ", " + cause + "); "
                    + origin.InFlightRequests + " request(s) in flight");
            else
                logging.Info(header + "origin " + origin.Identifier + " drain ended (" + cause + "); it takes new requests again");
        }

        // 7.4.1: log each OpenAPI documentation warning when it first appears, not at every configuration change while it
        // stays true.
        private void LogDocumentationWarnings(List<ApiEndpoint> endpoints)
        {
            HashSet<string> current = new HashSet<string>(StringComparer.Ordinal);
            foreach (ConfigurationIssue issue in OpenApiDocumentationValidator.ValidateRunning(endpoints, _Settings.OpenApi?.Schemas))
            {
                string line = issue.Code + ": " + issue.Message;
                if (current.Add(line) && !_LoggedDocumentationWarnings.Contains(line)) _Logging?.Warn(_Header + line);
            }
            _LoggedDocumentationWarnings = current;
        }

        private static void ApplyOriginConfig(OriginServer origin, OriginServerConfig cfg)
        {
            origin.Name = cfg.Name;
            origin.Hostname = cfg.Hostname;
            origin.Port = cfg.Port;
            origin.Ssl = cfg.Ssl;
            origin.Type = cfg.Type;
            origin.HealthFrom = cfg.HealthFrom;
            origin.Labels = cfg.Labels;
            origin.HealthCheckIntervalMs = cfg.HealthCheckIntervalMs;
            origin.HealthCheckMethod = Enum.TryParse(cfg.HealthCheckMethod, true, out HttpMethod method) ? method : HttpMethod.GET;
            origin.HealthCheckUrl = cfg.HealthCheckUrl;
            origin.UnhealthyThreshold = cfg.UnhealthyThreshold;
            origin.HealthyThreshold = cfg.HealthyThreshold;
            origin.MaxParallelRequests = cfg.MaxParallelRequests;
            origin.RateLimitRequestsThreshold = cfg.RateLimitRequestsThreshold;
            origin.SlowStartMs = cfg.SlowStartMs;
            origin.MaxFailures = cfg.MaxFailures;
            origin.EjectionDurationMs = cfg.EjectionDurationMs;
            origin.MaxEjectionDurationMs = cfg.MaxEjectionDurationMs;
            origin.EjectionBackoffWindowMs = cfg.EjectionBackoffWindowMs;
            origin.LogRequest = cfg.LogRequest;
            origin.LogRequestBody = cfg.LogRequestBody;
            origin.LogResponse = cfg.LogResponse;
            origin.LogResponseBody = cfg.LogResponseBody;
            origin.CaptureRequestBody = cfg.CaptureRequestBody;
            origin.CaptureResponseBody = cfg.CaptureResponseBody;
            origin.CaptureRequestHeaders = cfg.CaptureRequestHeaders;
            origin.CaptureResponseHeaders = cfg.CaptureResponseHeaders;
            origin.MaxCaptureRequestBodySize = cfg.MaxCaptureRequestBodySize;
            origin.MaxCaptureResponseBodySize = cfg.MaxCaptureResponseBodySize;
            PolicyCloner.CopyOriginPolicies(cfg, origin);
        }

        private static ApiEndpoint ProjectEndpoint(
            ApiEndpointConfig cfg,
            List<EndpointRoute> routes,
            List<EndpointOriginMapping> mappings,
            List<UrlRewrite> rewrites)
        {
            ApiEndpoint ep = new ApiEndpoint
            {
                Identifier = cfg.Identifier,
                Name = cfg.Name,
                TimeoutMs = cfg.TimeoutMs,
                LoadBalancing = Enum.TryParse(cfg.LoadBalancingMode, true, out LoadBalancingMode lb) ? lb : LoadBalancingMode.RoundRobin,
                IncludeAuthContextHeader = cfg.IncludeAuthContextHeader,
                BlockHttp10 = cfg.BlockHttp10,
                LogRequestFull = cfg.LogRequestFull,
                LogRequestBody = cfg.LogRequestBody,
                LogResponseBody = cfg.LogResponseBody,
                MaxRequestBodySize = cfg.MaxRequestBodySize,
                UseGlobalBlockedHeaders = cfg.UseGlobalBlockedHeaders,
                CaptureRequestBody = cfg.CaptureRequestBody,
                CaptureResponseBody = cfg.CaptureResponseBody,
                CaptureRequestHeaders = cfg.CaptureRequestHeaders,
                CaptureResponseHeaders = cfg.CaptureResponseHeaders,
                MaxCaptureRequestBodySize = cfg.MaxCaptureRequestBodySize,
                MaxCaptureResponseBodySize = cfg.MaxCaptureResponseBodySize,
                StickySessionEnabled = cfg.StickySessionEnabled,
                StickySessionHeader = cfg.StickySessionHeader,
                MaxRetries = cfg.MaxRetries,
                RetryOn5xx = cfg.RetryOn5xx
            };

            if (!String.IsNullOrEmpty(cfg.AuthContextHeader)) ep.AuthContextHeader = cfg.AuthContextHeader;
            ep.PreserveHost = cfg.PreserveHost;
            ep.PreservePathDotSegments = cfg.PreservePathDotSegments;
            PolicyCloner.CopyEndpointPolicies(cfg, ep);
            ep.Listeners = new List<string>(cfg.Listeners);

            // Routes -> Unauthenticated/Authenticated parameterized URLs (method -> list of URL patterns).
            foreach (EndpointRoute route in routes
                .Where(r => r.EndpointIdentifier == cfg.Identifier)
                .OrderBy(r => r.SortOrder))
            {
                ApiEndpointGroup group = route.RequiresAuthentication ? ep.Authenticated : ep.Unauthenticated;
                if (!group.ParameterizedUrls.TryGetValue(route.HttpMethod, out List<string> urls))
                {
                    urls = new List<string>();
                    group.ParameterizedUrls[route.HttpMethod] = urls;
                }
                if (!urls.Contains(route.UrlPattern)) urls.Add(route.UrlPattern);
            }

            // URL rewrites -> method -> (source -> target).
            foreach (UrlRewrite rewrite in rewrites
                .Where(r => r.EndpointIdentifier == cfg.Identifier)
                .OrderBy(r => r.SortOrder))
            {
                if (!ep.RewriteUrls.TryGetValue(rewrite.HttpMethod, out Dictionary<string, string> map))
                {
                    map = new Dictionary<string, string>();
                    ep.RewriteUrls[rewrite.HttpMethod] = map;
                }
                map[rewrite.SourcePattern] = rewrite.TargetPattern;
            }

            // Origin mappings -> per-endpoint origin bindings (weight, priority, canary) ordered by sort
            // order, plus the flat identifier list kept in sync for callers that only need identifiers.
            List<EndpointOriginMapping> endpointMappings = mappings
                .Where(m => m.EndpointIdentifier == cfg.Identifier && !String.IsNullOrEmpty(m.OriginIdentifier))
                .OrderBy(m => m.SortOrder)
                .ToList();

            List<OriginBinding> bindings = new List<OriginBinding>();
            foreach (EndpointOriginMapping mapping in endpointMappings)
            {
                bindings.Add(new OriginBinding(mapping.OriginIdentifier)
                {
                    Weight = mapping.Weight,
                    Priority = mapping.Priority,
                    CanaryHeader = mapping.CanaryHeader,
                    CanaryValue = mapping.CanaryValue
                });
            }

            ep.OriginBindings = bindings;
            ep.OriginServers = bindings.Select(b => b.Identifier).ToList();

            return ep;
        }

        // Every TcpEndpoint field is in TcpEndpoint.Signature(), so a change to any of them (IP filter entries included)
        // is a configuration change.
        private static string TcpEndpointSignature(List<TcpEndpointConfig> tcpConfigs)
        {
            StringBuilder sb = new StringBuilder();
            foreach (TcpEndpointConfig t in tcpConfigs.OrderBy(x => x.Identifier, StringComparer.Ordinal))
                sb.Append("T|").Append(t.Signature()).Append(';');
            return sb.ToString();
        }

        // Settings-file TCP endpoints first (they win over a database row with the same identifier), then database rows.
        // Each is a new copy, so a connection's snapshot never changes under it.
        private List<TcpEndpoint> ProjectTcpEndpoints(List<TcpEndpointConfig> tcpConfigs)
        {
            List<TcpEndpoint> result = new List<TcpEndpoint>(_BaselineTcpEndpoints);
            foreach (TcpEndpointConfig cfg in tcpConfigs)
            {
                if (String.IsNullOrEmpty(cfg.Identifier) || _BaselineTcpEndpointIdentifiers.Contains(cfg.Identifier)) continue;
                result.Add(cfg.Clone());
            }
            return result;
        }

        private static string ComputeSignature(
            List<OriginServerConfig> origins,
            List<ApiEndpointConfig> endpoints,
            List<EndpointRoute> routes,
            List<EndpointOriginMapping> mappings,
            List<UrlRewrite> rewrites,
            List<BlockedHeader> blockedHeaders)
        {
            StringBuilder sb = new StringBuilder();

            foreach (OriginServerConfig o in origins.OrderBy(x => x.Identifier, StringComparer.Ordinal))
            {
                sb.Append("O|").Append(o.Identifier).Append('|').Append(o.Name).Append('|')
                    .Append(o.Hostname).Append('|').Append(o.Port).Append('|').Append(o.Ssl).Append('|')
                    .Append(o.HealthCheckMethod).Append('|').Append(o.HealthCheckUrl).Append('|')
                    .Append(o.HealthCheckIntervalMs).Append('|').Append(o.HealthyThreshold).Append('|')
                    .Append(o.UnhealthyThreshold).Append('|').Append(o.MaxParallelRequests).Append('|')
                    .Append(o.RateLimitRequestsThreshold).Append('|').Append(o.SlowStartMs).Append('|')
                    .Append(o.MaxFailures).Append('|').Append(o.EjectionDurationMs).Append('|')
                    .Append(o.MaxEjectionDurationMs).Append('|').Append(o.EjectionBackoffWindowMs).Append('|')
                    .Append(o.LogRequest).Append('|').Append(o.LogRequestBody).Append('|')
                    .Append(o.LogResponse).Append('|').Append(o.LogResponseBody).Append('|')
                    .Append(o.CaptureRequestBody).Append('|').Append(o.CaptureResponseBody).Append('|')
                    .Append(o.CaptureRequestHeaders).Append('|').Append(o.CaptureResponseHeaders).Append('|')
                    .Append(o.MaxCaptureRequestBodySize).Append('|').Append(o.MaxCaptureResponseBodySize).Append('|')
                    .Append(o.Type).Append('|').Append(o.HealthFrom).Append('|')
                    .Append(o.Draining).Append('|').Append(o.DrainStartedUtc?.ToUniversalTime().Ticks).Append('|')
                    .Append(o.DrainOptions?.DeadlineMs).Append('|').Append(o.DrainOptions?.CloseWebSockets).Append('|').Append(o.DrainOptions?.WebSocketCloseCode).Append('|')
                    .Append(String.Join(",", o.Labels.OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => l.Key + "=" + l.Value))).Append('|')
                    .Append(PolicyCloner.OriginSignature(o)).Append(';');
            }

            foreach (ApiEndpointConfig e in endpoints.OrderBy(x => x.Identifier, StringComparer.Ordinal))
            {
                sb.Append("E|").Append(e.Identifier).Append('|').Append(e.Name).Append('|')
                    .Append(e.LoadBalancingMode).Append('|').Append(e.TimeoutMs).Append('|')
                    .Append(e.BlockHttp10).Append('|').Append(e.MaxRequestBodySize).Append('|')
                    .Append(e.IncludeAuthContextHeader).Append('|').Append(e.AuthContextHeader).Append('|')
                    .Append(e.UseGlobalBlockedHeaders).Append('|').Append(e.StickySessionEnabled).Append('|')
                    .Append(e.StickySessionHeader).Append('|').Append(e.MaxRetries).Append('|')
                    .Append(e.RetryOn5xx).Append('|')
                    .Append(e.LogRequestFull).Append('|').Append(e.LogRequestBody).Append('|').Append(e.LogResponseBody).Append('|')
                    .Append(e.CaptureRequestBody).Append('|').Append(e.CaptureResponseBody).Append('|')
                    .Append(e.CaptureRequestHeaders).Append('|').Append(e.CaptureResponseHeaders).Append('|')
                    .Append(e.MaxCaptureRequestBodySize).Append('|').Append(e.MaxCaptureResponseBodySize).Append('|')
                    .Append(e.PreserveHost).Append('|')
                    .Append(e.PreservePathDotSegments).Append('|')
                    .Append(String.Join(",", e.Listeners)).Append('|')
                    .Append(PolicyCloner.EndpointSignature(e)).Append(';');
            }

            foreach (EndpointRoute r in routes
                .OrderBy(x => x.EndpointIdentifier, StringComparer.Ordinal).ThenBy(x => x.Id))
            {
                sb.Append("R|").Append(r.EndpointIdentifier).Append('|').Append(r.HttpMethod).Append('|')
                    .Append(r.UrlPattern).Append('|').Append(r.RequiresAuthentication).Append('|')
                    .Append(r.SortOrder).Append(';');
            }

            foreach (EndpointOriginMapping m in mappings
                .OrderBy(x => x.EndpointIdentifier, StringComparer.Ordinal).ThenBy(x => x.SortOrder).ThenBy(x => x.OriginIdentifier, StringComparer.Ordinal))
            {
                sb.Append("M|").Append(m.EndpointIdentifier).Append('|').Append(m.OriginIdentifier).Append('|')
                    .Append(m.SortOrder).Append('|').Append(m.Weight).Append('|').Append(m.Priority).Append('|')
                    .Append(m.CanaryHeader).Append('|').Append(m.CanaryValue).Append(';');
            }

            foreach (UrlRewrite w in rewrites
                .OrderBy(x => x.EndpointIdentifier, StringComparer.Ordinal).ThenBy(x => x.Id))
            {
                sb.Append("W|").Append(w.EndpointIdentifier).Append('|').Append(w.HttpMethod).Append('|')
                    .Append(w.SourcePattern).Append('|').Append(w.TargetPattern).Append('|').Append(w.SortOrder).Append(';');
            }

            foreach (BlockedHeader h in blockedHeaders.OrderBy(x => x.HeaderName, StringComparer.Ordinal))
            {
                sb.Append("H|").Append(h.HeaderName).Append(';');
            }

            return sb.ToString();
        }

        #endregion
    }
}
