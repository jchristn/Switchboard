#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using SerializationHelper;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;
    using WatsonWebserver.Core.Settings;
    using Switchboard.Core.Client;
    using Switchboard.Core.Client.Interfaces;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;
    using SwitchboardApiErrorResponse = Switchboard.Core.ApiErrorResponse;

    /// <summary>
    /// Management API service.
    /// Provides REST endpoints for managing Switchboard configuration.
    /// </summary>
    public partial class ManagementService : IDisposable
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
        /// Analytics recorder for the named counters this service counts (ANALYTICS.md, Counters); null counts nothing.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder? AnalyticsRecorder { get; set; } = null;

        /// <summary>
        /// Action invoked to trigger a process restart. Overridable so tests can substitute a no-op
        /// in place of the real <see cref="Environment.Exit(int)"/> call.
        /// Never null.
        /// </summary>
        public Action RestartAction
        {
            get => _RestartAction;
            set => _RestartAction = value ?? throw new ArgumentNullException(nameof(RestartAction));
        }

        /// <summary>
        /// The most entries returned in each of the <c>errors</c> and <c>warnings</c> lists of <c>POST /config/validate</c>
        /// (1000, the largest page size, <see cref="EnumerationQuery.MaximumMaxResults"/>). The response's
        /// <c>errorCount</c> and <c>warningCount</c> are the full counts and <c>truncated</c> is true when either list was cut.
        /// </summary>
        public const int MaxValidationIssues = EnumerationQuery.MaximumMaxResults;

        /// <summary>
        /// The most origin identifiers listed in one <c>DuplicateOriginAddress</c> warning of <c>POST /config/validate</c>;
        /// its <c>originCount</c> field is the full count.
        /// </summary>
        public const int MaxValidationIssueOrigins = 100;

        #endregion

        #region Private-Members

        private readonly ManagementSettings _Settings;
        private readonly SwitchboardClient _Client;
        private SwitchboardOrigins? _Origins = null;
        private LoggingModule _Logging;
        private readonly SwitchboardSettings? _SwitchboardSettings;
        private readonly string? _SettingsFilePath;
        private readonly Serializer _Serializer = CreateSerializer();
        private readonly string _Header = "[ManagementService] ";
        private bool _Disposed = false;
        private string? _CachedOpenApiDocument = null;
        private string _ManagementDocumentPath = "/openapi.json";
        private string? _CachedSwaggerHtml = null;
        private string _ServerUrl = "";

        private const string MaskValue = "********";

        /// <summary>
        /// Settings update error: an HTTP listener's certificate password is the mask, but no stored listener with that
        /// <c>Id</c> has a password to keep.
        /// </summary>
        private const string CodeListenerPasswordUnknown = "ListenerPasswordUnknown";

        /// <summary>
        /// Configuration paths that only take effect after a full process restart.
        /// </summary>
        private static readonly string[] _RestartRequiredSettings = new string[]
        {
            "Webserver.Hostname",
            "Webserver.Port",
            "Webserver.Ssl",
            "Management.Hostname",
            "Management.Port",
            "Management.Ssl",
            "Listeners",
            "Database.Type",
            "Database.Filename",
            "Database.Hostname",
            "Database.Port",
            "Database.DatabaseName",
            "Database.Username",
            "Database.Password",
            "Database.Ssl",
            "Database.TrustServerCertificate",
            "Management.Enable",
            "Management.BasePath",
            "Management.SecretEncryptionKey",
            "OpenApi.Enable",
            "OpenApi.DocumentPath",
            "OpenApi.EnableSwaggerUi",
            "OpenApi.SwaggerUiPath",
            "Telemetry.Enable",
            "Telemetry.ServiceName",
            "Telemetry.Metrics.Enable",
            "Telemetry.Metrics.ExportIntervalMs",
            "Telemetry.Metrics.Prometheus.Enable",
            "Telemetry.Metrics.Prometheus.Path",
            "Telemetry.Traces.Enable",
            "Telemetry.Traces.SamplingRatio",
            "Telemetry.Logs.Enable",
            "Telemetry.Logs.MinimumSeverity",
            "Telemetry.Otlp.Endpoint",
            "Telemetry.Otlp.Protocol",
            "Telemetry.Otlp.TimeoutMs",
            "Telemetry.Otlp.Headers",
            "ResponseCache",
            "Acme",
            "Certificates",
            "SharedState",
            "HookBuffers",
            "Analytics.InstanceId",
            "Analytics.RecorderStripes"
        };

        /// <summary>
        /// Configuration paths that hot-swap live without a process restart.
        /// </summary>
        private static readonly string[] _RuntimeEditableSettings = new string[]
        {
            "Logging.MinimumSeverity",
            "Logging.ConsoleLogging",
            "Logging.EnableColors",
            "RequestHistory.Enable",
            "RequestHistory.CaptureRequestBody",
            "RequestHistory.CaptureResponseBody",
            "RequestHistory.CaptureRequestHeaders",
            "RequestHistory.CaptureResponseHeaders",
            "RequestHistory.Redaction",
            "ManagementHistory.Enable",
            "ManagementHistory.RetentionDays",
            "ManagementHistory.ExcludePaths",
            "ManagementHistory.CaptureWriteRequestBodies",
            "ManagementHistory.MaxRequestBodySize",
            "TcpSessionHistory.Enable",
            "TcpSessionHistory.RetentionDays",
            "Analytics.Enable",
            "Analytics.FlushIntervalSeconds",
            "Analytics.SampleIntervalSeconds",
            "Analytics.MinuteRetentionHours",
            "Analytics.QuarterHourRetentionDays",
            "Analytics.HourRetentionDays",
            "Analytics.SixHourRetentionDays",
            "Analytics.MaxSeries",
            "Analytics.ExcludePaths",
            "Analytics.SlowRequestThresholdMs",
            "Analytics.SlowRequestMaxPerMinute",
            "Analytics.SlowRequestRetentionDays",
            "Analytics.CaptureClients",
            "Analytics.LargeBodyThresholdBytes",
            "BlockedHeaders",
            "Management.AdminToken",
            "Management.RequireAuthentication",
            "Management.SessionLifetimeMinutes",
            "Telemetry.Traces.PropagateToOrigin",
            "Telemetry.Metrics.Prometheus.RequireAuthentication",
            "Telemetry.GrafanaUrl",
            "Forwarding",
            "Cors",
            "ErrorResponses",
            "AffinityCookieSecret",
            "Shutdown"
        };

        private Action _RestartAction = () => Environment.Exit(0);

        /// <summary>
        /// Invoked after a credential or user is created, updated, regenerated, or deleted, so caches of credential
        /// lookups (for example the gateway's API key cache) can be cleared. May be null.
        /// </summary>
        public Action? CredentialsChanged { get; set; } = null;

        /// <summary>
        /// Returns the callbacks the running process has assigned (<c>SwitchboardDaemon.Callbacks</c>), so
        /// <c>POST /config/validate</c> can report hook keys it cannot resolve (<c>HookHandlerNotRegistered</c>). Set by the
        /// daemon. Null reports every named hook key as unresolved.
        /// </summary>
        public Func<SwitchboardCallbacks?>? CallbacksSource { get; set; } = null;

        /// <summary>
        /// Called after <c>PUT /settings</c> applied new settings (7.1.0). The daemon uses it to start the background loops
        /// a setting switched on (analytics flush and sampling, TCP session and management history writers). May be null;
        /// it must not throw.
        /// </summary>
        public Action? SettingsApplied { get; set; } = null;

        /// <summary>
        /// Origin status and drain, shared by the drain routes and in-process callers (7.1.0). The daemon assigns its
        /// <see cref="SwitchboardDaemon.Origins"/>; by default the service builds its own from its client and settings on
        /// first use. Assigning null restores the default.
        /// </summary>
        public SwitchboardOrigins Origins
        {
            get
            {
                SwitchboardOrigins? origins = _Origins;
                if (origins != null) return origins;
                origins = new SwitchboardOrigins(_SwitchboardSettings, _Client, () => _Logging);
                return Interlocked.CompareExchange(ref _Origins, origins, null) ?? origins;
            }
            set => _Origins = value;
        }

        /// <summary>
        /// Tells whether an endpoint identifier names an endpoint from this instance's settings file. Set by the daemon
        /// (<see cref="ConfigurationReloadService.IsSettingsFileEndpoint"/>). Such endpoints are reported with
        /// <see cref="ApiEndpointConfig.Source"/> <see cref="ConfigurationSourceEnum.SettingsFile"/>, and updating or
        /// deleting them is refused with 409 <see cref="ApiErrorEnum.SettingsFileEndpoint"/>. When null, every endpoint is
        /// treated as a database endpoint.
        /// </summary>
        public Func<string, bool>? IsSettingsFileEndpoint { get; set; } = null;

        /// <summary>
        /// Tells whether an origin identifier names an origin from this instance's settings file. Set by the daemon
        /// (<see cref="ConfigurationReloadService.IsSettingsFileOrigin"/>). Such origins are reported with
        /// <see cref="OriginServerConfig.Source"/> <see cref="ConfigurationSourceEnum.SettingsFile"/>, and updating or
        /// deleting them is refused with 409 <see cref="ApiErrorEnum.SettingsFileOrigin"/> (drain and undrain still
        /// work). When null, every origin is treated as a database origin.
        /// </summary>
        public Func<string, bool>? IsSettingsFileOrigin { get; set; } = null;

        /// <summary>
        /// Tells whether a TCP endpoint identifier names a TCP endpoint from this instance's settings file. Set by the
        /// daemon (<see cref="ConfigurationReloadService.IsSettingsFileTcpEndpoint"/>). Such TCP endpoints are reported
        /// with <see cref="TcpEndpointConfig.Source"/> <see cref="ConfigurationSourceEnum.SettingsFile"/>, and updating or
        /// deleting them is refused with 409 <see cref="ApiErrorEnum.SettingsFileTcpEndpoint"/>. When null, every TCP
        /// endpoint is treated as a database TCP endpoint.
        /// </summary>
        public Func<string, bool>? IsSettingsFileTcpEndpoint { get; set; } = null;

        /// <summary>
        /// Tells whether a header name is a blocked header from this instance's settings file. Set by the daemon
        /// (<see cref="ConfigurationReloadService.IsSettingsFileBlockedHeader"/>). Such headers are reported with
        /// <see cref="BlockedHeader.Source"/> <see cref="ConfigurationSourceEnum.SettingsFile"/>, and deleting them is
        /// refused with 409 <see cref="ApiErrorEnum.SettingsFileBlockedHeader"/>. When null, every blocked header is
        /// treated as a database blocked header.
        /// </summary>
        public Func<string, bool>? IsSettingsFileBlockedHeader { get; set; } = null;

        /// <summary>
        /// True when the daemon was built with no settings file (<see cref="SwitchboardHostOptions.SettingsFilePath"/>
        /// null, 7.1.0): <c>PUT /settings</c> is then refused with 409 <see cref="ApiErrorEnum.SettingsFileDisabled"/>
        /// before anything changes, because a restart would drop every change it made. <c>GET /settings</c> still answers.
        /// Default false: without a settings file on disk, changes apply live and are not persisted, as before 7.1.0.
        /// </summary>
        public bool SettingsFileDisabled { get; set; } = false;

        private static readonly JsonSerializerOptions _JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            // The listener's loaded certificate object (Webserver.Ssl.SslCertificate) cannot be serialized.
            Converters = { new Switchboard.Core.Settings.CertificateJsonConverter(), new Switchboard.Core.Settings.CertificateCollectionJsonConverter(), new Switchboard.Core.Settings.CertificateSelectorJsonConverter() }
        };

        private static readonly JsonSerializerOptions _EnumerationBodyOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
        };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate management service.
        /// </summary>
        /// <param name="settings">Management settings.</param>
        /// <param name="client">Switchboard client.</param>
        /// <param name="logging">Logging module.</param>
        /// <param name="switchboardSettings">
        /// Live global settings object. When supplied, the settings GET/PUT endpoints are able to read
        /// and hot-swap runtime-editable configuration in place. May be null when the service is hosted
        /// without global settings, in which case the settings endpoints return 400.
        /// </param>
        /// <param name="settingsFilePath">
        /// Optional path to the settings file (e.g. sb.json). When supplied and the file already exists,
        /// a settings PUT persists the mutated settings back to disk. Persistence is a best-effort,
        /// file-only operation: when no settings file exists on disk (for example when the daemon is
        /// hosted embedded), PUT changes apply live but are not persisted across a restart.
        /// </param>
        public ManagementService(
            ManagementSettings settings,
            SwitchboardClient client,
            LoggingModule logging,
            SwitchboardSettings? switchboardSettings = null,
            string? settingsFilePath = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Client = client ?? throw new ArgumentNullException(nameof(client));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _SwitchboardSettings = switchboardSettings;
            _SettingsFilePath = settingsFilePath;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Initialize routes on the webserver.
        /// </summary>
        /// <param name="webserver">Webserver instance.</param>
        /// <param name="serverUrl">Server URL for OpenAPI documentation (e.g., "http://localhost:8000").</param>
        /// <param name="preflightHandler">Handler used for CORS preflight responses.</param>
        /// <param name="registerRootOpenApi">Also serve the management OpenAPI document at /openapi.json. Pass false when the
        /// gateway OpenAPI document uses that path; the document is always available under the management base path.</param>
        /// <param name="registerRootSwagger">Also serve the management Swagger UI at /swagger. Pass false when the gateway
        /// Swagger UI uses that path; the UI is always available under the management base path.</param>
        public void InitializeRoutes(
            Webserver webserver,
            string serverUrl = "",
            Func<HttpContextBase, Task>? preflightHandler = null,
            bool registerRootOpenApi = true,
            bool registerRootSwagger = true)
        {
            if (webserver == null)
                throw new ArgumentNullException(nameof(webserver));

            if (!_Settings.Enable)
            {
                _Logging.Info(_Header + "management API is disabled");
                return;
            }

            _ServerUrl = serverUrl ?? "";
            string basePath = _Settings.BasePath.TrimEnd('/');
            _Logging.Info(_Header + "initializing routes at " + basePath);

            // Prometheus scrape endpoint (v7.4.0), at the root of the management listener.
            InitializePrometheusRoute(webserver);

            // Collections: GET takes enumeration query-string parameters and POST .../enumerate takes the same query
            // as a JSON body; both return an EnumerationResult envelope (see EnumerationQueryParser).

            // Origin servers
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/origins", GetOriginsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/origins/enumerate", GetOriginsAsync);
            // Health routes are registered as static so they resolve ahead of the /{guid} parameter route.
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/origins/health", GetOriginsHealthAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/origins/health/enumerate", GetOriginsHealthAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/origins", CreateOriginAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/origins/{guid}/health", GetOriginHealthAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/origins/{guid}", GetOriginAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.PUT, basePath + "/origins/{guid}", UpdateOriginAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/origins/{guid}", DeleteOriginAsync);

            // API endpoints
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/endpoints", GetEndpointsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/endpoints/enumerate", GetEndpointsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/endpoints", CreateEndpointAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/endpoints/{guid}", GetEndpointAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.PUT, basePath + "/endpoints/{guid}", UpdateEndpointAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/endpoints/{guid}", DeleteEndpointAsync);

            // Endpoint routes
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/routes", GetRoutesAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/routes/enumerate", GetRoutesAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/routes", CreateRouteAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/routes/{id}", GetRouteAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.PUT, basePath + "/routes/{id}", UpdateRouteAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/routes/{id}", DeleteRouteAsync);

            // Endpoint-origin mappings
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/mappings", GetMappingsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/mappings/enumerate", GetMappingsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/mappings", CreateMappingAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/mappings/{id}", GetMappingAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/mappings/{id}", DeleteMappingAsync);

            // URL rewrites
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/rewrites", GetRewritesAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/rewrites/enumerate", GetRewritesAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/rewrites", CreateRewriteAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/rewrites/{id}", GetRewriteAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.PUT, basePath + "/rewrites/{id}", UpdateRewriteAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/rewrites/{id}", DeleteRewriteAsync);

            // Blocked headers
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/headers", GetBlockedHeadersAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/headers/enumerate", GetBlockedHeadersAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/headers", CreateBlockedHeaderAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/headers/{id}", GetBlockedHeaderAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/headers/{id}", DeleteBlockedHeaderAsync);

            // Users
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/users", GetUsersAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/users/enumerate", GetUsersAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/users", CreateUserAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/users/{guid}", GetUserAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.PUT, basePath + "/users/{guid}", UpdateUserAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/users/{guid}", DeleteUserAsync);

            // Credentials
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/credentials", GetCredentialsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/credentials/enumerate", GetCredentialsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/credentials", CreateCredentialAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/credentials/{guid}", GetCredentialAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.PUT, basePath + "/credentials/{guid}", UpdateCredentialAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/credentials/{guid}", DeleteCredentialAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.POST, basePath + "/credentials/{guid}/regenerate", RegenerateCredentialAsync);

            // Request history
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/history", GetRequestHistoryAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/history/enumerate", GetRequestHistoryAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/history/{id}", GetHistoryByIdAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.DELETE, basePath + "/history/{id}", DeleteHistoryAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/history/cleanup", RunHistoryCleanupAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/history/stats", GetHistoryStatsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/history/timeseries", GetHistoryTimeSeriesAsync);

            // Settings
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/settings", GetSettingsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.PUT, basePath + "/settings", UpdateSettingsAsync);

            // System
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/system/restart", RestartSystemAsync);

            // Config validation
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/config/validate", ValidateConfigAsync);

            // Health check
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/health", GetHealthAsync);

            // Current user
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/me", GetCurrentUserAsync);

            // Sign-in, sessions, passwords, and credential token reveal (ManagementService.Auth.cs)
            InitializeAuthRoutes(webserver, basePath);
            InitializeCacheRoutes(webserver, basePath);
            InitializeDrainRoutes(webserver, basePath);
            InitializeTcpEndpointRoutes(webserver, basePath);
            InitializeTcpSessionRoutes(webserver, basePath);
            InitializeSlowRequestRoutes(webserver, basePath);
            InitializeAcmeRoutes(webserver, basePath);
            InitializeCertificateRoutes(webserver, basePath);
            InitializeScriptRoutes(webserver, basePath);
            InitializeListenerRoutes(webserver, basePath);
            InitializeManagementHistoryRoutes(webserver, basePath);
            InitializeAnalyticsRoutes(webserver, basePath);

            // OpenAPI and Swagger UI for the management API. They are always served under the management base path,
            // which can never clash with gateway routes, and also at the root paths for discoverability unless the
            // gateway OpenAPI document or Swagger UI already uses them.
            List<string> documentPaths = new List<string> { basePath + "/openapi.json" };
            if (registerRootOpenApi) documentPaths.Add("/openapi.json");
            List<string> swaggerPaths = new List<string> { basePath + "/swagger" };
            if (registerRootSwagger) swaggerPaths.Add("/swagger");

            foreach (string path in documentPaths)
            {
                webserver.Routes.PreAuthentication.Static.Add(
                    HttpMethod.GET,
                    path,
                    GetManagementOpenApiAsync,
                    openApiMetadata: BuildOpenApiDocumentMetadata());
                if (preflightHandler != null)
                    webserver.Routes.PreAuthentication.Static.Add(
                        HttpMethod.OPTIONS,
                        path,
                        preflightHandler,
                        openApiMetadata: BuildPreflightMetadata("OpenAPI document"));
            }

            foreach (string path in swaggerPaths)
            {
                webserver.Routes.PreAuthentication.Static.Add(
                    HttpMethod.GET,
                    path,
                    GetManagementSwaggerUiAsync,
                    openApiMetadata: BuildSwaggerUiMetadata());
                if (preflightHandler != null)
                    webserver.Routes.PreAuthentication.Static.Add(
                        HttpMethod.OPTIONS,
                        path,
                        preflightHandler,
                        openApiMetadata: BuildPreflightMetadata("Swagger UI"));
            }

            _ManagementDocumentPath = basePath + "/openapi.json";

            // Pre-generate OpenAPI document
            try
            {
                SwitchboardOpenApiDocumentGenerator generator = new SwitchboardOpenApiDocumentGenerator();
                _CachedOpenApiDocument = generator.GenerateManagementApiDocument(basePath, _ServerUrl);
                _CachedSwaggerHtml = SwaggerUiHandler.GenerateHtml(_ManagementDocumentPath, "Switchboard Management API");
                _Logging.Debug(_Header + "Management API OpenAPI document generated successfully");
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "failed to generate Management API OpenAPI document: " + ex.Message);
            }

            _Logging.Info(_Header + "routes initialized successfully");
            _Logging.Info(_Header + "management API OpenAPI document available at " + String.Join(", ", documentPaths));
            _Logging.Info(_Header + "management API Swagger UI available at " + String.Join(", ", swaggerPaths));
            if (!registerRootOpenApi || !registerRootSwagger)
                _Logging.Info(_Header + "the gateway OpenAPI document uses the root path; the management document is served under " + basePath);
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

        #region Private-Methods-Auth

        private bool AuthenticateRequest(HttpContextBase ctx)
        {
            if (!_Settings.RequireAuthentication)
                return true;

            string? authHeader = ctx.Request.Headers.Get("Authorization");
            if (String.IsNullOrWhiteSpace(authHeader))
                return false;

            if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return false;

            string token = authHeader.Substring(7).Trim();
            if (String.IsNullOrWhiteSpace(token))
                return false;

            // Check for static admin token from settings
            if (IsAdminToken(token))
                return true;

            // Sign-in session tokens from POST /login
            if (TryAuthenticateSession(ctx, token, out bool sessionAllowed))
                return sessionAllowed;

            // Validate against database credentials
            try
            {
                // A credential scoped as a gateway API key (ApiKeyEndpoints) is gateway-only: it is handed to API
                // clients, so it must never grant access to the management API.
                Credential? credential = _Client.Credentials.ValidateBearerTokenAsync(token, ctx.Token).GetAwaiter().GetResult();
                if (credential != null && credential.ApiKeyEndpoints.Count > 0) return false;

                UserMaster? user = _Client.Credentials.GetUserByBearerTokenAsync(token, ctx.Token).GetAwaiter().GetResult();
                return user != null && user.Active;
            }
            catch
            {
                return false;
            }
        }

        private bool HasWriteAccess(HttpContextBase ctx)
        {
            if (!_Settings.RequireAuthentication)
                return true;

            string? authHeader = ctx.Request.Headers.Get("Authorization");
            if (String.IsNullOrWhiteSpace(authHeader))
                return false;

            if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return false;

            string token = authHeader.Substring(7).Trim();
            if (String.IsNullOrWhiteSpace(token))
                return false;

            // Admin token has full access
            if (IsAdminToken(token))
                return true;

            // Sign-in sessions have the access of their user, who is never read-only
            if (TryAuthenticateSession(ctx, token, out bool sessionAllowed))
                return sessionAllowed;

            // Check if the credential is read-only
            try
            {
                Credential? credential = _Client.Credentials.ValidateBearerTokenAsync(token, ctx.Token).GetAwaiter().GetResult();
                return credential != null && !credential.IsReadOnly;
            }
            catch
            {
                return false;
            }
        }

        private string DescribeAuthenticationFailure(HttpContextBase ctx)
        {
            string? authHeader = ctx.Request.Headers.Get("Authorization");
            if (String.IsNullOrWhiteSpace(authHeader))
                return "No Authorization header was sent. Send 'Authorization: Bearer <token>'.";
            if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return "The Authorization header must use the Bearer scheme.";

            string token = authHeader.Substring(7).Trim();
            if (String.IsNullOrWhiteSpace(token))
                return "The bearer token is empty.";

            string? sessionProblem = DescribeSessionFailure(token);
            if (sessionProblem != null)
                return sessionProblem;

            try
            {
                Credential? credential = _Client.Credentials.ValidateBearerTokenAsync(token, ctx.Token).GetAwaiter().GetResult();
                if (credential != null && credential.ApiKeyEndpoints.Count > 0)
                    return "This credential is a gateway API key (it has API key endpoints) and cannot be used with the management API.";

                UserMaster? user = _Client.Credentials.GetUserByBearerTokenAsync(token, ctx.Token).GetAwaiter().GetResult();
                if (user != null && !user.Active)
                    return "The user that owns this token is inactive.";
                if (credential == null && user == null)
                    return "The bearer token is not recognized. Check the admin token or credential.";
            }
            catch
            {
            }

            return "The bearer token was not accepted.";
        }

        private async Task SendUnauthorized(HttpContextBase ctx)
        {
            if (IsPasswordChangeBlocked(ctx)) { await SendPasswordChangeRequired(ctx).ConfigureAwait(false); return; }

            SwitchboardApiErrorResponse error = new SwitchboardApiErrorResponse(ApiErrorEnum.AuthenticationFailed, description: DescribeAuthenticationFailure(ctx));
            ctx.Response.StatusCode = error.StatusCode;
            ctx.Response.ContentType = "application/json";
            string response = JsonSerializer.Serialize(error, _JsonOptions);
            await ctx.Response.Send(response).ConfigureAwait(false);
        }

        private async Task SendForbidden(HttpContextBase ctx, string message)
        {
            SwitchboardApiErrorResponse error = new SwitchboardApiErrorResponse(ApiErrorEnum.AuthorizationFailed, description: message);
            // A permission failure is 403, not 401: the caller authenticated fine, they just can't
            // perform this write. Returning 401 here would make a client treat the session as expired.
            ctx.Response.StatusCode = 403;
            ctx.Response.ContentType = "application/json";
            string response = JsonSerializer.Serialize(error, _JsonOptions);
            await ctx.Response.Send(response).ConfigureAwait(false);
        }

        private async Task SendBadRequest(HttpContextBase ctx, string message, object? context = null)
        {
            SwitchboardApiErrorResponse error = new SwitchboardApiErrorResponse(ApiErrorEnum.BadRequest, context, message);
            ctx.Response.StatusCode = error.StatusCode;
            ctx.Response.ContentType = "application/json";
            string response = JsonSerializer.Serialize(error, _JsonOptions);
            await ctx.Response.Send(response).ConfigureAwait(false);
        }

        private async Task SendNotFound(HttpContextBase ctx, string message)
        {
            SwitchboardApiErrorResponse error = new SwitchboardApiErrorResponse(ApiErrorEnum.NotFound, description: message);
            ctx.Response.StatusCode = error.StatusCode;
            ctx.Response.ContentType = "application/json";
            string response = JsonSerializer.Serialize(error, _JsonOptions);
            await ctx.Response.Send(response).ConfigureAwait(false);
        }

        private async Task SendOk(HttpContextBase ctx, object? data = null)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json";
            if (data != null)
            {
                string response = JsonSerializer.Serialize(data, _JsonOptions);
                await ctx.Response.Send(response).ConfigureAwait(false);
            }
            else
            {
                await ctx.Response.Send().ConfigureAwait(false);
            }
        }

        private async Task SendCreated(HttpContextBase ctx, object data)
        {
            ctx.Response.StatusCode = 201;
            ctx.Response.ContentType = "application/json";
            string response = JsonSerializer.Serialize(data, _JsonOptions);
            await ctx.Response.Send(response).ConfigureAwait(false);
        }

        private async Task SendNoContent(HttpContextBase ctx)
        {
            ctx.Response.StatusCode = 204;
            await ctx.Response.Send().ConfigureAwait(false);
        }

        // PUT /credentials/{guid}: GET returns an empty BearerToken, so an empty one sent back means "not changed" (7.5.0).
        private static Credential? ReadCredentialUpdate(HttpContextBase ctx)
        {
            byte[]? data = ctx.Request.DataAsBytes;
            if (data == null || data.Length < 1) return null;
            try
            {
                System.Text.Json.Nodes.JsonObject? body = System.Text.Json.Nodes.JsonNode.Parse(data) as System.Text.Json.Nodes.JsonObject;
                if (body == null) return null;
                if (body[nameof(Credential.BearerToken)] is System.Text.Json.Nodes.JsonValue token && token.TryGetValue(out string? value) && String.IsNullOrEmpty(value))
                    body.Remove(nameof(Credential.BearerToken));
                return body.Deserialize<Credential>(_JsonOptions);
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException)
            {
                return null;
            }
        }

        // A unique constraint refused the row: SQLite reports the kind in the extended code, PostgreSQL as SQLSTATE 23505.
        private static bool IsDuplicate(Exception ex)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                if (e is Microsoft.Data.Sqlite.SqliteException sqlite && (sqlite.SqliteExtendedErrorCode == 2067 || sqlite.SqliteExtendedErrorCode == 1555)) return true;
                if (e is System.Data.Common.DbException db && db.SqlState == "23505") return true;
            }
            return false;
        }

        private async Task SendError(HttpContextBase ctx, Exception ex)
        {
            if (IsDuplicate(ex))
            {
                _Logging.Warn(_Header + "refused a duplicate: " + ex.Message);
                await SendError(ctx, 409, ApiErrorEnum.Conflict, "A resource with the same identifier or name already exists.").ConfigureAwait(false);
                return;
            }

            _Logging.Warn(_Header + "exception: " + ex.Message);
            SwitchboardApiErrorResponse error = new SwitchboardApiErrorResponse(ApiErrorEnum.InternalError, description: ex.Message);
            ctx.Response.StatusCode = error.StatusCode;
            ctx.Response.ContentType = "application/json";
            string response = JsonSerializer.Serialize(error, _JsonOptions);
            await ctx.Response.Send(response).ConfigureAwait(false);
        }

        // Shared handler for every collection route. GET reads the query string through EnumerationQueryParser;
        // POST .../enumerate reads the query class from the JSON body (an empty body means the defaults). A
        // malformed parameter, body, status filter, or continuation token returns 400 naming the parameter.
        private async Task SendEnumerationAsync<TQuery, T>(
            HttpContextBase ctx,
            Func<TQuery, CancellationToken, Task<EnumerationResult<T>>> fetch) where TQuery : EnumerationQuery, new()
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                TQuery query;
                if (ctx.Request.Method == HttpMethod.POST)
                {
                    byte[]? data = ctx.Request.DataAsBytes;
                    if (data == null || data.Length < 1)
                    {
                        query = new TQuery();
                    }
                    else
                    {
                        TQuery? parsed;
                        try
                        {
                            parsed = JsonSerializer.Deserialize<TQuery>(data, _EnumerationBodyOptions);
                        }
                        catch (JsonException je)
                        {
                            string path = String.IsNullOrEmpty(je.Path) || je.Path == "$" ? "body" : je.Path.TrimStart('$', '.');
                            await SendBadRequest(ctx, "Invalid enumeration query: '" + path + "' is malformed.").ConfigureAwait(false);
                            return;
                        }
                        query = parsed ?? new TQuery();
                    }
                }
                else
                {
                    if (!EnumerationQueryParser.TryParse(ctx.Request.Query.Elements, out query, out string? error))
                    {
                        await SendBadRequest(ctx, error ?? "Invalid enumeration query.").ConfigureAwait(false);
                        return;
                    }
                }

                EnumerationResult<T> result = await fetch(query, ctx.Token).ConfigureAwait(false);
                await SendOk(ctx, result).ConfigureAwait(false);
            }
            catch (EnumerationQueryException eqe) { await SendBadRequest(ctx, eqe.Describe()).ConfigureAwait(false); }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private Task<T?> ReadBody<T>(HttpContextBase ctx) where T : class
        {
            try
            {
                // Use DataAsBytes which is already buffered (may have been read by middleware)
                byte[] data = ctx.Request.DataAsBytes;
                if (data == null || data.Length < 1)
                {
                    _Logging.Warn(_Header + "no request body found");
                    return Task.FromResult<T?>(null);
                }

                string json = System.Text.Encoding.UTF8.GetString(data);
                return Task.FromResult(JsonSerializer.Deserialize<T>(json, _JsonOptions));
            }
            catch (Exception e)
            {
                _Logging.Warn(_Header + "exception while reading request body:" + Environment.NewLine + e.ToString());
                return Task.FromResult<T?>(null);
            }
        }

        #endregion

        #region Private-Methods-Origins

        private async Task GetOriginsAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<OriginEnumerationQuery, OriginServerConfig>(ctx, WithSource<OriginEnumerationQuery, OriginServerConfig>(_Client.OriginServers.EnumerateAsync, c => SetOriginSource(c))).ConfigureAwait(false);
        }

        private async Task CreateOriginAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot create resources").ConfigureAwait(false); return; }

                OriginServerConfig? config = await ReadBody<OriginServerConfig>(ctx).ConfigureAwait(false);
                if (config == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }
                if (!await ValidateOriginPoliciesAsync(ctx, config).ConfigureAwait(false)) return;
                if (!await ValidateOriginRelationsAsync(ctx, config, false).ConfigureAwait(false)) return;

                // Drain state changes only through /origins/{id}/drain and /undrain.
                config.Draining = false;
                config.DrainStartedUtc = null;
                config.DrainOptions = null;
                OriginServerConfig created = await _Client.OriginServers.CreateAsync(config, ctx.Token).ConfigureAwait(false);

                _Logging.Info(_Header + "created origin server " + created.Identifier);
                await SendCreated(ctx, SetOriginSource(created)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetOriginAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                OriginServerConfig? config = await FindOriginConfigAsync(ctx).ConfigureAwait(false);
                if (config == null) { await SendNotFound(ctx, "Origin server not found").ConfigureAwait(false); return; }

                await SendOk(ctx, SetOriginSource(config)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task UpdateOriginAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot update resources").ConfigureAwait(false); return; }

                OriginServerConfig? config = await ReadBody<OriginServerConfig>(ctx).ConfigureAwait(false);
                if (config == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }
                if (!await ValidateOriginPoliciesAsync(ctx, config).ConfigureAwait(false)) return;

                OriginServerConfig? existing = await FindOriginConfigAsync(ctx).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "Origin server not found").ConfigureAwait(false); return; }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileOrigin, existing.Identifier, ApiErrorEnum.SettingsFileOrigin).ConfigureAwait(false)) return;

                // The identifier is the primary key; the URL GUID or identifier names the record to update.
                config.Identifier = existing.Identifier;
                // Drain state changes only through /origins/{id}/drain and /undrain; an update keeps it.
                config.Draining = existing.Draining;
                config.DrainStartedUtc = existing.DrainStartedUtc;
                config.DrainOptions = existing.DrainOptions;
                if (!await ValidateOriginRelationsAsync(ctx, config, true).ConfigureAwait(false)) return;
                OriginServerConfig updated = await _Client.OriginServers.UpdateAsync(config, ctx.Token).ConfigureAwait(false);

                _Logging.Info(_Header + "updated origin server " + updated.Identifier);
                await SendOk(ctx, SetOriginSource(updated)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task DeleteOriginAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                OriginServerConfig? existing = await FindOriginConfigAsync(ctx).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "Origin server not found").ConfigureAwait(false); return; }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileOrigin, existing.Identifier, ApiErrorEnum.SettingsFileOrigin).ConfigureAwait(false)) return;

                List<string> followers = (await LoadAllAsync<EnumerationQuery, OriginServerConfig>(_Client.OriginServers.EnumerateAsync, ctx.Token).ConfigureAwait(false))
                    .Where(o => String.Equals(o.HealthFrom, existing.Identifier, StringComparison.Ordinal))
                    .Select(o => o.Identifier)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToList();
                if (followers.Count > 0)
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict,
                        OriginValidator.OriginHasHealthFollowersCode + ": origin '" + existing.Identifier + "' is the HealthFrom source of "
                        + OriginValidator.NameSome(followers) + "; change or clear their HealthFrom first.").ConfigureAwait(false);
                    return;
                }

                List<string> tcpUsers = await TcpEndpointsUsingOriginAsync(existing.Identifier, ctx.Token).ConfigureAwait(false);
                if (tcpUsers.Count > 0)
                {
                    await SendError(ctx, 409, ApiErrorEnum.Conflict,
                        TcpEndpointValidator.CodeOriginInUse + ": origin '" + existing.Identifier + "' is used by TCP endpoint(s) "
                        + OriginValidator.NameSome(tcpUsers) + "; remove it from their OriginServers first.").ConfigureAwait(false);
                    return;
                }

                await _Client.OriginServers.DeleteByGuidAsync(existing.GUID, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "deleted origin server " + existing.Identifier);
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // {guid} is a GUID or an identifier (URL-encoded), as on the health, drain, and TCP endpoint routes.
        private async Task<OriginServerConfig?> FindOriginConfigAsync(HttpContextBase ctx)
        {
            string? raw = ctx.Request.Url.Parameters["guid"];
            if (String.IsNullOrWhiteSpace(raw)) return null;
            string value = Uri.UnescapeDataString(raw);
            if (Guid.TryParse(value, out Guid guid))
            {
                OriginServerConfig? byGuid = await _Client.OriginServers.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (byGuid != null) return byGuid;
            }
            return await _Client.OriginServers.GetByIdentifierAsync(value, ctx.Token).ConfigureAwait(false);
        }

        private async Task GetOriginsHealthAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<EnumerationQuery, OriginServerHealthStatus>(ctx, EnumerateOriginHealthAsync).ConfigureAwait(false);
        }

        // Health lives in memory on the live origins, so it is filtered, ordered, and paged here with the same
        // semantics as the database-backed collections. Origins have no creation time in memory, so the Created
        // orderings sort by Identifier and the created-time filters do not apply.
        private Task<EnumerationResult<OriginServerHealthStatus>> EnumerateOriginHealthAsync(EnumerationQuery query, CancellationToken token)
        {
            System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
            List<OriginServerHealthStatus> statuses = new List<OriginServerHealthStatus>();
            if (_SwitchboardSettings?.Origins != null)
            {
                foreach (OriginServer origin in _SwitchboardSettings.Origins.ToList())
                    statuses.Add(OriginServerHealthStatus.FromOrigin(origin));
            }

            if (!String.IsNullOrEmpty(query.Search))
            {
                string term = query.Search;
                statuses = statuses
                    .Where(s => s.Identifier.Contains(term, StringComparison.OrdinalIgnoreCase)
                        || (s.Name != null && s.Name.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }

            bool byName = query.Ordering == EnumerationOrderEnum.NameAscending || query.Ordering == EnumerationOrderEnum.NameDescending;
            bool descending = query.Ordering == EnumerationOrderEnum.CreatedDescending || query.Ordering == EnumerationOrderEnum.NameDescending;
            Comparison<OriginServerHealthStatus> compare = (a, b) =>
            {
                int c = byName ? String.CompareOrdinal(a.Name ?? "", b.Name ?? "") : 0;
                if (c == 0) c = String.CompareOrdinal(a.Identifier, b.Identifier);
                return descending ? -c : c;
            };
            statuses.Sort(compare);

            int start = query.Skip;
            int skipReported = query.Skip;
            if (!String.IsNullOrEmpty(query.ContinuationToken))
            {
                string identifier = ContinuationTokenCodec.Decode(query.ContinuationToken);
                int index = statuses.FindIndex(s => String.Equals(s.Identifier, identifier, StringComparison.Ordinal));
                if (index < 0)
                    throw new EnumerationQueryException("continuationToken", "Invalid 'continuationToken': the record it refers to no longer exists; restart the enumeration.");
                start = index + 1;
                skipReported = 0;
            }

            List<OriginServerHealthStatus> page = statuses.Skip(start).Take(query.MaxResults).ToList();
            long remaining = Math.Max(0, statuses.Count - start - page.Count);
            string? next = page.Count > 0 ? ContinuationTokenCodec.Encode(page[page.Count - 1].Identifier) : null;
            EnumerationResult<OriginServerHealthStatus> result = EnumerationResult<OriginServerHealthStatus>.Build(
                query, skipReported, statuses.Count, remaining, page, next);
            result.TotalMs = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 2);
            return Task.FromResult(result);
        }

        private async Task GetOriginHealthAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                // The GUID or the identifier (URL-encoded), as on the drain routes, so a script can poll health by name.
                string? raw = ctx.Request.Url.Parameters["guid"];
                if (String.IsNullOrWhiteSpace(raw)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }
                string value = Uri.UnescapeDataString(raw);
                bool isGuid = Guid.TryParse(value, out Guid guid);

                OriginServer? origin = null;
                if (_SwitchboardSettings?.Origins != null)
                {
                    foreach (OriginServer candidate in _SwitchboardSettings.Origins)
                    {
                        if (candidate == null) continue;
                        if (isGuid ? DeterministicGuid.FromString(candidate.Identifier) == guid : String.Equals(candidate.Identifier, value, StringComparison.Ordinal))
                        {
                            origin = candidate;
                            break;
                        }
                    }

                    // An instance expanded from DNS has a GUID of its own, derived from origin@address.
                    if (origin == null)
                    {
                        foreach (OriginServer candidate in _SwitchboardSettings.Origins)
                        {
                            origin = candidate?.Instances.FirstOrDefault(i => isGuid
                                ? DeterministicGuid.FromString(i.Identifier) == guid
                                : String.Equals(i.Identifier, value, StringComparison.Ordinal));
                            if (origin != null) break;
                        }
                    }
                }

                if (origin == null) { await SendNotFound(ctx, "Origin server not found").ConfigureAwait(false); return; }

                await SendOk(ctx, OriginServerHealthStatus.FromOrigin(origin)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-Endpoints

        private async Task GetEndpointsAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<EnumerationQuery, ApiEndpointConfig>(ctx, EnumerateEndpointsAsync).ConfigureAwait(false);
        }

        private async Task<EnumerationResult<ApiEndpointConfig>> EnumerateEndpointsAsync(EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<ApiEndpointConfig> result = await _Client.ApiEndpoints.EnumerateAsync(query, token).ConfigureAwait(false);
            foreach (ApiEndpointConfig config in result.Objects) SetEndpointSource(config);
            return result;
        }

        // Reports where an endpoint is defined on this instance (ApiEndpointConfig.Source is not stored).
        private ApiEndpointConfig SetEndpointSource(ApiEndpointConfig config)
        {
            config.Source = SourceOf(IsSettingsFileEndpoint, config.Identifier);
            return config;
        }

        // A settings-file endpoint keeps its file definition at runtime, so a change to its database copy would be
        // stored and silently have no effect. Refuse it (D26). The response never names the settings file.
        private Task<bool> RefuseSettingsFileEndpointAsync(HttpContextBase ctx, ApiEndpointConfig existing)
        {
            return RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, existing.Identifier, ApiErrorEnum.SettingsFileEndpoint);
        }

        private static bool IsFromSettingsFile(Func<string, bool>? check, string? identifier)
        {
            return check != null && !String.IsNullOrEmpty(identifier) && check(identifier);
        }

        private static ConfigurationSourceEnum SourceOf(Func<string, bool>? check, string? identifier)
        {
            return IsFromSettingsFile(check, identifier) ? ConfigurationSourceEnum.SettingsFile : ConfigurationSourceEnum.Database;
        }

        // D26 for every settings-file resource (L3.7): 409 with the resource's own code and message, which never names
        // the settings file. Returns true when the request was refused.
        private async Task<bool> RefuseSettingsFileAsync(HttpContextBase ctx, Func<string, bool>? check, string? identifier, ApiErrorEnum code)
        {
            if (!IsFromSettingsFile(check, identifier)) return false;
            SwitchboardApiErrorResponse error = new SwitchboardApiErrorResponse(code);
            ctx.Response.StatusCode = error.StatusCode;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.Send(JsonSerializer.Serialize(error, _JsonOptions)).ConfigureAwait(false);
            return true;
        }

        // Enumerates through fetch and reports each object's Source (not stored) with setSource.
        private static Func<TQuery, CancellationToken, Task<EnumerationResult<T>>> WithSource<TQuery, T>(
            Func<TQuery, CancellationToken, Task<EnumerationResult<T>>> fetch,
            Action<T> setSource) where TQuery : EnumerationQuery
        {
            return async (query, token) =>
            {
                EnumerationResult<T> result = await fetch(query, token).ConfigureAwait(false);
                foreach (T item in result.Objects) setSource(item);
                return result;
            };
        }

        private OriginServerConfig SetOriginSource(OriginServerConfig config)
        {
            config.Source = SourceOf(IsSettingsFileOrigin, config.Identifier);
            return config;
        }

        // Routes, mappings, and rewrites follow their endpoint: those of a settings-file endpoint are part of its file
        // definition, so a change to them is stored and has no effect on this instance.
        private EndpointRoute SetRouteSource(EndpointRoute route)
        {
            route.Source = SourceOf(IsSettingsFileEndpoint, route.EndpointIdentifier);
            return route;
        }

        private EndpointOriginMapping SetMappingSource(EndpointOriginMapping mapping)
        {
            mapping.Source = SourceOf(IsSettingsFileEndpoint, mapping.EndpointIdentifier);
            return mapping;
        }

        private UrlRewrite SetRewriteSource(UrlRewrite rewrite)
        {
            rewrite.Source = SourceOf(IsSettingsFileEndpoint, rewrite.EndpointIdentifier);
            return rewrite;
        }

        private BlockedHeader SetBlockedHeaderSource(BlockedHeader header)
        {
            header.Source = SourceOf(IsSettingsFileBlockedHeader, header.HeaderName);
            return header;
        }

        private async Task CreateEndpointAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot create resources").ConfigureAwait(false); return; }

                ApiEndpointConfig? config = await ReadBody<ApiEndpointConfig>(ctx).ConfigureAwait(false);
                if (config == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }
                if (!await ValidateEndpointPoliciesAsync(ctx, config, null).ConfigureAwait(false)) return;

                ApiEndpointConfig created = await _Client.ApiEndpoints.CreateAsync(config, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "created endpoint " + created.Identifier);
                await SendCreated(ctx, SetEndpointSource(created)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetEndpointAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                ApiEndpointConfig? config = await FindEndpointConfigAsync(ctx).ConfigureAwait(false);
                if (config == null) { await SendNotFound(ctx, "Endpoint not found").ConfigureAwait(false); return; }

                await SendOk(ctx, SetEndpointSource(config)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task UpdateEndpointAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot update resources").ConfigureAwait(false); return; }

                ApiEndpointConfig? config = await ReadBody<ApiEndpointConfig>(ctx).ConfigureAwait(false);
                if (config == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }

                ApiEndpointConfig? existing = await FindEndpointConfigAsync(ctx).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "Endpoint not found").ConfigureAwait(false); return; }
                if (await RefuseSettingsFileEndpointAsync(ctx, existing).ConfigureAwait(false)) return;

                // The identifier is the primary key; the URL GUID or identifier names the record to update.
                config.Identifier = existing.Identifier;

                MappingEnumerationQuery boundQuery = EnumerationPager.CreationOrder<MappingEnumerationQuery>();
                boundQuery.EndpointIdentifier = existing.Identifier;
                List<string> bound = new List<string>();
                await foreach (EndpointOriginMapping m in EnumerationPager.WalkAsync<MappingEnumerationQuery, EndpointOriginMapping>(
                    _Client.EndpointOriginMappings.EnumerateAsync, boundQuery, ctx.Token).ConfigureAwait(false))
                {
                    if (String.Equals(m.EndpointIdentifier, existing.Identifier, StringComparison.Ordinal))
                        bound.Add(m.OriginIdentifier);
                }
                if (!await ValidateEndpointPoliciesAsync(ctx, config, bound).ConfigureAwait(false)) return;
                ApiEndpointConfig updated = await _Client.ApiEndpoints.UpdateAsync(config, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "updated endpoint " + updated.Identifier);
                await SendOk(ctx, SetEndpointSource(updated)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // {guid} is a GUID or an identifier (URL-encoded), as on the origin and TCP endpoint routes.
        private async Task<ApiEndpointConfig?> FindEndpointConfigAsync(HttpContextBase ctx)
        {
            string? raw = ctx.Request.Url.Parameters["guid"];
            if (String.IsNullOrWhiteSpace(raw)) return null;
            string value = Uri.UnescapeDataString(raw);
            if (Guid.TryParse(value, out Guid guid))
            {
                ApiEndpointConfig? byGuid = await _Client.ApiEndpoints.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (byGuid != null) return byGuid;
            }
            return await _Client.ApiEndpoints.GetByIdentifierAsync(value, ctx.Token).ConfigureAwait(false);
        }

        private async Task DeleteEndpointAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                ApiEndpointConfig? existing = await FindEndpointConfigAsync(ctx).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "Endpoint not found").ConfigureAwait(false); return; }
                if (await RefuseSettingsFileEndpointAsync(ctx, existing).ConfigureAwait(false)) return;

                await _Client.ApiEndpoints.DeleteByGuidAsync(existing.GUID, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "deleted endpoint " + existing.Identifier);
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-Routes

        private async Task GetRoutesAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<RouteEnumerationQuery, EndpointRoute>(ctx, WithSource<RouteEnumerationQuery, EndpointRoute>(_Client.EndpointRoutes.EnumerateAsync, r => SetRouteSource(r))).ConfigureAwait(false);
        }

        private async Task CreateRouteAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot create resources").ConfigureAwait(false); return; }

                EndpointRoute? route = await ReadBody<EndpointRoute>(ctx).ConfigureAwait(false);
                if (route == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }
                if (!RouteMatcher.TryParsePattern(route.UrlPattern, out _, out string patternError))
                {
                    await SendBadRequest(ctx, "Invalid URL pattern '" + route.UrlPattern + "': " + patternError).ConfigureAwait(false);
                    return;
                }

                if (!await _Client.ApiEndpoints.ExistsByIdentifierAsync(route.EndpointIdentifier, ctx.Token).ConfigureAwait(false))
                {
                    await SendBadRequest(ctx, "Endpoint '" + route.EndpointIdentifier + "' does not exist").ConfigureAwait(false);
                    return;
                }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, route.EndpointIdentifier, ApiErrorEnum.SettingsFileRoute).ConfigureAwait(false)) return;

                EndpointRoute created = await _Client.EndpointRoutes.CreateAsync(route, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "created route " + created.Id);
                await SendCreated(ctx, SetRouteSource(created)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetRouteAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                if (!Int32.TryParse(idStr, out int id)) { await SendBadRequest(ctx, "Invalid ID").ConfigureAwait(false); return; }

                EndpointRoute? route = await _Client.EndpointRoutes.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                if (route == null) { await SendNotFound(ctx, "Route not found").ConfigureAwait(false); return; }

                await SendOk(ctx, SetRouteSource(route)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task UpdateRouteAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot update resources").ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                if (!Int32.TryParse(idStr, out int id)) { await SendBadRequest(ctx, "Invalid ID").ConfigureAwait(false); return; }

                EndpointRoute? route = await ReadBody<EndpointRoute>(ctx).ConfigureAwait(false);
                if (route == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }
                if (!RouteMatcher.TryParsePattern(route.UrlPattern, out _, out string patternError))
                {
                    await SendBadRequest(ctx, "Invalid URL pattern '" + route.UrlPattern + "': " + patternError).ConfigureAwait(false);
                    return;
                }

                route.Id = id;
                if (!await _Client.ApiEndpoints.ExistsByIdentifierAsync(route.EndpointIdentifier, ctx.Token).ConfigureAwait(false))
                {
                    await SendBadRequest(ctx, "Endpoint '" + route.EndpointIdentifier + "' does not exist").ConfigureAwait(false);
                    return;
                }

                // Neither the route's current endpoint nor the one it moves to may be a settings-file endpoint.
                EndpointRoute? existing = await _Client.EndpointRoutes.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "Route not found").ConfigureAwait(false); return; }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, existing.EndpointIdentifier, ApiErrorEnum.SettingsFileRoute).ConfigureAwait(false)) return;
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, route.EndpointIdentifier, ApiErrorEnum.SettingsFileRoute).ConfigureAwait(false)) return;

                EndpointRoute updated = await _Client.EndpointRoutes.UpdateAsync(route, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "updated route " + updated.Id);
                await SendOk(ctx, SetRouteSource(updated)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task DeleteRouteAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                if (!Int32.TryParse(idStr, out int id)) { await SendBadRequest(ctx, "Invalid ID").ConfigureAwait(false); return; }

                EndpointRoute? existing = await _Client.EndpointRoutes.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "Route not found").ConfigureAwait(false); return; }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, existing.EndpointIdentifier, ApiErrorEnum.SettingsFileRoute).ConfigureAwait(false)) return;

                await _Client.EndpointRoutes.DeleteByIdAsync(id, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "deleted route " + existing.Id);
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-Mappings

        private async Task GetMappingsAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<MappingEnumerationQuery, EndpointOriginMapping>(ctx, WithSource<MappingEnumerationQuery, EndpointOriginMapping>(_Client.EndpointOriginMappings.EnumerateAsync, m => SetMappingSource(m))).ConfigureAwait(false);
        }

        private async Task CreateMappingAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot create resources").ConfigureAwait(false); return; }

                EndpointOriginMapping? mapping = await ReadBody<EndpointOriginMapping>(ctx).ConfigureAwait(false);
                if (mapping == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }

                if (!await _Client.ApiEndpoints.ExistsByIdentifierAsync(mapping.EndpointIdentifier, ctx.Token).ConfigureAwait(false))
                {
                    await SendBadRequest(ctx, "Endpoint '" + mapping.EndpointIdentifier + "' does not exist").ConfigureAwait(false);
                    return;
                }

                OriginServerConfig? mappedOrigin = await _Client.OriginServers.GetByIdentifierAsync(mapping.OriginIdentifier, ctx.Token).ConfigureAwait(false);
                if (mappedOrigin == null)
                {
                    await SendBadRequest(ctx, "Origin '" + mapping.OriginIdentifier + "' does not exist").ConfigureAwait(false);
                    return;
                }

                if (!OriginValidator.CheckEndpointOrigin(OriginTypeEnum.Http, mapping.EndpointIdentifier, mappedOrigin.Identifier, mappedOrigin.Type, out string? typeCode, out string? typeMessage))
                {
                    await SendBadRequest(ctx, typeCode + ": " + typeMessage).ConfigureAwait(false);
                    return;
                }

                // 7.4.0: an endpoint that answers by itself (Action Respond or Redirect) has no origins.
                ApiEndpointConfig? mappedEndpoint = await _Client.ApiEndpoints.GetByIdentifierAsync(mapping.EndpointIdentifier, ctx.Token).ConfigureAwait(false);
                if (mappedEndpoint != null && mappedEndpoint.Action != EndpointActionEnum.Proxy)
                {
                    await SendBadRequest(ctx, PolicyValidator.InvalidEndpointActionCode + ": endpoint '" + mapping.EndpointIdentifier + "' has Action "
                        + mappedEndpoint.Action + " and answers without an origin, so it cannot be mapped to origin '" + mapping.OriginIdentifier + "'.").ConfigureAwait(false);
                    return;
                }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, mapping.EndpointIdentifier, ApiErrorEnum.SettingsFileMapping).ConfigureAwait(false)) return;

                EndpointOriginMapping created = await _Client.EndpointOriginMappings.CreateAsync(mapping, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "created mapping " + created.Id);
                await SendCreated(ctx, SetMappingSource(created)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetMappingAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                if (!Int32.TryParse(idStr, out int id)) { await SendBadRequest(ctx, "Invalid ID").ConfigureAwait(false); return; }

                EndpointOriginMapping? mapping = await _Client.EndpointOriginMappings.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                if (mapping == null) { await SendNotFound(ctx, "Mapping not found").ConfigureAwait(false); return; }

                await SendOk(ctx, SetMappingSource(mapping)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task DeleteMappingAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                if (!Int32.TryParse(idStr, out int id)) { await SendBadRequest(ctx, "Invalid ID").ConfigureAwait(false); return; }

                EndpointOriginMapping? existing = await _Client.EndpointOriginMappings.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "Mapping not found").ConfigureAwait(false); return; }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, existing.EndpointIdentifier, ApiErrorEnum.SettingsFileMapping).ConfigureAwait(false)) return;

                await _Client.EndpointOriginMappings.DeleteByIdAsync(id, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "deleted mapping " + existing.Id);
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-Rewrites

        private async Task GetRewritesAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<RewriteEnumerationQuery, UrlRewrite>(ctx, WithSource<RewriteEnumerationQuery, UrlRewrite>(_Client.UrlRewrites.EnumerateAsync, r => SetRewriteSource(r))).ConfigureAwait(false);
        }

        private async Task CreateRewriteAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot create resources").ConfigureAwait(false); return; }

                UrlRewrite? rewrite = await ReadBody<UrlRewrite>(ctx).ConfigureAwait(false);
                if (rewrite == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }
                if (!RouteMatcher.TryParsePattern(rewrite.SourcePattern, out _, out string patternError))
                {
                    await SendBadRequest(ctx, "Invalid source pattern '" + rewrite.SourcePattern + "': " + patternError).ConfigureAwait(false);
                    return;
                }

                if (!await _Client.ApiEndpoints.ExistsByIdentifierAsync(rewrite.EndpointIdentifier, ctx.Token).ConfigureAwait(false))
                {
                    await SendBadRequest(ctx, "Endpoint '" + rewrite.EndpointIdentifier + "' does not exist").ConfigureAwait(false);
                    return;
                }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, rewrite.EndpointIdentifier, ApiErrorEnum.SettingsFileRewrite).ConfigureAwait(false)) return;

                UrlRewrite created = await _Client.UrlRewrites.CreateAsync(rewrite, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "created rewrite " + created.Id);
                await SendCreated(ctx, SetRewriteSource(created)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetRewriteAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                if (!Int32.TryParse(idStr, out int id)) { await SendBadRequest(ctx, "Invalid ID").ConfigureAwait(false); return; }

                UrlRewrite? rewrite = await _Client.UrlRewrites.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                if (rewrite == null) { await SendNotFound(ctx, "Rewrite not found").ConfigureAwait(false); return; }

                await SendOk(ctx, SetRewriteSource(rewrite)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task UpdateRewriteAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot update resources").ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                if (!Int32.TryParse(idStr, out int id)) { await SendBadRequest(ctx, "Invalid ID").ConfigureAwait(false); return; }

                UrlRewrite? rewrite = await ReadBody<UrlRewrite>(ctx).ConfigureAwait(false);
                if (rewrite == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }
                if (!RouteMatcher.TryParsePattern(rewrite.SourcePattern, out _, out string patternError))
                {
                    await SendBadRequest(ctx, "Invalid source pattern '" + rewrite.SourcePattern + "': " + patternError).ConfigureAwait(false);
                    return;
                }

                rewrite.Id = id;
                if (!await _Client.ApiEndpoints.ExistsByIdentifierAsync(rewrite.EndpointIdentifier, ctx.Token).ConfigureAwait(false))
                {
                    await SendBadRequest(ctx, "Endpoint '" + rewrite.EndpointIdentifier + "' does not exist").ConfigureAwait(false);
                    return;
                }

                // Neither the rewrite's current endpoint nor the one it moves to may be a settings-file endpoint.
                UrlRewrite? existing = await _Client.UrlRewrites.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "Rewrite not found").ConfigureAwait(false); return; }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, existing.EndpointIdentifier, ApiErrorEnum.SettingsFileRewrite).ConfigureAwait(false)) return;
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, rewrite.EndpointIdentifier, ApiErrorEnum.SettingsFileRewrite).ConfigureAwait(false)) return;

                UrlRewrite updated = await _Client.UrlRewrites.UpdateAsync(rewrite, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "updated rewrite " + updated.Id);
                await SendOk(ctx, SetRewriteSource(updated)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task DeleteRewriteAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                if (!Int32.TryParse(idStr, out int id)) { await SendBadRequest(ctx, "Invalid ID").ConfigureAwait(false); return; }

                UrlRewrite? existing = await _Client.UrlRewrites.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "Rewrite not found").ConfigureAwait(false); return; }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileEndpoint, existing.EndpointIdentifier, ApiErrorEnum.SettingsFileRewrite).ConfigureAwait(false)) return;

                await _Client.UrlRewrites.DeleteByIdAsync(id, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "deleted rewrite " + existing.Id);
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-BlockedHeaders

        private async Task GetBlockedHeadersAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<EnumerationQuery, BlockedHeader>(ctx, WithSource<EnumerationQuery, BlockedHeader>(_Client.BlockedHeaders.EnumerateAsync, h => SetBlockedHeaderSource(h))).ConfigureAwait(false);
        }

        private async Task CreateBlockedHeaderAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot create resources").ConfigureAwait(false); return; }

                BlockedHeader? header = await ReadBody<BlockedHeader>(ctx).ConfigureAwait(false);
                if (header == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }

                BlockedHeader created = await _Client.BlockedHeaders.CreateAsync(header, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "created blocked header " + created.Id);
                await SendCreated(ctx, SetBlockedHeaderSource(created)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetBlockedHeaderAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                if (!Int32.TryParse(idStr, out int id)) { await SendBadRequest(ctx, "Invalid ID").ConfigureAwait(false); return; }

                BlockedHeader? header = await _Client.BlockedHeaders.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                if (header == null) { await SendNotFound(ctx, "Blocked header not found").ConfigureAwait(false); return; }

                await SendOk(ctx, SetBlockedHeaderSource(header)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task DeleteBlockedHeaderAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                if (!Int32.TryParse(idStr, out int id)) { await SendBadRequest(ctx, "Invalid ID").ConfigureAwait(false); return; }

                BlockedHeader? existing = await _Client.BlockedHeaders.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "Blocked header not found").ConfigureAwait(false); return; }
                if (await RefuseSettingsFileAsync(ctx, IsSettingsFileBlockedHeader, existing.HeaderName, ApiErrorEnum.SettingsFileBlockedHeader).ConfigureAwait(false)) return;

                await _Client.BlockedHeaders.DeleteByIdAsync(id, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "deleted blocked header " + existing.Id);
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-Users

        private async Task GetUsersAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<UserEnumerationQuery, UserMaster>(ctx, _Client.Users.EnumerateAsync).ConfigureAwait(false);
        }

        private async Task CreateUserAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot create resources").ConfigureAwait(false); return; }

                UserMaster? user = await ReadBody<UserMaster>(ctx).ConfigureAwait(false);
                if (user == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }
                if (user.IsAdmin && !await RequireAdminRightsAsync(ctx, "create administrators").ConfigureAwait(false)) return;
                ClearPasswordFields(user);

                UserMaster created = await _Client.Users.CreateAsync(user, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "created user " + created.Username);
                CredentialsChanged?.Invoke();
                await SendCreated(ctx, created).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetUserAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? guidStr = ctx.Request.Url.Parameters["guid"];
                if (!Guid.TryParse(guidStr, out Guid guid)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }

                UserMaster? user = await _Client.Users.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (user == null) { await SendNotFound(ctx, "User not found").ConfigureAwait(false); return; }

                await SendOk(ctx, user).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task UpdateUserAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot update resources").ConfigureAwait(false); return; }

                string? guidStr = ctx.Request.Url.Parameters["guid"];
                if (!Guid.TryParse(guidStr, out Guid guid)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }

                UserMaster? user = await ReadBody<UserMaster>(ctx).ConfigureAwait(false);
                if (user == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }

                if (!await _Client.Users.ExistsByGuidAsync(guid, ctx.Token).ConfigureAwait(false)) { await SendNotFound(ctx, "User not found").ConfigureAwait(false); return; }

                user.GUID = guid;
                if ((user.IsAdmin || await IsAdminUserAsync(ctx, guid).ConfigureAwait(false))
                    && !await RequireAdminRightsAsync(ctx, "grant administrator rights or change an administrator").ConfigureAwait(false)) return;
                await PreservePasswordFieldsAsync(user, ctx.Token).ConfigureAwait(false);
                UserMaster updated = await _Client.Users.UpdateAsync(user, ctx.Token).ConfigureAwait(false);
                if (!updated.Active) EndUserSessions(updated.GUID, "deactivated");
                _Logging.Info(_Header + "updated user " + updated.Username);
                CredentialsChanged?.Invoke();
                await SendOk(ctx, updated).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task DeleteUserAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                string? guidStr = ctx.Request.Url.Parameters["guid"];
                if (!Guid.TryParse(guidStr, out Guid guid)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }

                UserMaster? existing = await _Client.Users.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (existing == null) { await SendNotFound(ctx, "User not found").ConfigureAwait(false); return; }
                if (existing.IsAdmin && !await RequireAdminRightsAsync(ctx, "delete an administrator").ConfigureAwait(false)) return;

                await _Client.Users.DeleteByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                EndUserSessions(guid, "deleted");
                _Logging.Info(_Header + "deleted user " + existing.Username);
                CredentialsChanged?.Invoke();
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-Credentials

        private async Task GetCredentialsAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<CredentialEnumerationQuery, Credential>(ctx, _Client.Credentials.EnumerateAsync).ConfigureAwait(false);
        }

        private async Task CreateCredentialAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot create resources").ConfigureAwait(false); return; }

                Credential? credential = await ReadBody<Credential>(ctx).ConfigureAwait(false);
                if (credential == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }
                List<string> credentialProblems = PolicyValidator.ValidateCredential(credential.ApiKeyEndpoints);
                if (credentialProblems.Count > 0) { await SendBadRequest(ctx, "Invalid credential: " + String.Join("; ", credentialProblems)).ConfigureAwait(false); return; }

                if (!await _Client.Users.ExistsByGuidAsync(credential.UserGUID, ctx.Token).ConfigureAwait(false))
                {
                    await SendBadRequest(ctx, "User '" + credential.UserGUID + "' does not exist").ConfigureAwait(false);
                    return;
                }

                if (await IsAdminUserAsync(ctx, credential.UserGUID).ConfigureAwait(false)
                    && !await RequireAdminRightsAsync(ctx, "create credentials for an administrator").ConfigureAwait(false)) return;

                Credential created = await _Client.Credentials.CreateAsync(credential, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "created credential " + created.GUID);
                CredentialsChanged?.Invoke();
                await SendCreated(ctx, created).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetCredentialAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? guidStr = ctx.Request.Url.Parameters["guid"];
                if (!Guid.TryParse(guidStr, out Guid guid)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }

                Credential? credential = await _Client.Credentials.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (credential == null) { await SendNotFound(ctx, "Credential not found").ConfigureAwait(false); return; }

                await SendOk(ctx, credential).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task UpdateCredentialAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot update resources").ConfigureAwait(false); return; }

                string? guidStr = ctx.Request.Url.Parameters["guid"];
                if (!Guid.TryParse(guidStr, out Guid guid)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }

                Credential? existingCredential = await _Client.Credentials.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (existingCredential == null) { await SendNotFound(ctx, "Credential not found").ConfigureAwait(false); return; }

                Credential? credential = ReadCredentialUpdate(ctx);
                if (credential == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }
                List<string> credentialProblems = PolicyValidator.ValidateCredential(credential.ApiKeyEndpoints);
                if (credentialProblems.Count > 0) { await SendBadRequest(ctx, "Invalid credential: " + String.Join("; ", credentialProblems)).ConfigureAwait(false); return; }
                if (!await _Client.Users.ExistsByGuidAsync(credential.UserGUID, ctx.Token).ConfigureAwait(false))
                {
                    await SendBadRequest(ctx, "User '" + credential.UserGUID + "' does not exist").ConfigureAwait(false);
                    return;
                }

                if ((await IsAdminUserAsync(ctx, existingCredential.UserGUID).ConfigureAwait(false) || await IsAdminUserAsync(ctx, credential.UserGUID).ConfigureAwait(false))
                    && !await RequireAdminRightsAsync(ctx, "change the credentials of an administrator").ConfigureAwait(false)) return;

                credential.GUID = guid;
                PreserveCredentialToken(credential, existingCredential);
                Credential updated = await _Client.Credentials.UpdateAsync(credential, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "updated credential " + updated.GUID);
                CredentialsChanged?.Invoke();
                await SendOk(ctx, updated).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task DeleteCredentialAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                string? guidStr = ctx.Request.Url.Parameters["guid"];
                if (!Guid.TryParse(guidStr, out Guid guid)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }

                Credential? credential = await _Client.Credentials.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (credential == null) { await SendNotFound(ctx, "Credential not found").ConfigureAwait(false); return; }

                if (await IsAdminUserAsync(ctx, credential.UserGUID).ConfigureAwait(false)
                    && !await RequireAdminRightsAsync(ctx, "delete the credentials of an administrator").ConfigureAwait(false)) return;

                await _Client.Credentials.DeleteByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "deleted credential " + credential.GUID);
                CredentialsChanged?.Invoke();
                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task RegenerateCredentialAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot update resources").ConfigureAwait(false); return; }

                string? guidStr = ctx.Request.Url.Parameters["guid"];
                if (!Guid.TryParse(guidStr, out Guid guid)) { await SendBadRequest(ctx, "Invalid GUID").ConfigureAwait(false); return; }

                Credential? credential = await _Client.Credentials.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                if (credential == null) { await SendNotFound(ctx, "Credential not found").ConfigureAwait(false); return; }

                if (await IsAdminUserAsync(ctx, credential.UserGUID).ConfigureAwait(false)
                    && !await RequireAdminRightsAsync(ctx, "regenerate the credentials of an administrator").ConfigureAwait(false)) return;

                Credential updated = await _Client.Credentials.RegenerateBearerTokenAsync(guid, ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "regenerated credential " + updated.GUID);
                CredentialsChanged?.Invoke();
                await SendOk(ctx, updated).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-RequestHistory

        private async Task GetRequestHistoryAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<RequestHistoryEnumerationQuery, Models.RequestHistory>(ctx, EnumerateHistoryAsync).ConfigureAwait(false);
        }

        private async Task<EnumerationResult<Models.RequestHistory>> EnumerateHistoryAsync(RequestHistoryEnumerationQuery query, CancellationToken token)
        {
            // Endpoint and origin GUIDs are derived from identifiers. Resolve them against the live configuration
            // first, which also covers resources defined only in the configuration file; the database layer
            // resolves any that remain.
            if (query.EndpointGUID.HasValue && _SwitchboardSettings?.Endpoints != null)
            {
                ApiEndpoint? endpoint = _SwitchboardSettings.Endpoints.FirstOrDefault(e => DeterministicGuid.FromString(e.Identifier) == query.EndpointGUID.Value);
                if (endpoint != null && (query.EndpointIdentifier == null || String.Equals(query.EndpointIdentifier, endpoint.Identifier, StringComparison.Ordinal)))
                {
                    query.EndpointIdentifier = endpoint.Identifier;
                    query.EndpointGUID = null;
                }
            }

            if (query.OriginGUID.HasValue && _SwitchboardSettings?.Origins != null)
            {
                OriginServer? origin = _SwitchboardSettings.Origins.FirstOrDefault(o => DeterministicGuid.FromString(o.Identifier) == query.OriginGUID.Value);
                if (origin != null && (query.OriginIdentifier == null || String.Equals(query.OriginIdentifier, origin.Identifier, StringComparison.Ordinal)))
                {
                    query.OriginIdentifier = origin.Identifier;
                    query.OriginGUID = null;
                }
            }

            return await _Client.RequestHistory.EnumerateAsync(query, token).ConfigureAwait(false);
        }

        private async Task GetHistoryByIdAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                Models.RequestHistory? history = null;

                // Try GUID first, then numeric ID
                if (Guid.TryParse(idStr, out Guid guid))
                {
                    history = await _Client.RequestHistory.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                }
                else if (Int64.TryParse(idStr, out long id))
                {
                    history = await _Client.RequestHistory.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                }
                else
                {
                    await SendBadRequest(ctx, "Invalid ID or GUID").ConfigureAwait(false);
                    return;
                }

                if (history == null) { await SendNotFound(ctx, "History record not found").ConfigureAwait(false); return; }

                await SendOk(ctx, history).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task DeleteHistoryAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];

                // Try GUID first, then numeric ID
                if (Guid.TryParse(idStr, out Guid guid))
                {
                    await _Client.RequestHistory.DeleteByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                }
                else if (Int64.TryParse(idStr, out long id))
                {
                    await _Client.RequestHistory.DeleteByIdAsync(id, ctx.Token).ConfigureAwait(false);
                }
                else
                {
                    await SendBadRequest(ctx, "Invalid ID or GUID").ConfigureAwait(false);
                    return;
                }

                await SendNoContent(ctx).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task RunHistoryCleanupAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                // Get optional days parameter
                int days = Int32.TryParse(ctx.Request.Query.Elements["days"], out int daysVal) ? daysVal : 0;

                int deleted = 0;
                if (days > 0)
                {
                    DateTime cutoff = DateTime.UtcNow.AddDays(-days);
                    deleted = await _Client.RequestHistory.DeleteOlderThanAsync(cutoff, ctx.Token).ConfigureAwait(false);
                }

                await SendOk(ctx, new { deletedRecords = deleted }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetHistoryStatsAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                long totalCount = await _Client.RequestHistory.CountAsync(ctx.Token).ConfigureAwait(false);
                long failedCount = await _Client.RequestHistory.CountFailedAsync(ctx.Token).ConfigureAwait(false);

                await SendOk(ctx, new
                {
                    totalRequests = totalCount,
                    failedRequests = failedCount,
                    successRate = totalCount > 0 ? Math.Round((double)(totalCount - failedCount) / totalCount * 100, 2) : 0
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-TimeSeries

        private async Task GetHistoryTimeSeriesAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                await SendTimeSeriesAsync(ctx, (aggregator, token) => _Client.RequestHistory.FillTimeSeriesAsync(aggregator, token)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // Reads the window (start, end, intervalMinutes) from the query string, lets fill add the window's rows to the
        // aggregator, and sends the buckets. Answers 400 for a bad window. The caller authorizes and catches.
        private Task SendTimeSeriesAsync(HttpContextBase ctx, Func<TimeSeriesAggregator, CancellationToken, Task> fill)
        {
            return SendTimeSeriesAsync(ctx, null, async (aggregator, token) =>
            {
                await fill(aggregator, token).ConfigureAwait(false);
                return 0;
            });
        }

        // As above; when extraName is set, the count fill returns is sent under that name, after intervalMinutes.
        private async Task SendTimeSeriesAsync(HttpContextBase ctx, string? extraName, Func<TimeSeriesAggregator, CancellationToken, Task<long>> fill)
        {
            string? startStr = ctx.Request.Query.Elements["start"];
            string? endStr = ctx.Request.Query.Elements["end"];

            DateTime end;
            DateTime start;

            if (!String.IsNullOrEmpty(endStr))
            {
                if (!TryParseUtc(endStr, out end)) { await SendBadRequest(ctx, "Invalid 'end' timestamp").ConfigureAwait(false); return; }
            }
            else
            {
                end = DateTime.UtcNow;
            }

            if (!String.IsNullOrEmpty(startStr))
            {
                if (!TryParseUtc(startStr, out start)) { await SendBadRequest(ctx, "Invalid 'start' timestamp").ConfigureAwait(false); return; }
            }
            else
            {
                start = end.AddHours(-24);
            }

            if (start >= end) { await SendBadRequest(ctx, "'start' must be earlier than 'end'").ConfigureAwait(false); return; }

            string? intervalStr = ctx.Request.Query.Elements["intervalMinutes"];
            int intervalMinutes = 60;
            if (!String.IsNullOrEmpty(intervalStr) && !Int32.TryParse(intervalStr, out intervalMinutes))
            {
                await SendBadRequest(ctx, "Invalid 'intervalMinutes': '" + intervalStr + "' is not an integer.").ConfigureAwait(false);
                return;
            }
            if (intervalMinutes < 1) intervalMinutes = 1;

            long bucketCount = TimeSeriesAggregator.CountBuckets(start, end, intervalMinutes);
            if (bucketCount > TimeSeriesAggregator.MaxBuckets)
            {
                await SendBadRequest(ctx, "The range and 'intervalMinutes' would produce " + bucketCount + " buckets; the maximum is "
                    + TimeSeriesAggregator.MaxBuckets + ". Use a shorter range or a larger interval.").ConfigureAwait(false);
                return;
            }

            // Timestamps are stored as UTC, so query and bucket entirely in UTC: no local-time conversion,
            // which is fragile across host/container time zones. The database counts the rows per bucket
            // (one grouped query over the timestamp index), so no rows are read into memory.
            TimeSeriesAggregator aggregator = new TimeSeriesAggregator(start, end, intervalMinutes);
            long extra = await fill(aggregator, ctx.Token).ConfigureAwait(false);

            List<TimeSeriesBucket> buckets = aggregator.Build();

            // Project buckets with camelCase field names so the entire timeseries payload is
            // consistently camelCase (matching the wrapper below and the dashboard chart, which
            // reads bucket.total / bucket.success / bucket.bucketStartUtc). Serializing the
            // TimeSeriesBucket model directly would emit PascalCase (Total, Success,
            // BucketStartUtc), which the chart reads as undefined and renders as an empty graph.
            Dictionary<string, object> response = new Dictionary<string, object>
            {
                ["startUtc"] = start.ToString("o"),
                ["endUtc"] = end.ToString("o"),
                ["intervalMinutes"] = intervalMinutes
            };
            if (extraName != null) response[extraName] = extra;
            response["buckets"] = buckets.Select(b => new
            {
                bucketStartUtc = b.BucketStartUtc.ToString("o"),
                total = b.Total,
                success = b.Success,
                failure = b.Failure,
                avgDurationMs = b.AvgDurationMs
            }).ToList();
            await SendOk(ctx, response).ConfigureAwait(false);
        }

        /// <summary>
        /// Aggregate request history rows into fixed-width, zero-filled time buckets. Pure function
        /// with no I/O so it can be unit tested. Rows outside [<paramref name="start"/>,
        /// <paramref name="end"/>) are ignored. Each row is bucketed by flooring its
        /// <c>TimestampUtc</c> to the interval boundary measured from <paramref name="start"/>.
        /// The management API streams rows through <see cref="TimeSeriesAggregator"/> directly.
        /// </summary>
        /// <param name="rows">Request history rows to aggregate. Null is treated as empty.</param>
        /// <param name="start">Inclusive window start (UTC).</param>
        /// <param name="end">Exclusive window end (UTC).</param>
        /// <param name="intervalMinutes">Bucket width in minutes. Values below 1 are treated as 1.</param>
        /// <returns>Ordered list of buckets covering the window; empty buckets are zero-filled.</returns>
        public static List<TimeSeriesBucket> BuildTimeSeries(
            IEnumerable<Models.RequestHistory>? rows,
            DateTime start,
            DateTime end,
            int intervalMinutes)
        {
            TimeSeriesAggregator aggregator = new TimeSeriesAggregator(start, end, intervalMinutes);
            if (rows != null)
            {
                foreach (Models.RequestHistory row in rows) aggregator.Add(row);
            }
            return aggregator.Build();
        }

        private static async Task<List<T>> LoadAllAsync<TQuery, T>(
            Func<TQuery, CancellationToken, Task<EnumerationResult<T>>> fetch,
            CancellationToken token) where TQuery : EnumerationQuery, new()
        {
            List<T> items = new List<T>();
            await foreach (T item in EnumerationPager.WalkAsync(fetch, EnumerationPager.CreationOrder<TQuery>(), token).ConfigureAwait(false))
                items.Add(item);
            return items;
        }

        private static bool TryParseUtc(string value, out DateTime result)
        {
            // Query values can arrive percent-encoded (e.g. the ':' in an ISO timestamp sent as %3A by
            // URLSearchParams), so decode before parsing. UnescapeDataString is a no-op on values that
            // are already decoded, so this is safe regardless of how the query was delivered.
            if (!String.IsNullOrEmpty(value)) value = Uri.UnescapeDataString(value);

            return DateTime.TryParse(
                value,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                out result);
        }

        #endregion

        #region Private-Methods-Settings

        private async Task GetSettingsAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                if (_SwitchboardSettings == null)
                {
                    await SendBadRequest(ctx, "Global settings are not available in this deployment").ConfigureAwait(false);
                    return;
                }

                SettingsResponse view = BuildSettingsView();

                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.Send(SerializeSettingsView(view)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task UpdateSettingsAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot update settings").ConfigureAwait(false); return; }
                // The settings hold the admin token, the database, and the addresses other secrets are sent to (7.4.1).
                if (!await RequireAdminRightsAsync(ctx, "update settings").ConfigureAwait(false)) return;

                if (_SwitchboardSettings == null)
                {
                    await SendBadRequest(ctx, "Global settings are not available in this deployment").ConfigureAwait(false);
                    return;
                }

                if (SettingsFileDisabled)
                {
                    await SendError(ctx, 409, ApiErrorEnum.SettingsFileDisabled,
                        "This instance runs embedded with no settings file (SwitchboardHostOptions.SettingsFilePath is null), so settings cannot be saved "
                            + "through the API: a restart would discard them. The embedding application sets them in code.").ConfigureAwait(false);
                    return;
                }

                SwitchboardSettings? incoming = await ReadBody<SwitchboardSettings>(ctx).ConfigureAwait(false);
                if (incoming == null) { await SendBadRequest(ctx, "Invalid request body").ConfigureAwait(false); return; }

                // A body that leaves out the admin token, the database, or the TCP session history keeps the current ones
                // (7.4.1): their defaults are the public token "sbadmin" and another database.
                if (!BodySectionHas(ctx, "Management", "AdminToken")) incoming.Management.AdminToken = MaskValue;
                if (!BodyHasProperty(ctx, "Database")) incoming.Database = _SwitchboardSettings.Database;
                if (!BodyHasProperty(ctx, "TcpSessionHistory")) incoming.TcpSessionHistory = _SwitchboardSettings.TcpSessionHistory;

                // GET /settings omits BlockedHeaders (it is enumerated through /headers), so a read-modify-write
                // round trip must not clear it: the list is replaced only when the body includes it.
                bool replaceBlockedHeaders = BodyHasProperty(ctx, "BlockedHeaders");

                List<string> settingsProblems = PolicyValidator.ValidateGlobal(incoming.Forwarding, incoming.Cors, incoming.ErrorResponses);
                settingsProblems.AddRange(PolicyValidator.ValidateAcme(incoming.Acme));
                RestoreAcmeDnsSecrets(incoming.Acme, _SwitchboardSettings.Acme);
                settingsProblems.AddRange(PolicyValidator.ValidateAcmeDns(incoming.Acme, HostDnsProvider));

                // Listener changes take effect at the next restart, so an invalid set is rejected now rather than at startup,
                // with the same rules (and, for a replaced list, the same "endpoints but no HTTP listener" check) as startup.
                // The issues also go back as the error's Context, so a client can show each one at its field.
                bool replaceListeners = BodyHasProperty(ctx, "Listeners");
                bool replaceWebserver = BodyHasProperty(ctx, "Webserver");
                ManagementSettings effectiveManagement = EffectiveManagementBind(incoming.Management);
                List<ListenerValidationIssue> listenerIssues = new List<ListenerValidationIssue>();
                // ListenerRenames (not part of the settings tree) says which new listener Ids are renamed listeners, so
                // the stored references to them follow (L4.4c).
                List<ListenerRename>? renameBody = ReadListenerRenames(ctx);
                if (renameBody == null) { await SendBadRequest(ctx, "Invalid settings: ListenerRenames must be a list of { \"From\": ..., \"To\": ... } objects").ConfigureAwait(false); return; }
                if (replaceListeners) listenerIssues.AddRange(RestoreListenerPasswords(incoming.Listeners, renameBody));
                ListenersSettings effectiveListeners = replaceListeners ? incoming.Listeners : _SwitchboardSettings.Listeners;
                listenerIssues.AddRange(ListenerValidator.Validate(effectiveListeners, effectiveManagement));
                listenerIssues.AddRange(ListenerValidator.ValidateHistoryRedaction(
                    replaceListeners ? incoming.Listeners : null,
                    RequestHistoryBodyHas(ctx, "Redaction") ? incoming.RequestHistory : null));
                if (replaceListeners)
                {
                    ListenerValidationIssue? noListeners = ListenerValidator.CheckHttpListenersPresent(effectiveListeners, _SwitchboardSettings.Endpoints.Count);
                    if (noListeners != null) listenerIssues.Add(noListeners);
                }
                listenerIssues.AddRange(ListenerValidator.ValidateRenames(_SwitchboardSettings.Listeners, replaceListeners ? incoming.Listeners : null, renameBody));
                // The Prometheus scrape endpoint (v7.4.0) is served on the management listener; its warnings do not refuse
                // the update.
                listenerIssues.AddRange(Switchboard.Core.Settings.PrometheusSettingsValidator
                    .Validate(incoming.Telemetry, MergedManagementForPrometheus(incoming.Management), incoming.OpenApi)
                    .FindAll(i => !i.IsWarning));
                // Per-name certificates (7.4.0): saved for the next start; errors refuse the update, warnings do not.
                bool replaceCertificates = BodyHasProperty(ctx, "Certificates");
                if (replaceCertificates)
                    listenerIssues.AddRange(Switchboard.Core.Settings.CertificatesSettingsValidator
                        .Validate(incoming.Certificates, incoming.Acme, HostOnDemandGate)
                        .FindAll(i => !i.IsWarning));
                // Scripts run with the permissions of the server, so only the settings file can change them (7.5.0). A body
                // that repeats what GET /settings returned is accepted.
                if (BodyHasProperty(ctx, "Scripting") && !IsCurrentScripting(incoming.Scripting))
                    settingsProblems.Add("Scripting can be changed only in the settings file");
                foreach (ListenerValidationIssue issue in listenerIssues)
                    settingsProblems.Add(issue.Code + ": " + issue.Message);
                if (settingsProblems.Count > 0)
                {
                    List<object>? context = null;
                    if (listenerIssues.Count > 0)
                    {
                        context = listenerIssues.Select(issue => (object)new
                        {
                            code = issue.Code,
                            message = issue.Message,
                            listener = issue.ListenerId,
                            field = issue.Field
                        }).ToList();
                    }
                    await SendBadRequest(ctx, "Invalid settings: " + String.Join("; ", settingsProblems), context).ConfigureAwait(false);
                    return;
                }

                // A rename that leaves its Id as it was changes nothing. One that cannot be applied (see
                // FindListenerRenameConflictsAsync) is refused before anything changes.
                List<ListenerRename> renames = renameBody.Where(r => !String.Equals(r.From, r.To, StringComparison.Ordinal)).ToList();
                if (renames.Count > 0)
                {
                    List<ListenerValidationIssue> conflicts = await FindListenerRenameConflictsAsync(renames, ctx.Token).ConfigureAwait(false);
                    if (conflicts.Count > 0)
                    {
                        List<object> context = conflicts.Select(issue => (object)new
                        {
                            code = issue.Code,
                            message = issue.Message,
                            listener = issue.ListenerId,
                            field = issue.Field
                        }).ToList();
                        SwitchboardApiErrorResponse conflict = new SwitchboardApiErrorResponse(
                            ApiErrorEnum.Conflict, context, String.Join("; ", conflicts.Select(c => c.Code + ": " + c.Message)));
                        ctx.Response.StatusCode = 409;
                        ctx.Response.ContentType = "application/json";
                        await ctx.Response.Send(JsonSerializer.Serialize(conflict, _JsonOptions)).ConfigureAwait(false);
                        return;
                    }
                }

                ListenersSettings previousListeners = _SwitchboardSettings.Listeners;
                // The settings file as it was, so a failed rename can put the file's own endpoints back as they were.
                string? fileBefore = renames.Count > 0 && HasSettingsFile() ? File.ReadAllText(_SettingsFilePath!) : null;
                ApplySettings(incoming, replaceBlockedHeaders, replaceListeners, replaceWebserver, RequestHistoryBodyHas(ctx, "Redaction"), replaceCertificates);
                // Shutdown settings are read when a shutdown starts, so they apply at once; replaced only when the body
                // includes them, so a client that omits them cannot reset them.
                if (BodyHasProperty(ctx, "Shutdown")) _SwitchboardSettings.Shutdown = incoming.Shutdown;
                // The hook buffer budget is read when the daemon starts: stored now, applied after a restart. Replaced only
                // when the body includes it, so a client that omits it cannot reset it.
                if (BodyHasProperty(ctx, "HookBuffers")) _SwitchboardSettings.HookBuffers = incoming.HookBuffers;
                // Management history settings are read on every management request, so they apply at once. They are
                // copied onto the live object the recorder holds, and only when the body includes them.
                if (BodyHasProperty(ctx, "ManagementHistory")) ApplyManagementHistory(incoming.ManagementHistory);
                // Analytics settings are copied onto the live object the recorder, flush loop, and query service hold;
                // InstanceId and RecorderStripes are stored for the next start.
                if (BodyHasProperty(ctx, "Analytics")) ApplyAnalytics(incoming.Analytics);

                List<ListenerRenameResult>? renamed = null;
                if (renames.Count > 0)
                {
                    // The stored references change in one transaction that commits only once the settings file holding
                    // the renamed listeners, with the references in its own endpoints and TCP endpoints renamed too, is
                    // written. If either fails, the references are rolled back and the previous listeners and the file's
                    // own endpoints restored (and written back).
                    try
                    {
                        renamed = await _Client.Database.RenameListenerReferencesAsync(renames, () => PersistSettings(true, renames), ctx.Token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        _SwitchboardSettings.Listeners = previousListeners;
                        PersistSettings(false, null, fileBefore);
                        _Logging.Warn(_Header + "listener rename failed; listeners and endpoint references left as they were");
                        throw;
                    }

                    // The running listeners keep their identifiers until a restart: let them answer to the new ones now.
                    _ListenerAliases.Apply(renames);

                    foreach (ListenerRenameResult result in renamed)
                    {
                        _Logging.Info(_Header + "listener '" + result.From + "' renamed to '" + result.To + "': "
                            + result.EndpointsUpdated + " endpoint(s) and " + result.TcpEndpointsUpdated + " TCP endpoint(s) updated");
                    }
                }
                else
                {
                    PersistSettings();
                }

                _Logging.Info(_Header + "settings updated");
                SettingsApplied?.Invoke();

                SettingsResponse view = BuildSettingsView();
                if (renamed != null) view.ListenerRenames = renamed;

                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.Send(SerializeSettingsView(view)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // The settings response leaves out the unbounded configuration lists: Endpoints, Origins, BlockedHeaders, and
        // TcpEndpoints are enumerated through /endpoints, /origins, /headers, and /tcp-endpoints instead.
        private static string SerializeSettingsView(SettingsResponse view)
        {
            System.Text.Json.Nodes.JsonNode? node = JsonSerializer.SerializeToNode(view, _JsonOptions);
            if (node is System.Text.Json.Nodes.JsonObject obj)
            {
                obj.Remove(nameof(SwitchboardSettings.Endpoints));
                obj.Remove(nameof(SwitchboardSettings.Origins));
                obj.Remove(nameof(SwitchboardSettings.BlockedHeaders));
                obj.Remove(nameof(SwitchboardSettings.TcpEndpoints));
            }
            return node == null ? "{}" : node.ToJsonString(_JsonOptions);
        }

        private static bool BodyHasProperty(HttpContextBase ctx, string name)
        {
            byte[]? data = ctx.Request.DataAsBytes;
            if (data == null || data.Length < 1) return false;
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(data))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                    foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                    {
                        if (String.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
            }
            catch (JsonException)
            {
                return false;
            }
            return false;
        }

        // Whether the body's RequestHistory object includes a property. RequestHistory.Redaction (v7.4.0) is replaced only
        // when the body includes it, so a client that does not know it cannot clear the rules.
        private static bool RequestHistoryBodyHas(HttpContextBase ctx, string name)
        {
            byte[]? data = ctx.Request.DataAsBytes;
            if (data == null || data.Length < 1) return false;
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(data))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                    foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                    {
                        if (!String.Equals(p.Name, "RequestHistory", StringComparison.OrdinalIgnoreCase)) continue;
                        if (p.Value.ValueKind != JsonValueKind.Object) return false;
                        foreach (JsonProperty inner in p.Value.EnumerateObject())
                        {
                            if (String.Equals(inner.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
                        }
                    }
                }
            }
            catch (JsonException)
            {
                return false;
            }
            return false;
        }

        // Build the settings response as a strongly-typed view: an independent copy of the live
        // settings (via a serialize/deserialize round-trip so the live object is never mutated) with
        // secrets masked and the restart/runtime metadata attached.
        private SettingsResponse BuildSettingsView()
        {
            string json = JsonSerializer.Serialize(_SwitchboardSettings, _JsonOptions);
            SettingsResponse view = JsonSerializer.Deserialize<SettingsResponse>(json, _JsonOptions)
                ?? new SettingsResponse();

            if (view.Database != null && !String.IsNullOrEmpty(view.Database.Password))
                view.Database.Password = MaskValue;

            if (view.Management != null && !String.IsNullOrEmpty(view.Management.AdminToken))
                view.Management.AdminToken = MaskValue;

            if (view.Management != null && !String.IsNullOrEmpty(view.Management.SecretEncryptionKey))
                view.Management.SecretEncryptionKey = MaskValue;

            if (view.Telemetry != null && view.Telemetry.Otlp != null && !String.IsNullOrEmpty(view.Telemetry.Otlp.Headers))
                view.Telemetry.Otlp.Headers = MaskValue;

            if (!String.IsNullOrEmpty(view.AffinityCookieSecret))
                view.AffinityCookieSecret = MaskValue;

            if (view.RequestHistory != null && !String.IsNullOrEmpty(view.RequestHistory.Redaction.HashKey))
                view.RequestHistory.Redaction.HashKey = MaskValue;

            if (view.ResponseCache != null && !String.IsNullOrEmpty(view.ResponseCache.Redis.Password))
                view.ResponseCache.Redis.Password = MaskValue;

            if (view.Acme != null && !String.IsNullOrEmpty(view.Acme.ExternalAccountHmacKey))
                view.Acme.ExternalAccountHmacKey = MaskValue;
            MaskAcmeDnsSecrets(view.Acme);

            if (view.SharedState != null && !String.IsNullOrEmpty(view.SharedState.Redis.Password))
                view.SharedState.Redis.Password = MaskValue;

            if (view.SharedState != null && !String.IsNullOrEmpty(view.SharedState.PepperX.Password))
                view.SharedState.PepperX.Password = MaskValue;

            if (view.Scripting != null) MaskScriptingVariables(view.Scripting);

            // Certificate passwords of the management listener, the deprecated Webserver section, and every HTTP listener.
            if (view.Management != null) MaskPfxPassword(view.Management.Ssl);
            if (view.Webserver != null) MaskPfxPassword(view.Webserver.Ssl);
            if (view.Listeners != null)
            {
                foreach (HttpListenerSettings listener in view.Listeners.Http.Where(l => l != null))
                    MaskPfxPassword(listener.Ssl);
            }

            view.RestartRequiredSettings = _RestartRequiredSettings;
            view.RuntimeEditableSettings = _RuntimeEditableSettings;
            DescribeHostStores(view);
            return view;
        }

        private void ApplyAnalytics(AnalyticsSettings incoming)
        {
            AnalyticsSettings live = _SwitchboardSettings!.Analytics;
            live.Enable = incoming.Enable;
            live.InstanceId = incoming.InstanceId;
            live.FlushIntervalSeconds = incoming.FlushIntervalSeconds;
            live.SampleIntervalSeconds = incoming.SampleIntervalSeconds;
            live.MinuteRetentionHours = incoming.MinuteRetentionHours;
            live.QuarterHourRetentionDays = incoming.QuarterHourRetentionDays;
            live.HourRetentionDays = incoming.HourRetentionDays;
            live.SixHourRetentionDays = incoming.SixHourRetentionDays;
            live.MaxSeries = incoming.MaxSeries;
            live.RecorderStripes = incoming.RecorderStripes;
            live.ExcludePaths = new List<string>(incoming.ExcludePaths);
            live.SlowRequestThresholdMs = incoming.SlowRequestThresholdMs;
            live.SlowRequestMaxPerMinute = incoming.SlowRequestMaxPerMinute;
            live.SlowRequestRetentionDays = incoming.SlowRequestRetentionDays;
            live.CaptureClients = incoming.CaptureClients;
            live.LargeBodyThresholdBytes = incoming.LargeBodyThresholdBytes;
            Analytics?.ApplySettings();
        }

        private void ApplyManagementHistory(ManagementHistorySettings incoming)
        {
            ManagementHistorySettings live = _SwitchboardSettings!.ManagementHistory;
            live.Enable = incoming.Enable;
            live.RetentionDays = incoming.RetentionDays;
            live.ExcludePaths = new List<string>(incoming.ExcludePaths);
            live.CaptureWriteRequestBodies = incoming.CaptureWriteRequestBodies;
            live.MaxRequestBodySize = incoming.MaxRequestBodySize;
        }

        /// <summary>
        /// Apply an incoming settings tree onto the live settings object. Runtime-editable fields are
        /// mutated in place on the existing sub-objects (so services holding references see the change);
        /// restart-required sections are replaced by reference (they take effect only after a restart,
        /// but the new values are reflected on subsequent reads and persisted). Masked secrets in the
        /// incoming payload are preserved from the existing stored values.
        /// </summary>
        private void ApplySettings(SwitchboardSettings incoming, bool replaceBlockedHeaders, bool replaceListeners, bool replaceWebserver, bool replaceRedaction, bool replaceCertificates = false)
        {
            SwitchboardSettings live = _SwitchboardSettings!;

            // ---- Logging (MinimumSeverity, ConsoleLogging, EnableColors hot-swap) ----
            live.Logging.Servers = incoming.Logging.Servers;
            live.Logging.LogDirectory = incoming.Logging.LogDirectory;
            live.Logging.LogFilename = incoming.Logging.LogFilename;
            live.Logging.ConsoleLogging = incoming.Logging.ConsoleLogging;
            live.Logging.EnableColors = incoming.Logging.EnableColors;
            live.Logging.MinimumSeverity = incoming.Logging.MinimumSeverity;

            _Logging.Settings.MinimumSeverity = (Severity)incoming.Logging.MinimumSeverity;
            // Skip the interactive-terminal check (it fails in containers); see SwitchboardDaemon.
            _Logging.Settings.DetectConsole = false;
            _Logging.Settings.EnableConsole = incoming.Logging.ConsoleLogging;
            _Logging.Settings.EnableColors = incoming.Logging.EnableColors;

            // ---- RequestHistory (capture flags hot-swap) ----
            live.RequestHistory.Enable = incoming.RequestHistory.Enable;
            live.RequestHistory.CaptureRequestBody = incoming.RequestHistory.CaptureRequestBody;
            live.RequestHistory.CaptureResponseBody = incoming.RequestHistory.CaptureResponseBody;
            live.RequestHistory.CaptureRequestHeaders = incoming.RequestHistory.CaptureRequestHeaders;
            live.RequestHistory.CaptureResponseHeaders = incoming.RequestHistory.CaptureResponseHeaders;
            live.RequestHistory.MaxRequestBodySize = incoming.RequestHistory.MaxRequestBodySize;
            live.RequestHistory.MaxResponseBodySize = incoming.RequestHistory.MaxResponseBodySize;
            live.RequestHistory.RetentionDays = incoming.RequestHistory.RetentionDays;
            live.RequestHistory.MaxRecords = incoming.RequestHistory.MaxRecords;
            live.RequestHistory.CleanupIntervalSeconds = incoming.RequestHistory.CleanupIntervalSeconds;
            if (replaceRedaction)
            {
                // Redaction rules hot-swap (read when each record is built). A masked hash key keeps the stored key.
                RequestHistoryRedactionSettings redaction = incoming.RequestHistory.Redaction;
                if (String.Equals(redaction.HashKey, MaskValue, StringComparison.Ordinal))
                    redaction.HashKey = live.RequestHistory.Redaction.HashKey;
                live.RequestHistory.Redaction = redaction;
            }

            // ---- TcpSessionHistory (hot-swap; read per connection and per cleanup) ----
            live.TcpSessionHistory.Enable = incoming.TcpSessionHistory.Enable;
            live.TcpSessionHistory.RetentionDays = incoming.TcpSessionHistory.RetentionDays;

            // ---- BlockedHeaders (hot-swap; mutate list in place) ----
            if (replaceBlockedHeaders)
            {
                live.BlockedHeaders.Clear();
                if (incoming.BlockedHeaders != null) live.BlockedHeaders.AddRange(incoming.BlockedHeaders);
            }

            // ---- Management (mutate in place; keep AdminToken when masked) ----
            live.Management.Enable = incoming.Management.Enable;
            live.Management.BasePath = incoming.Management.BasePath;
            live.Management.RequireAuthentication = incoming.Management.RequireAuthentication;
            if (!String.Equals(incoming.Management.AdminToken, MaskValue, StringComparison.Ordinal))
                live.Management.AdminToken = incoming.Management.AdminToken;
            live.Management.SessionLifetimeMinutes = incoming.Management.SessionLifetimeMinutes;
            // Restart required. Only the bind settings the body sets are changed.
            if (incoming.Management.HostnameSpecified) live.Management.Hostname = incoming.Management.Hostname;
            if (incoming.Management.PortSpecified) live.Management.Port = incoming.Management.Port;
            if (incoming.Management.SslSpecified)
            {
                if (IsMaskedPfxPassword(incoming.Management.Ssl))
                    incoming.Management.Ssl.PfxCertificatePassword = live.Management.Ssl.PfxCertificatePassword;
                live.Management.Ssl = incoming.Management.Ssl;
            }
            // Restart required. A masked or omitted key keeps the stored key: losing it would make every stored
            // credential token unrecoverable.
            if (!String.IsNullOrWhiteSpace(incoming.Management.SecretEncryptionKey)
                && !String.Equals(incoming.Management.SecretEncryptionKey, MaskValue, StringComparison.Ordinal))
                live.Management.SecretEncryptionKey = incoming.Management.SecretEncryptionKey;

            // ---- Database (restart required; keep Password when masked) ----
            if (String.Equals(incoming.Database.Password, MaskValue, StringComparison.Ordinal))
                incoming.Database.Password = live.Database.Password;
            live.Database = incoming.Database;

            // ---- Webserver (deprecated management bind settings) / Listeners / OpenApi (restart required). Listeners and
            // Webserver are replaced only when the body includes them, so a client that omits them cannot clear them ----
            if (replaceWebserver)
            {
                if (incoming.Webserver != null && IsMaskedPfxPassword(incoming.Webserver.Ssl))
                    incoming.Webserver.Ssl.PfxCertificatePassword = live.Webserver?.Ssl?.PfxCertificatePassword;
                live.Webserver = incoming.Webserver;
            }
            if (replaceListeners) live.Listeners = incoming.Listeners;
            live.OpenApi = incoming.OpenApi;

            // ---- Response cache store (restart required: the store is created at startup; keep the Redis
            // password when masked) ----
            if (String.Equals(incoming.ResponseCache.Redis.Password, MaskValue, StringComparison.Ordinal))
                incoming.ResponseCache.Redis.Password = live.ResponseCache.Redis.Password;
            live.ResponseCache = incoming.ResponseCache;

            // ---- Automatic TLS (restart required; keep the external account HMAC key when masked) ----
            if (String.Equals(incoming.Acme.ExternalAccountHmacKey, MaskValue, StringComparison.Ordinal))
                incoming.Acme.ExternalAccountHmacKey = live.Acme.ExternalAccountHmacKey;
            live.Acme = incoming.Acme;

            // ---- Per-name certificates (7.4.0, restart required; replaced only when the body includes them, so a client
            // that omits the section cannot clear it) ----
            if (replaceCertificates) live.Certificates = incoming.Certificates;

            // ---- Shared state store (restart required: the store is created at startup; keep the passwords when
            // masked) ----
            if (String.Equals(incoming.SharedState.Redis.Password, MaskValue, StringComparison.Ordinal))
                incoming.SharedState.Redis.Password = live.SharedState.Redis.Password;
            if (String.Equals(incoming.SharedState.PepperX.Password, MaskValue, StringComparison.Ordinal))
                incoming.SharedState.PepperX.Password = live.SharedState.PepperX.Password;
            live.SharedState = incoming.SharedState;

            // ---- Telemetry (provider-affecting fields restart required; PropagateToOrigin hot-swaps as
            // it is read per request. Replacing by reference on the shared root object surfaces the new
            // PropagateToOrigin immediately. Keep OTLP Headers when masked) ----
            if (String.Equals(incoming.Telemetry.Otlp.Headers, MaskValue, StringComparison.Ordinal))
                incoming.Telemetry.Otlp.Headers = live.Telemetry.Otlp.Headers;
            live.Telemetry = incoming.Telemetry;

            // ---- Forwarding / CORS / error templates / affinity secret (hot-swap; read per request) ----
            live.Forwarding = incoming.Forwarding;
            live.Cors = incoming.Cors;
            live.ErrorResponses = incoming.ErrorResponses;
            if (!String.Equals(incoming.AffinityCookieSecret, MaskValue, StringComparison.Ordinal))
                live.AffinityCookieSecret = incoming.AffinityCookieSecret;
        }

        private static void MaskPfxPassword(SslSettings? ssl)
        {
            if (ssl != null && !String.IsNullOrEmpty(ssl.PfxCertificatePassword)) ssl.PfxCertificatePassword = MaskValue;
        }

        private static bool IsMaskedPfxPassword(SslSettings? ssl)
        {
            return ssl != null && String.Equals(ssl.PfxCertificatePassword, MaskValue, StringComparison.Ordinal);
        }

        // GET /settings masks each HTTP listener's certificate password, so a masked value in an update means "keep the
        // stored one": it is taken from the live listener with the same Id. A masked password with no such listener (a
        // listener renamed or added with the mask) cannot be resolved and is reported at its field.
        // A renamed listener (ListenerRenames) keeps the password stored under its previous Id.
        private List<ListenerValidationIssue> RestoreListenerPasswords(ListenersSettings incoming, IReadOnlyList<ListenerRename> renames)
        {
            List<ListenerValidationIssue> issues = new List<ListenerValidationIssue>();
            List<HttpListenerSettings> live = _SwitchboardSettings!.Listeners.Http;
            for (int i = 0; i < incoming.Http.Count; i++)
            {
                HttpListenerSettings? listener = incoming.Http[i];
                if (listener == null || !IsMaskedPfxPassword(listener.Ssl)) continue;
                string? storedId = renames.FirstOrDefault(r => r != null && String.Equals(r.To, listener.Id?.Trim(), StringComparison.OrdinalIgnoreCase))?.From
                    ?? listener.Id;
                HttpListenerSettings? stored = live.FirstOrDefault(l => l != null
                    && !String.IsNullOrEmpty(l.Id)
                    && String.Equals(l.Id, storedId, StringComparison.OrdinalIgnoreCase));
                if (stored != null && !String.IsNullOrEmpty(stored.Ssl?.PfxCertificatePassword))
                {
                    listener.Ssl.PfxCertificatePassword = stored.Ssl.PfxCertificatePassword;
                    continue;
                }
                string path = "Listeners.Http[" + i + "]";
                issues.Add(new ListenerValidationIssue(
                    CodeListenerPasswordUnknown,
                    path + ".Ssl.PfxCertificatePassword is masked, but no stored listener with Id '" + listener.Id
                        + "' has a certificate password to keep; enter the password.",
                    listener.Id,
                    path + ".Ssl.PfxCertificatePassword"));
            }
            return issues;
        }

        // Management settings as a settings update would leave them, for the Prometheus path checks: the body's base path
        // and Enable (both in every settings body).
        private ManagementSettings MergedManagementForPrometheus(ManagementSettings incoming)
        {
            return new ManagementSettings
            {
                Enable = incoming.Enable,
                BasePath = incoming.BasePath
            };
        }

        // The management bind settings a settings update would leave: the body's values where it sets them, the live ones
        // otherwise.
        private ManagementSettings EffectiveManagementBind(ManagementSettings incoming)
        {
            ManagementSettings live = _SwitchboardSettings!.Management;
            ManagementSettings effective = new ManagementSettings
            {
                Enable = incoming.Enable,
                Hostname = incoming.HostnameSpecified ? incoming.Hostname : live.Hostname,
                Port = incoming.PortSpecified ? incoming.Port : live.Port
            };
            return effective;
        }

        private async Task<bool> ValidateEndpointPoliciesAsync(HttpContextBase ctx, ApiEndpointConfig config, IEnumerable<string>? boundOrigins)
        {
            List<string> refreshProblems = PolicyValidator.ValidateLearnedRefreshInterval(config.Affinity);
            if (refreshProblems.Count > 0)
            {
                await SendBadRequest(ctx, PolicyValidator.InvalidLearnedRefreshIntervalCode + ": " + String.Join(" ", refreshProblems)).ConfigureAwait(false);
                return false;
            }

            List<string> problems = PolicyValidator.ValidateEndpoint(config, boundOrigins);
            problems.AddRange(PolicyValidator.ValidateEndpointListeners(config.Listeners));
            if (problems.Count > 0)
            {
                await SendBadRequest(ctx, "Invalid endpoint policies: " + String.Join("; ", problems)).ConfigureAwait(false);
                return false;
            }

            // 7.4.0: a Forward response rule must name an existing HTTP origin.
            for (int i = 0; i < config.ResponseRules.Count; i++)
            {
                ResponseRule? rule = config.ResponseRules[i];
                if (rule == null || rule.Action != ResponseRuleActionEnum.Forward || String.IsNullOrEmpty(rule.Forward?.Origin)) continue;
                OriginServerConfig? target = await _Client.OriginServers.GetByIdentifierAsync(rule.Forward!.Origin, ctx.Token).ConfigureAwait(false);
                if (target == null || target.Type != OriginTypeEnum.Http)
                {
                    await SendBadRequest(ctx, ConfigurationValidator.ResponseRuleOriginNotFoundCode + ": ResponseRules[" + i + "] (" + rule.LabelAt(i) + ") forwards to origin '"
                        + rule.Forward.Origin + "', which " + (target == null ? "does not exist." : "is not an HTTP origin.")).ConfigureAwait(false);
                    return false;
                }
            }
            return true;
        }

        private async Task<bool> ValidateOriginPoliciesAsync(HttpContextBase ctx, OriginServerConfig config)
        {
            List<string> problems = PolicyValidator.ValidateOrigin(config, config.Ssl, config.Type);
            if (problems.Count == 0) return true;
            await SendBadRequest(ctx, "Invalid origin policies: " + String.Join("; ", problems)).ConfigureAwait(false);
            return false;
        }

        // Labels, HealthFrom, and (on update) Type against the HTTP endpoints already mapped to the origin. Each
        // rejection starts with its error code so clients can tell the cases apart.
        private async Task<bool> ValidateOriginRelationsAsync(HttpContextBase ctx, OriginServerConfig config, bool isUpdate)
        {
            List<string> labelProblems = OriginValidator.ValidateLabels(config.Labels);
            if (labelProblems.Count > 0)
            {
                await SendBadRequest(ctx, OriginValidator.InvalidOriginLabelsCode + ": " + String.Join(" ", labelProblems)).ConfigureAwait(false);
                return false;
            }

            List<OriginServerConfig> origins = await LoadAllAsync<EnumerationQuery, OriginServerConfig>(_Client.OriginServers.EnumerateAsync, ctx.Token).ConfigureAwait(false);
            Dictionary<string, string?> healthFromById = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (OriginServerConfig origin in origins) healthFromById[origin.Identifier] = origin.HealthFrom;
            healthFromById[config.Identifier] = config.HealthFrom;

            List<string> healthProblems = OriginValidator.ValidateHealthFrom(config.Identifier, config.HealthFrom, healthFromById);
            if (healthProblems.Count > 0)
            {
                await SendBadRequest(ctx, OriginValidator.InvalidHealthFromCode + ": " + String.Join(" ", healthProblems)).ConfigureAwait(false);
                return false;
            }

            if (isUpdate && config.Type != OriginTypeEnum.Tcp)
            {
                // TCP endpoints relay to Tcp origins only (v7).
                List<string> tcpUsers = await TcpEndpointsUsingOriginAsync(config.Identifier, ctx.Token).ConfigureAwait(false);
                if (tcpUsers.Count > 0
                    && !OriginValidator.CheckEndpointOrigin(OriginTypeEnum.Tcp, tcpUsers[0], config.Identifier, config.Type, out string? tcpCode, out string? tcpMessage))
                {
                    await SendBadRequest(ctx, tcpCode + ": " + tcpMessage).ConfigureAwait(false);
                    return false;
                }
            }

            if (isUpdate && config.Type != OriginTypeEnum.Http)
            {
                MappingEnumerationQuery query = EnumerationPager.CreationOrder<MappingEnumerationQuery>();
                query.OriginIdentifier = config.Identifier;
                await foreach (EndpointOriginMapping mapping in EnumerationPager.WalkAsync<MappingEnumerationQuery, EndpointOriginMapping>(
                    _Client.EndpointOriginMappings.EnumerateAsync, query, ctx.Token).ConfigureAwait(false))
                {
                    if (!String.Equals(mapping.OriginIdentifier, config.Identifier, StringComparison.Ordinal)) continue;
                    if (!OriginValidator.CheckEndpointOrigin(OriginTypeEnum.Http, mapping.EndpointIdentifier, config.Identifier, config.Type, out string? code, out string? message))
                    {
                        await SendBadRequest(ctx, code + ": " + message).ConfigureAwait(false);
                        return false;
                    }
                }
            }

            return true;
        }

        private static Serializer CreateSerializer()
        {
            Serializer serializer = new Serializer();
            serializer.DefaultOptions.Converters.Add(new Switchboard.Core.Settings.CertificateJsonConverter());
            serializer.DefaultOptions.Converters.Add(new Switchboard.Core.Settings.CertificateCollectionJsonConverter());
            serializer.DefaultOptions.Converters.Add(new Switchboard.Core.Settings.CertificateSelectorJsonConverter());
            return serializer;
        }

        // A failure is logged; with throwOnFailure (a listener rename, whose database change must not commit without the
        // file) it is also thrown. The save writes the settings it owns; the file's own Origins, Endpoints, TcpEndpoints,
        // and BlockedHeaders are written back as the file has them (the live lists also hold the API's resources, which
        // would come back as settings-file resources at the next start), with the renames applied to their references.
        // fileBaseline, when given, is the file content to take those sections from instead of the file on disk (the
        // content before a failed rename wrote it).
        private void PersistSettings(bool throwOnFailure = false, IReadOnlyList<ListenerRename>? renames = null, string? fileBaseline = null)
        {
            try
            {
                if (!HasSettingsFile())
                {
                    _Logging.Debug(_Header + "no settings file on disk; settings applied live but not persisted");
                    return;
                }

                string onDisk = fileBaseline ?? File.ReadAllText(_SettingsFilePath!);
                string composed = SettingsFileComposer.Compose(_Serializer.SerializeJson(_SwitchboardSettings, true), onDisk, renames);
                File.WriteAllText(_SettingsFilePath!, composed);
                _Logging.Info(_Header + "settings persisted to " + _SettingsFilePath);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "failed to persist settings: " + ex.Message);
                if (throwOnFailure) throw;
            }
        }

        private bool HasSettingsFile()
        {
            return !String.IsNullOrEmpty(_SettingsFilePath) && File.Exists(_SettingsFilePath);
        }

        // ListenerRenames from a settings update body: empty when absent or null, null when it is not a list of
        // { From, To } objects.
        private static List<ListenerRename>? ReadListenerRenames(HttpContextBase ctx)
        {
            byte[]? data = ctx.Request.DataAsBytes;
            if (data == null || data.Length < 1) return new List<ListenerRename>();
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(data))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return new List<ListenerRename>();
                    foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                    {
                        if (!String.Equals(p.Name, "ListenerRenames", StringComparison.OrdinalIgnoreCase)) continue;
                        if (p.Value.ValueKind == JsonValueKind.Null) return new List<ListenerRename>();
                        if (p.Value.ValueKind != JsonValueKind.Array) return null;
                        List<ListenerRename>? renames = p.Value.Deserialize<List<ListenerRename>>(_EnumerationBodyOptions);
                        if (renames == null || renames.Any(r => r == null)) return null;
                        return renames;
                    }
                }
            }
            catch (JsonException)
            {
                return null;
            }
            return new List<ListenerRename>();
        }

        #endregion

        #region Private-Methods-System

        private async Task RestartSystemAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot restart the system").ConfigureAwait(false); return; }

                _Logging.Warn(_Header + "system restart requested; process will exit shortly");

                Action restart = _RestartAction;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(500).ConfigureAwait(false);
                        _Logging.Warn(_Header + "executing restart");
                        restart();
                    }
                    catch (Exception ex)
                    {
                        _Logging.Warn(_Header + "restart action threw: " + ex.Message);
                    }
                });

                ctx.Response.StatusCode = 202;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.Send(JsonSerializer.Serialize(new
                {
                    status = "restarting",
                    message = "The server is shutting down and will be restarted by its supervisor."
                }, _JsonOptions)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-ConfigValidation

        private async Task ValidateConfigAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                List<ApiEndpointConfig> endpoints;
                List<OriginServerConfig> origins;
                List<EndpointRoute> routes;
                List<EndpointOriginMapping> mappings;
                List<TcpEndpointConfig> tcpEndpoints;

                ConfigValidationRequest? posted = null;
                if (ctx.Request.DataAsBytes != null && ctx.Request.DataAsBytes.Length > 0)
                    posted = await ReadBody<ConfigValidationRequest>(ctx).ConfigureAwait(false);

                if (posted != null && posted.HasAny)
                {
                    endpoints = posted.Endpoints ?? new List<ApiEndpointConfig>();
                    origins = posted.Origins ?? new List<OriginServerConfig>();
                    routes = posted.Routes ?? new List<EndpointRoute>();
                    mappings = posted.Mappings ?? new List<EndpointOriginMapping>();
                    tcpEndpoints = posted.TcpEndpoints ?? new List<TcpEndpointConfig>();
                }
                else
                {
                    // Validation is a whole-configuration check, so every row is read, one page (1000 rows) at a time.
                    endpoints = await LoadAllAsync<EnumerationQuery, ApiEndpointConfig>(_Client.ApiEndpoints.EnumerateAsync, ctx.Token).ConfigureAwait(false);
                    origins = await LoadAllAsync<EnumerationQuery, OriginServerConfig>(_Client.OriginServers.EnumerateAsync, ctx.Token).ConfigureAwait(false);
                    routes = await LoadAllAsync<RouteEnumerationQuery, EndpointRoute>(_Client.EndpointRoutes.EnumerateAsync, ctx.Token).ConfigureAwait(false);
                    mappings = await LoadAllAsync<MappingEnumerationQuery, EndpointOriginMapping>(_Client.EndpointOriginMappings.EnumerateAsync, ctx.Token).ConfigureAwait(false);
                    tcpEndpoints = await LoadAllAsync<EnumerationQuery, TcpEndpointConfig>(_Client.TcpEndpoints.EnumerateAsync, ctx.Token).ConfigureAwait(false);
                }

                // The checks live in ConfigurationValidator, shared with SwitchboardDaemon.ApplyConfigurationAsync (7.1.0);
                // each issue carries the item this route has always returned.
                (bool? storeShared, bool? affinityShared) = EffectiveSharing();
                List<ConfigurationIssue> issues = ConfigurationValidator.Validate(endpoints, origins, routes, mappings, tcpEndpoints, _SwitchboardSettings, CallbacksSource?.Invoke(), storeShared, affinityShared, HostOnDemandGate);
                List<object> errors = issues.Where(i => !i.IsWarning).Select(i => i.Detail).ToList();
                List<object> warnings = issues.Where(i => i.IsWarning).Select(i => i.Detail).ToList();

                // Each list is capped; the counts are the full counts.
                int errorCount = errors.Count;
                int warningCount = warnings.Count;
                await SendOk(ctx, new
                {
                    valid = errorCount == 0,
                    errorCount,
                    warningCount,
                    truncated = errorCount > MaxValidationIssues || warningCount > MaxValidationIssues,
                    errors = errors.Take(MaxValidationIssues).ToList(),
                    warnings = warnings.Take(MaxValidationIssues).ToList()
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-Health

        private async Task GetHealthAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                await SendOk(ctx, new
                {
                    status = "healthy",
                    timestamp = DateTime.UtcNow.ToString("o"),
                    version = Constants.SoftwareVersion
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Private-Methods-OpenApi

        private async Task GetManagementOpenApiAsync(HttpContextBase ctx)
        {
            try
            {
                // OpenAPI document does not require authentication for discoverability
                string? document = _CachedOpenApiDocument;

                if (String.IsNullOrEmpty(document))
                {
                    // Try to regenerate if cache is empty
                    try
                    {
                        SwitchboardOpenApiDocumentGenerator generator = new SwitchboardOpenApiDocumentGenerator();
                        document = generator.GenerateManagementApiDocument(_Settings.BasePath, _ServerUrl);
                        _CachedOpenApiDocument = document;
                    }
                    catch (Exception ex)
                    {
                        _Logging.Warn(_Header + "failed to generate Management API OpenAPI document: " + ex.Message);
                        ctx.Response.StatusCode = 500;
                        ctx.Response.ContentType = "application/json";
                        await ctx.Response.Send("{\"error\":\"Failed to generate OpenAPI document\"}").ConfigureAwait(false);
                        return;
                    }
                }

                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.Headers.Set("Cache-Control", "no-cache, no-store, must-revalidate");
                ctx.Response.Headers.Add("Pragma", "no-cache");
                ctx.Response.Headers.Add("Expires", "0");

                await ctx.Response.Send(document).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "exception in Management OpenAPI handler: " + ex.Message);
                ctx.Response.StatusCode = 500;
                await ctx.Response.Send("{\"error\":\"Internal server error\"}").ConfigureAwait(false);
            }
        }

        private async Task GetManagementSwaggerUiAsync(HttpContextBase ctx)
        {
            try
            {
                // Swagger UI does not require authentication for discoverability
                string? html = _CachedSwaggerHtml;

                if (String.IsNullOrEmpty(html))
                {
                    html = SwaggerUiHandler.GenerateHtml(_ManagementDocumentPath, "Switchboard Management API");
                    _CachedSwaggerHtml = html;
                }

                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.Headers.Set("Cache-Control", "no-cache, no-store, must-revalidate");
                ctx.Response.Headers.Add("Pragma", "no-cache");
                ctx.Response.Headers.Add("Expires", "0");

                await ctx.Response.Send(html).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "exception in Management Swagger UI handler: " + ex.Message);
                ctx.Response.StatusCode = 500;
                await ctx.Response.Send("<html><body><h1>Error</h1><p>Failed to load Swagger UI</p></body></html>").ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods-CurrentUser

        private async Task GetCurrentUserAsync(HttpContextBase ctx)
        {
            try
            {
                ManagementPrincipal? principal = await ResolvePrincipalAsync(ctx).ConfigureAwait(false);
                if (principal == null || principal.AuthMethod == ManagementAuthMethodEnum.None)
                {
                    await SendUnauthorized(ctx).ConfigureAwait(false);
                    return;
                }

                if (principal.AuthMethod == ManagementAuthMethodEnum.AdminToken)
                {
                    // Return admin user info
                    await SendOk(ctx, new
                    {
                        guid = Guid.Empty.ToString(),
                        username = "admin",
                        email = (string?)null,
                        firstName = "Admin",
                        lastName = "User",
                        isAdmin = true,
                        isReadOnly = false,
                        active = true,
                        authMethod = principal.AuthMethod.ToString(),
                        mustChangePassword = false
                    }).ConfigureAwait(false);
                    return;
                }

                UserMaster user = principal.User!;

                // Return user info (excluding sensitive data)
                await SendOk(ctx, new
                {
                    guid = user.GUID.ToString(),
                    username = user.Username,
                    email = user.Email,
                    firstName = user.FirstName,
                    lastName = user.LastName,
                    isAdmin = user.IsAdmin,
                    isReadOnly = principal.IsReadOnly,
                    active = user.Active,
                    hasPassword = user.HasPassword,
                    authMethod = principal.AuthMethod.ToString(),
                    mustChangePassword = principal.MustChangePassword,
                    sessionExpiresUtc = principal.Session?.ExpiresUtc
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Dispose pattern.
        /// </summary>
        /// <param name="disposing">True if disposing managed resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_Disposed)
            {
                _Disposed = true;
            }
        }

        private OpenApiRouteMetadata BuildOpenApiDocumentMetadata()
        {
            OpenApiRouteMetadata metadata = new OpenApiRouteMetadata();
            metadata.Summary = "Get OpenAPI document";
            metadata.Description = "Returns the generated OpenAPI 3.0 JSON document for the Switchboard management API.";
            metadata.Tags = new List<string> { "Documentation" };
            metadata.WithResponse(
                200,
                OpenApiResponseMetadata.Json(
                    "OpenAPI document.",
                    new OpenApiSchemaMetadata
                    {
                        Type = "object"
                    }));
            return metadata;
        }

        private OpenApiRouteMetadata BuildSwaggerUiMetadata()
        {
            OpenApiRouteMetadata metadata = new OpenApiRouteMetadata();
            metadata.Summary = "Get Swagger UI";
            metadata.Description = "Returns the built-in Swagger UI for the Switchboard management API.";
            metadata.Tags = new List<string> { "Documentation" };
            metadata.WithResponse(
                200,
                new OpenApiResponseMetadata
                {
                    Description = "Swagger UI HTML.",
                    Content = new Dictionary<string, OpenApiMediaTypeMetadata>
                    {
                        ["text/html"] = new OpenApiMediaTypeMetadata
                        {
                            Schema = new OpenApiSchemaMetadata
                            {
                                Type = "string"
                            }
                        }
                    }
                });
            return metadata;
        }

        private OpenApiRouteMetadata BuildPreflightMetadata(string surfaceName)
        {
            OpenApiRouteMetadata metadata = new OpenApiRouteMetadata();
            metadata.Summary = "CORS preflight for " + surfaceName;
            metadata.Description = "Returns the CORS headers required for browser preflight access to the " + surfaceName + ".";
            metadata.Tags = new List<string> { "Documentation" };
            metadata.WithResponse(
                200,
                new OpenApiResponseMetadata
                {
                    Description = "CORS preflight accepted."
                });
            return metadata;
        }

        #endregion
    }
}
