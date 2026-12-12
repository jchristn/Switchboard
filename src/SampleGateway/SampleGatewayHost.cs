namespace SampleGateway
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Builds, starts, and stops the sample's embedded Switchboard: settings and configuration in code, an in-memory
    /// store, no management API, no default administrator, no settings file, and every hook assigned before the
    /// first byte can arrive. The origins it routes to are started by the caller. Not thread safe: call
    /// <see cref="StartAsync"/>, <see cref="StopAsync"/>, and <see cref="Dispose"/> from one thread.
    /// </summary>
    public sealed class SampleGatewayHost : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Identifier of the HTTP endpoint every tenant route belongs to.
        /// </summary>
        public const string ApiEndpointId = "tenant-api";

        /// <summary>
        /// Identifier of the HTTP origin.
        /// </summary>
        public const string ApiOriginId = "api-origin";

        /// <summary>
        /// Identifier of the TCP origin.
        /// </summary>
        public const string TcpOriginId = "echo-origin";

        /// <summary>
        /// The running daemon; null before <see cref="StartAsync"/>.
        /// </summary>
        public SwitchboardDaemon? Daemon => _Daemon;

        /// <summary>
        /// Per-tenant usage, written by the completion callbacks. Never null.
        /// </summary>
        public UsageMeter Usage { get; } = new UsageMeter();

        /// <summary>
        /// The options the host was built with. Never null.
        /// </summary>
        public SampleGatewayOptions Options { get; }

        #endregion

        #region Private-Members

        private readonly AdminRoutes _Admin;
        private readonly TenantGate _Gate;
        private SwitchboardDaemon? _Daemon = null;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Nothing is built or bound until <see cref="StartAsync"/>.
        /// </summary>
        /// <param name="options">Ports and output; null uses the defaults.</param>
        public SampleGatewayHost(SampleGatewayOptions? options = null)
        {
            Options = options ?? new SampleGatewayOptions();
            _Admin = new AdminRoutes(Usage);
            _Gate = new TenantGate();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the daemon, assign the hooks, apply the configuration, and start listening.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that completes when every listener accepts.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the host was already started.</exception>
        /// <exception cref="ObjectDisposedException">Thrown after <see cref="Dispose"/>.</exception>
        /// <exception cref="SwitchboardConfigurationException">Thrown when the configuration is invalid (nothing is applied).</exception>
        public async Task StartAsync(CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            if (_Daemon != null) throw new InvalidOperationException("The sample gateway is already started.");

            // guide:begin lifecycle
            SwitchboardHostOptions hostOptions = new SwitchboardHostOptions
            {
                AutoStart = false,          // build now, listen at StartAsync
                SeedDefaultAdmin = false,   // no admin/password user, no sbadmin token
                SettingsFilePath = null,    // never read or write sb.json
                SharedStateStore = Options.SharedStateStore   // null: the store named by SharedState.Store
            };

            SwitchboardDaemon daemon = new SwitchboardDaemon(BuildSettings(), hostOptions);
            _Daemon = daemon;
            _Admin.Daemon = daemon;

            daemon.Callbacks = BuildCallbacks();   // every hook in place before the first byte

            List<ConfigurationIssue> warnings = await daemon.ApplyConfigurationAsync(BuildConfiguration(), token).ConfigureAwait(false);
            foreach (ConfigurationIssue warning in warnings) Options.Output?.Invoke("configuration warning " + warning.Code + ": " + warning.Message);

            await daemon.StartAsync(token).ConfigureAwait(false);
            // guide:end lifecycle
        }

        /// <summary>
        /// Wait until every origin passed a health check.
        /// </summary>
        /// <param name="timeout">Longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when every origin is healthy; false after the timeout.</returns>
        /// <exception cref="InvalidOperationException">Thrown before <see cref="StartAsync"/>.</exception>
        public async Task<bool> WaitForHealthyOriginsAsync(TimeSpan timeout, CancellationToken token = default)
        {
            SwitchboardDaemon daemon = _Daemon ?? throw new InvalidOperationException("Start the sample gateway first.");
            DateTime deadline = DateTime.UtcNow + timeout;

            while (DateTime.UtcNow < deadline)
            {
                List<OriginStatus> origins = daemon.Origins.List();
                if (origins.Count > 0 && origins.All(o => o.Health.IsHealthy)) return true;
                await Task.Delay(100, token).ConfigureAwait(false);
            }

            return false;
        }

        /// <summary>
        /// Stop gracefully: readiness 503, the grace period, the drain, then the last completion summaries.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that completes when the daemon has stopped.</returns>
        public async Task StopAsync(CancellationToken token = default)
        {
            if (_Daemon != null) await _Daemon.StopAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Dispose the daemon (stopping it first when it is still running). Idempotent.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Admin.Daemon = null;
            _Daemon?.Dispose();
        }

        #endregion

        #region Private-Methods

        // guide:begin settings
        private SwitchboardSettings BuildSettings()
        {
            SwitchboardSettings settings = new SwitchboardSettings();

            settings.Listeners.Http.Add(new HttpListenerSettings("gateway", "127.0.0.1", Options.GatewayHttpPort));
            settings.Listeners.Tcp.Add(new TcpListenerSettings { Id = "gateway-tcp", IpAddress = "127.0.0.1", Port = Options.GatewayTcpPort });

            settings.Database.Type = DatabaseTypeEnum.Sqlite;
            settings.Database.Filename = DatabaseSettings.InMemoryFilename;   // private to this daemon, gone when it is disposed

            settings.Management.Enable = false;          // AdminRoutes serves what this host needs
            settings.RequestHistory.Enable = false;      // the completion callbacks keep the usage records
            settings.TcpSessionHistory.Enable = false;
            settings.ManagementHistory.Enable = false;
            settings.Analytics.Enable = false;

            settings.Logging.ConsoleLogging = Options.ConsoleLogging;
            settings.Logging.MinimumSeverity = 2;        // warnings and up
            settings.Logging.LogDirectory = "";
            settings.Logging.LogFilename = "";           // no log file: nothing is written to disk
            return settings;
        }
        // guide:end settings

        // guide:begin configuration
        private SwitchboardConfiguration BuildConfiguration()
        {
            ApiEndpoint api = new ApiEndpoint
            {
                Identifier = ApiEndpointId,
                Name = "Tenant API",
                OriginServers = new List<string> { ApiOriginId },
                Unauthenticated = new ApiEndpointGroup
                {
                    ParameterizedUrls = new Dictionary<string, List<string>>
                    {
                        { "GET", new List<string> { "/v1/projects/{project}", "/v1/projects/{project}/events", "/v1/projects/{project}/feed", "/v1/projects/{project}/socket" } },
                        { "POST", new List<string> { "/v1/search" } },
                        { "PUT", new List<string> { "/v1/projects/{project}/blobs/{name}" } }
                    }
                }
            };

            api.Hooks.DecisionHandler = TenantGate.HandlerKey;
            api.Hooks.DecisionBodyLimitBytes = 64 * 1024;   // read JSON bodies up to 64 KiB for the hook...
            api.Hooks.DecisionBodyRoutes = new Dictionary<string, List<string>> { { "POST", new List<string> { "/v1/search" } } };   // ...on this route only
            api.Hooks.RequestBodyFilter = true;   // the decision may ask for BlobDigestFilter...
            api.Hooks.RequestBodyFilterRoutes = new Dictionary<string, List<string>> { { "PUT", new List<string> { "/v1/projects/{project}/blobs/{name}" } } };   // ...on uploads only
            api.Hooks.WebSocketInterceptor = ProjectSocketInterceptorFactory.Key;
            api.Hooks.WebSocketMaxMessageBytes = 64 * 1024;

            TcpEndpoint tcp = new TcpEndpoint
            {
                Identifier = "tenant-tcp",
                Name = "Tenant TCP",
                Listener = "gateway-tcp",
                OriginServers = new List<string> { TcpOriginId },
                Handler = PasswordGateFactory.Key
            };

            return new SwitchboardConfiguration
            {
                Origins = new List<OriginServer>
                {
                    Origin(ApiOriginId, OriginTypeEnum.Http, Options.OriginHttpPort),
                    Origin(TcpOriginId, OriginTypeEnum.Tcp, Options.OriginTcpPort)
                },
                Endpoints = new List<ApiEndpoint> { api },
                TcpEndpoints = new List<TcpEndpoint> { tcp }
            };
        }
        // guide:end configuration

        // guide:begin callbacks
        private SwitchboardCallbacks BuildCallbacks()
        {
            SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
            callbacks.HookTimeoutMs = 5000;
            callbacks.DecisionHandlers[TenantGate.HandlerKey] = _Gate.DecideAsync;
            callbacks.ResponseTransforms[TenantGate.HandlerKey] = TenantResponseTransforms.TransformResponseAsync;
            callbacks.EventTransforms[TenantGate.HandlerKey] = TenantResponseTransforms.TransformEventAsync;
            callbacks.ChunkTransforms[TenantGate.HandlerKey] = TenantResponseTransforms.TransformChunkAsync;
            callbacks.RequestBodyFilters[TenantGate.HandlerKey] = BlobDigestFilter.Create;
            callbacks.DecideRequest = _Admin.HandleAsync;   // no key: requests that match no endpoint...
            callbacks.DecideUnmatchedRequests = true;       // ...are handed to it, and AdminRoutes answers /admin/...
            callbacks.WebSocketInterceptors[ProjectSocketInterceptorFactory.Key] = new ProjectSocketInterceptorFactory();
            callbacks.TcpSessionHandlers[PasswordGateFactory.Key] = new PasswordGateFactory();
            callbacks.RequestCompleted = Usage.OnRequestCompleted;
            callbacks.TcpSessionCompleted = Usage.OnTcpSessionCompleted;
            return callbacks;
        }
        // guide:end callbacks

        private static OriginServer Origin(string identifier, OriginTypeEnum type, int port)
        {
            return new OriginServer
            {
                Identifier = identifier,
                Name = identifier,
                Type = type,
                Hostname = "127.0.0.1",
                Port = port,
                HealthCheckUrl = "/health",
                HealthCheckIntervalMs = 1000,
                HealthyThreshold = 1,
                UnhealthyThreshold = 2
            };
        }

        #endregion
    }
}
