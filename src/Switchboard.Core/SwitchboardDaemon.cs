namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Reflection;
    using System.Runtime.Loader;
    using System.Threading;
    using System.Threading.Tasks;
    using SerializationHelper;
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Switchboard.
    /// </summary>
    public class SwitchboardDaemon : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Switchboard callbacks.  Attach handlers to these methods to integrate your application logic into Switchboard.
        /// </summary>
        public SwitchboardCallbacks Callbacks
        {
            get
            {
                return _Callbacks;
            }
            set
            {
                if (value == null) _Callbacks = new SwitchboardCallbacks();
                _Callbacks = value;
            }
        }

        /// <summary>
        /// Webserver.
        /// </summary>
        public Webserver Webserver
        {
            get => _Webserver;
        }

        /// <summary>
        /// Switchboard client for database operations.
        /// Use this to seed or manage data programmatically.
        /// </summary>
        public SwitchboardClient Client
        {
            get => _Client;
        }

        /// <summary>
        /// Management service. Null when the management API is disabled.
        /// Exposed so hosts and tests can access management-service seams (for example the restart action).
        /// </summary>
        public ManagementService ManagementService
        {
            get => _ManagementService;
        }

        /// <summary>
        /// Logging module.
        /// When set, propagates to all internal services.
        /// </summary>
        public LoggingModule Logging
        {
            get => _Logging;
            set
            {
                _Logging = value ?? throw new ArgumentNullException(nameof(Logging));

                // Propagate to all services that hold a reference
                if (_HealthCheckService != null)
                    _HealthCheckService.Logging = value;

                if (_GatewayService != null)
                    _GatewayService.Logging = value;

                if (_OpenApiService != null)
                    _OpenApiService.Logging = value;

                if (_RequestHistoryService != null)
                    _RequestHistoryService.Logging = value;

                if (_ManagementService != null)
                    _ManagementService.Logging = value;

                if (_ConfigurationReloadService != null)
                    _ConfigurationReloadService.Logging = value;
            }
        }

        #endregion

        #region Private-Members

        private static string _Header = "[SwitchboardDaemon] ";
        private static int _ProcessId = Environment.ProcessId;
        private SwitchboardSettings _Settings = null;
        private SwitchboardCallbacks _Callbacks = new SwitchboardCallbacks();
        private Serializer _Serializer = new Serializer();
        private LoggingModule _Logging = null;
        private TelemetryService _TelemetryService = null;
        private HealthCheckService _HealthCheckService = null;
        private GatewayService _GatewayService = null;
        private OpenApiService _OpenApiService = null;
        private Webserver _Webserver = null;

        private IDatabaseDriver _DatabaseDriver = null;
        private SwitchboardClient _Client = null;
        private ManagementService _ManagementService = null;
        private RequestHistoryCaptureService _RequestHistoryService = null;
        private ConfigurationReloadService _ConfigurationReloadService = null;

        private bool _IsDisposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Settings.</param>
        public SwitchboardDaemon(SwitchboardSettings settings)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));

            InitializeGlobals();

            _Logging.Info(_Header + "Switchboard Server started using process ID " + _ProcessId);
        }

        #endregion

        #region Public-Methods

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
                    _ConfigurationReloadService?.Dispose();
                    _ConfigurationReloadService = null;

                    _ManagementService?.Dispose();
                    _ManagementService = null;

                    _RequestHistoryService?.Dispose();
                    _RequestHistoryService = null;

                    _OpenApiService?.Dispose();
                    _OpenApiService = null;

                    _GatewayService?.Dispose();
                    _GatewayService = null;

                    _TelemetryService?.Dispose();
                    _TelemetryService = null;

                    _Webserver?.Dispose();
                    _Webserver = null;

                    _DatabaseDriver?.Dispose();
                    _DatabaseDriver = null;

                    _Client = null;

                    _Logging?.Dispose();
                    _Logging = null;

                    _Serializer = null;
                    _Settings = null;

                    _IsDisposed = true;
                }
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

        private void CreateDefaultAdminIfNeeded()
        {
            int userCount = _Client.Users.CountAsync().GetAwaiter().GetResult();
            if (userCount > 0)
                return;

            _Logging.Info(_Header + "first startup detected, creating default administrator account...");

            // Create default admin user
            Models.UserMaster adminUser = new Models.UserMaster("admin", isAdmin: true)
            {
                Email = "admin@switchboard",
                FirstName = "Default",
                LastName = "Administrator",
                Active = true
            };

            adminUser = _Client.Users.CreateAsync(adminUser).GetAwaiter().GetResult();

            // Create credential for admin user with known token
            string bearerToken = "sbadmin";
            Models.Credential adminCredential = new Models.Credential
            {
                UserGUID = adminUser.GUID,
                Name = "Default Admin Credential",
                Description = "Auto-generated credential created on first startup",
                BearerToken = bearerToken,
                Active = true,
                // The default administrator must be able to administer — a read-only default
                // credential can authenticate but cannot create/update/delete anything.
                IsReadOnly = false
            };

            adminCredential = _Client.Credentials.CreateAsync(adminCredential).GetAwaiter().GetResult();

            Console.WriteLine();
            Console.WriteLine("================================================================================");
            Console.WriteLine("  DEFAULT ADMINISTRATOR ACCOUNT CREATED");
            Console.WriteLine("================================================================================");
            Console.WriteLine();
            Console.WriteLine("  A default administrator account has been created for first-time setup.");
            Console.WriteLine();
            Console.WriteLine("  Username:     " + adminUser.Username);
            Console.WriteLine("  User GUID:    " + adminUser.GUID);
            Console.WriteLine("  Bearer Token: " + bearerToken);
            Console.WriteLine();
            Console.WriteLine("  IMPORTANT: This bearer token will NOT be displayed again.");
            Console.WriteLine("  Please copy and store it securely now.");
            Console.WriteLine();
            Console.WriteLine("  This credential has full administrative access. Store it securely,");
            Console.WriteLine("  and rotate or replace it before running in production.");
            Console.WriteLine();
            Console.WriteLine("================================================================================");
            Console.WriteLine();

            _Logging.Info(_Header + "default administrator account created successfully");
        }

        private void ImportSettingsToDatabase()
        {
            SettingsImportService importService = new SettingsImportService(
                _Settings,
                _Client,
                _Logging);

            if (!importService.HasItemsToImportAsync().GetAwaiter().GetResult())
                return;

            _Logging.Info(_Header + "checking settings file for configuration to import...");

            ImportResult result = importService.ImportAsync().GetAwaiter().GetResult();

            if (result.EndpointsImported > 0 || result.OriginsImported > 0)
            {
                _Logging.Info(_Header + "import complete: " + result.EndpointsImported + " endpoints, "
                    + result.OriginsImported + " origins, " + result.RoutesImported + " routes, "
                    + result.MappingsImported + " mappings, " + result.RewritesImported + " rewrites imported");
            }

            if (result.EndpointsSkipped > 0 || result.OriginsSkipped > 0)
            {
                _Logging.Debug(_Header + "skipped existing: " + result.EndpointsSkipped + " endpoints, "
                    + result.OriginsSkipped + " origins");
            }

            if (result.InvalidPatternsSkipped > 0)
            {
                _Logging.Warn(_Header + "skipped " + result.InvalidPatternsSkipped + " route(s) or rewrite(s) with invalid URL patterns");
            }
        }

        private void InitializeGlobals()
        {
            #region Logging

            List<SyslogServer> syslogServers = new List<SyslogServer>();

            if (_Settings.Logging.Servers != null && _Settings.Logging.Servers.Count > 0)
            {
                foreach (Switchboard.Core.Settings.SyslogServer server in _Settings.Logging.Servers)
                {
                    syslogServers.Add(
                        new SyslogServer
                        {
                            Hostname = server.Hostname,
                            Port = server.Port
                        }
                    );
                }
            }

            if (syslogServers.Count > 0)
                _Logging = new LoggingModule(syslogServers);
            else
                _Logging = new LoggingModule();

            _Logging.Settings.MinimumSeverity = (Severity)_Settings.Logging.MinimumSeverity;
            _Logging.Settings.EnableConsole = _Settings.Logging.ConsoleLogging;
            _Logging.Settings.EnableColors = _Settings.Logging.EnableColors;

            if (!String.IsNullOrEmpty(_Settings.Logging.LogDirectory))
            {
                if (!Directory.Exists(_Settings.Logging.LogDirectory))
                    Directory.CreateDirectory(_Settings.Logging.LogDirectory);

                _Settings.Logging.LogFilename = _Settings.Logging.LogDirectory + _Settings.Logging.LogFilename;
            }

            if (!String.IsNullOrEmpty(_Settings.Logging.LogFilename))
            {
                _Logging.Settings.FileLogging = FileLoggingMode.FileWithDate;
                _Logging.Settings.LogFilename = _Settings.Logging.LogFilename;
            }

            #endregion

            #region Database

            _Logging.Info(_Header + "initializing database (" + _Settings.Database.Type + ")");

            _DatabaseDriver = DatabaseDriverFactory.Create(_Settings.Database.Type, _Settings.Database.BuildConnectionString());
            _DatabaseDriver.OpenAsync().GetAwaiter().GetResult();
            _DatabaseDriver.InitializeSchemaAsync().GetAwaiter().GetResult();

            _Client = SwitchboardClient.CreateAsync(_DatabaseDriver).GetAwaiter().GetResult();

            _Logging.Info(_Header + "database initialized successfully");

            // Check if this is first startup (no users exist)
            CreateDefaultAdminIfNeeded();

            // Import configuration from settings file to database
            ImportSettingsToDatabase();

            // Project database-managed configuration (dashboard/management API changes) into the live
            // in-memory settings. The file-loaded settings are the baseline; database-only resources
            // are merged on top so they take effect without a restart. Hydrate once now, before the
            // gateway and health-check services are constructed, so they see the full configuration.
            _ConfigurationReloadService = new ConfigurationReloadService(_Settings, _Client, _Logging);
            try
            {
                _ConfigurationReloadService.ReloadAsync().GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                _Logging.Warn(_Header + "unable to load database configuration at startup, using file settings only: " + e.Message);
            }

            #endregion

            #region Services

            // Construct telemetry first so the shared meter/activity source have a listening provider
            // before the hot path (health checks, gateway) begins recording measurements.
            if (_Settings.Telemetry.Enable)
            {
                _TelemetryService = new TelemetryService(
                    _Settings.Telemetry,
                    _Settings,
                    _Logging);

                _Logging.Info(_Header + "telemetry enabled");
            }

            _HealthCheckService = new HealthCheckService(
                _Settings,
                _Logging,
                _Serializer);

            // Reconcile health checks on every subsequent reload. Only watch for ongoing changes when
            // the management API is enabled, since that is the only way configuration is mutated in the
            // database at runtime (via the dashboard or API).
            _ConfigurationReloadService.HealthCheckService = _HealthCheckService;
            if (_Settings.Management.Enable)
                _ConfigurationReloadService.StartMonitor();

            _GatewayService = new GatewayService(
                _Settings,
                _Callbacks,
                _Logging,
                _Serializer);
            _GatewayService.IsInfrastructurePath = IsInfrastructurePath;

            if (_Client != null)
            {
                SwitchboardClient client = _Client;
                _GatewayService.CredentialLookup = (key, token) => client.Credentials.ValidateBearerTokenAsync(key, token);
            }

            foreach (string problem in PolicyValidator.ValidateGlobal(_Settings.Forwarding, _Settings.Cors, _Settings.ErrorResponses))
                _Logging.Warn(_Header + "settings: " + problem);

            if (String.IsNullOrEmpty(_Settings.AffinityCookieSecret)
                && _Settings.Endpoints.Exists(e => e != null && e.Affinity.Cookie.Enabled))
                _Logging.Warn(_Header + "AffinityCookieSecret is not set; affinity cookies use a per-process key and will not survive a restart or be shared across instances");

            _OpenApiService = new OpenApiService(
                _Settings,
                _Logging);

            if (_Client != null)
            {
                if (_Settings.RequestHistory.Enable)
                {
                    _RequestHistoryService = new RequestHistoryCaptureService(
                        _Settings.RequestHistory,
                        _Client,
                        _Logging);

                    _GatewayService.RequestHistoryService = _RequestHistoryService;

                    _Logging.Info(_Header + "request history capture enabled");
                }

                if (_Settings.Management.Enable)
                {
                    _ManagementService = new ManagementService(
                        _Settings.Management,
                        _Client,
                        _Logging,
                        _Settings,
                        Constants.SettingsFile);

                    _ManagementService.CredentialsChanged = () => _GatewayService?.ClearCredentialCache();

                    _Logging.Info(_Header + "management API enabled at " + _Settings.Management.BasePath);
                }
            }

            #endregion

            #region Webserver

            // CORS for gateway traffic is governed by CORS policies, so drop the web server's built-in
            // permissive CORS defaults. Values that differ from those defaults were set deliberately and
            // are kept. Infrastructure routes (management API, OpenAPI, Swagger) stay permissive below.
            RemoveDefaultCorsHeaders(_Settings.Webserver);

            _Webserver = new Webserver(_Settings.Webserver, _GatewayService.DefaultRoute);
            _Webserver.Routes.Preflight = _GatewayService.OptionsRoute;
            _Webserver.Routes.PreRouting = AddInfrastructureCorsHeaders;
            _Webserver.Routes.AuthenticateRequest = _GatewayService.AuthenticateRequest;

            _GatewayService.InitializeRoutes(_Webserver);
            _OpenApiService.InitializeRoutes(_Webserver, _GatewayService.PermissivePreflightRoute);

            if (_ManagementService != null)
            {
                string serverUrl = (_Settings.Webserver.Ssl.Enable ? "https://" : "http://")
                    + _Settings.Webserver.Hostname
                    + ":" + _Settings.Webserver.Port;
                _ManagementService.InitializeRoutes(_Webserver, serverUrl, _GatewayService.PermissivePreflightRoute);
            }

            _Webserver.Start();

            _Logging.Info(
                _Header +
                "webserver started on "
                + (_Settings.Webserver.Ssl.Enable ? "https://" : "http://")
                + _Settings.Webserver.Hostname
                + ":" + _Settings.Webserver.Port);

            #endregion
        }

        /// <summary>
        /// Determine whether a path belongs to Switchboard's own surfaces (management API, OpenAPI document,
        /// Swagger UI), which keep permissive CORS regardless of gateway CORS policies.
        /// </summary>
        /// <param name="path">Request path; may be null.</param>
        /// <returns>True for an infrastructure path.</returns>
        public bool IsInfrastructurePath(string path)
        {
            if (String.IsNullOrEmpty(path) || _Settings == null) return false;

            if (_Settings.Management != null && _Settings.Management.Enable)
            {
                string basePath = _Settings.Management.BasePath ?? "/_sb/v1.0/";
                if (path.StartsWith(basePath, StringComparison.OrdinalIgnoreCase)) return true;
                if (path.Equals(basePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) return true;
            }

            if (_Settings.OpenApi != null && _Settings.OpenApi.Enable)
            {
                if (path.Equals(_Settings.OpenApi.DocumentPath ?? "/openapi.json", StringComparison.OrdinalIgnoreCase)) return true;
                if (_Settings.OpenApi.EnableSwaggerUi && path.Equals(_Settings.OpenApi.SwaggerUiPath ?? "/swagger", StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>
        /// Remove the web server's built-in CORS default headers when they still have their stock values.
        /// </summary>
        /// <param name="settings">Web server settings; may be null.</param>
        public static void RemoveDefaultCorsHeaders(WebserverSettings settings)
        {
            if (settings?.Headers?.DefaultHeaders == null) return;
            Dictionary<string, string> stock = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "Access-Control-Allow-Origin", "*" },
                { "Access-Control-Allow-Methods", "OPTIONS, HEAD, GET, PUT, POST, DELETE, PATCH" },
                { "Access-Control-Allow-Headers", "*" },
                { "Access-Control-Expose-Headers", "" }
            };

            foreach (KeyValuePair<string, string> kvp in stock)
            {
                if (settings.Headers.DefaultHeaders.TryGetValue(kvp.Key, out string current)
                    && String.Equals((current ?? "").Trim(), kvp.Value, StringComparison.Ordinal))
                {
                    settings.Headers.DefaultHeaders.Remove(kvp.Key);
                }
            }
        }

        private async Task AddInfrastructureCorsHeaders(HttpContextBase ctx)
        {
            if (!IsInfrastructurePath(ctx?.Request?.Url?.RawWithoutQuery)) return;
            ctx.Response.Headers.Set("Access-Control-Allow-Origin", "*");
            ctx.Response.Headers.Set("Access-Control-Allow-Methods", "OPTIONS, HEAD, GET, PUT, POST, DELETE, PATCH");
            ctx.Response.Headers.Set("Access-Control-Allow-Headers", "*");
            await Task.CompletedTask.ConfigureAwait(false);
        }

        #endregion
    }
}
