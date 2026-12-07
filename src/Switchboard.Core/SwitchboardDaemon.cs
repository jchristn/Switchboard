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
    using Switchboard.Core.Acme;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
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
        /// Automatic TLS (ACME) service; null when <c>Acme.Enable</c> is false.
        /// </summary>
        public AcmeCertificateService AcmeService
        {
            get => _AcmeService;
        }

        /// <summary>
        /// Webserver.
        /// </summary>
        public Webserver Webserver
        {
            get => _Webserver;
        }

        /// <summary>
        /// The service that expands origins with <c>Connection.ExpandAddresses</c> into one instance per DNS address.
        /// Assign its <c>Resolver</c> to use another DNS source (tests). Never null after construction.
        /// </summary>
        public OriginAddressExpansionService OriginExpansion
        {
            get => _OriginExpansion;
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
        private ResponseCacheService _ResponseCache = null;
        private AcmeCertificateService _AcmeService = null;
        private AcmeChallengeListener _AcmeListener = null;
        private ConfigurationReloadService _ConfigurationReloadService = null;
        private OriginAddressExpansionService _OriginExpansion = null;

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

                    _OriginExpansion?.Dispose();
                    _OriginExpansion = null;

                    _AcmeService?.Dispose();
                    _AcmeService = null;

                    _AcmeListener?.Dispose();
                    _AcmeListener = null;

                    _ManagementService?.Dispose();
                    _ManagementService = null;

                    _RequestHistoryService?.Dispose();
                    _RequestHistoryService = null;

                    _OpenApiService?.Dispose();
                    _OpenApiService = null;

                    _GatewayService?.Dispose();
                    _ResponseCache?.Dispose();
                    _ResponseCache = null;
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
            Models.UserMaster adminUser = new Models.UserMaster(Constants.DefaultAdminUsername, isAdmin: true)
            {
                Email = Constants.DefaultAdminEmail,
                FirstName = "Default",
                LastName = "Administrator",
                Active = true,
                PasswordHash = PasswordHasher.Hash(Constants.DefaultAdminPassword),
                PasswordChangedUtc = DateTime.UtcNow,
                MustChangePassword = false
            };

            adminUser = _Client.Users.CreateAsync(adminUser).GetAwaiter().GetResult();

            // Create credential for admin user with known token
            string bearerToken = Constants.DefaultAdminToken;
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
            Console.WriteLine("  Email:        " + adminUser.Email);
            Console.WriteLine("  Password:     " + Constants.DefaultAdminPassword);
            Console.WriteLine("  User GUID:    " + adminUser.GUID);
            Console.WriteLine("  Bearer Token: " + bearerToken);
            Console.WriteLine();
            Console.WriteLine("  These are well-known defaults with full administrative access. Change the");
            Console.WriteLine("  password and replace the credential before running in production.");
            Console.WriteLine();
            Console.WriteLine("================================================================================");
            Console.WriteLine();

            _Logging.Info(_Header + "default administrator account created successfully");
        }

        private void WarnIfDefaultAdminPassword()
        {
            try
            {
                Models.UserMaster admin = _Client.Users.GetByUsernameAsync(Constants.DefaultAdminUsername).GetAwaiter().GetResult();
                if (admin != null && admin.Active && PasswordHasher.Verify(Constants.DefaultAdminPassword, admin.PasswordHash))
                    _Logging.Warn(_Header + "user '" + admin.Username + "' still has the default password; change it on the Users page or with PUT /me/password before exposing Switchboard");
            }
            catch (Exception e) when (e is InvalidOperationException || e is System.Data.Common.DbException)
            {
                _Logging.Warn(_Header + "could not check the default administrator password: " + e.Message);
            }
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

            if (result.EndpointsImported > 0 || result.OriginsImported > 0 || result.BlockedHeadersImported > 0)
            {
                _Logging.Info(_Header + "import complete: " + result.EndpointsImported + " endpoints, "
                    + result.OriginsImported + " origins, " + result.RoutesImported + " routes, "
                    + result.MappingsImported + " mappings, " + result.RewritesImported + " rewrites, "
                    + result.BlockedHeadersImported + " blocked headers imported");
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
            // ConsoleLogging is an explicit choice, so skip SyslogLogging's interactive-terminal check: it fails in
            // containers, Kubernetes pods, systemd services, and with redirected stdout, where stdout is still
            // collected (docker logs, kubectl logs, journald). DetectConsole must be set before EnableConsole.
            _Logging.Settings.DetectConsole = false;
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
            foreach (KeyValuePair<string, int> kvp in _DatabaseDriver.OrphanRowsRemoved)
                _Logging.Warn(_Header + "removed " + kvp.Value + " orphan row(s) from " + kvp.Key + " whose endpoint, origin, or user no longer exists");

            _Client = SwitchboardClient.CreateAsync(_DatabaseDriver).GetAwaiter().GetResult();

            // Key for storing credential tokens encrypted at rest so administrators can reveal them. When the management
            // API is enabled and no key is configured, one is generated and saved to the settings file.
            // ACME needs one as well, for the account key and the certificate's private key.
            _Client.TokenCipher = Switchboard.Core.Security.SecretEncryptionKeyLoader.Resolve(_Settings.Management, Constants.SettingsFile, _Logging, _Settings.Management.Enable || _Settings.Acme.Enable);

            _Logging.Info(_Header + "database initialized successfully");

            // Check if this is first startup (no users exist)
            CreateDefaultAdminIfNeeded();
            WarnIfDefaultAdminPassword();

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

            // Origins expanded from DNS (Connection.ExpandAddresses): one instance per address, refreshed in the background.
            _OriginExpansion = new OriginAddressExpansionService(_Settings, _Logging);
            _OriginExpansion.HealthCheckService = _HealthCheckService;
            GatewayService gatewayForExpansion = _GatewayService;
            _OriginExpansion.InstanceRemoved = id => gatewayForExpansion.HttpClients.Remove(id);
            if (_Settings.Origins.Exists(o => o != null && o.Connection.ExpandAddresses))
            {
                using (CancellationTokenSource firstResolve = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                {
                    try { _OriginExpansion.PassAsync(firstResolve.Token).GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) { _Logging.Warn(_Header + "DNS expansion of origins did not finish within 5 seconds; it continues in the background"); }
                }
            }
            _OriginExpansion.Start();

            _ResponseCache = new ResponseCacheService(_Settings.ResponseCache, _Logging);
            _GatewayService.ResponseCache = _ResponseCache;
            _Logging.Info(_Header + "response cache store: " + _ResponseCache.Store.Name);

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
                    _ManagementService.ResponseCache = _ResponseCache;

                    _ManagementService.CredentialsChanged = () => _GatewayService?.ClearCredentialCache();

                    _Logging.Info(_Header + "management API enabled at " + _Settings.Management.BasePath);
                }
            }

            #endregion

            #region ACME

            // Automatic TLS: serve the stored certificate (or a temporary self-signed one) before the listener starts.
            if (_Settings.Acme.Enable && _Client != null)
            {
                if (!String.IsNullOrEmpty(_Settings.Webserver.Ssl.PfxCertificateFile))
                    _Logging.Info(_Header + "ACME is enabled, so Webserver.Ssl.PfxCertificateFile is not used");
                _AcmeService = new AcmeCertificateService(_Settings, new AcmeStore(_Client.AcmeRecords, _Client.TokenCipher), _Logging);
                _AcmeService.InitializeAsync().GetAwaiter().GetResult();
                if (_ManagementService != null) _ManagementService.Acme = _AcmeService;
            }

            #endregion

            #region Webserver

            // CORS for gateway traffic is governed by CORS policies, so drop the web server's built-in
            // permissive CORS defaults. Values that differ from those defaults were set deliberately and
            // are kept. Infrastructure routes (management API, OpenAPI, Swagger) stay permissive below.
            RemoveDefaultCorsHeaders(_Settings.Webserver);
            RemoveRequestHeaderDefaults(_Settings.Webserver);

            // HTTP/2 and HTTP/3 requests are dispatched as soon as their headers arrive, so gRPC client and
            // bidirectional streaming can be relayed. Every other body is buffered by the pre-routing hook.
            _Settings.Webserver.Protocols.StreamRequestBodies = true;

            _Webserver = new Webserver(_Settings.Webserver, _GatewayService.DefaultRoute);
            _Webserver.Routes.Preflight = _GatewayService.OptionsRoute;
            _Webserver.Routes.PreRouting = PreRoutingAsync;
            _Webserver.Routes.AuthenticateRequest = _GatewayService.AuthenticateRequest;

            _GatewayService.InitializeRoutes(_Webserver);
            _OpenApiService.InitializeRoutes(_Webserver, _GatewayService.PermissivePreflightRoute);

            // Liveness, on the gateway listener whatever the management settings are; never proxied and never
            // authenticated. Registered before the management routes, so it also wins over a management API based at
            // /_sb (the web server keeps the first route added for a path).
            _Webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, Constants.LivenessPath, LivenessAsync);
            _Webserver.Routes.PreAuthentication.Static.Add(HttpMethod.HEAD, Constants.LivenessPath, LivenessAsync);

            if (_ManagementService != null)
            {
                string serverUrl = (_Settings.Webserver.Ssl.Enable ? "https://" : "http://")
                    + _Settings.Webserver.Hostname
                    + ":" + _Settings.Webserver.Port;
                // The gateway OpenAPI document and Swagger UI keep their configured paths; the management API then
                // serves its own only under its base path, so the two never collide.
                bool gatewayOpenApi = _Settings.OpenApi != null && _Settings.OpenApi.Enable;
                bool gatewayOwnsDocument = gatewayOpenApi
                    && String.Equals(_Settings.OpenApi!.DocumentPath ?? "/openapi.json", "/openapi.json", StringComparison.OrdinalIgnoreCase);
                bool gatewayOwnsSwagger = gatewayOpenApi
                    && _Settings.OpenApi!.EnableSwaggerUi
                    && String.Equals(_Settings.OpenApi.SwaggerUiPath ?? "/swagger", "/swagger", StringComparison.OrdinalIgnoreCase);
                _ManagementService.InitializeRoutes(
                    _Webserver,
                    serverUrl,
                    _GatewayService.PermissivePreflightRoute,
                    registerRootOpenApi: !gatewayOwnsDocument,
                    registerRootSwagger: !gatewayOwnsSwagger);
            }

            _Webserver.Start();
            WriteHealthcheckFile(Environment.GetEnvironmentVariable(Constants.HealthcheckFileVariable), _Settings.Webserver, _Logging);

            _Logging.Info(
                _Header +
                "webserver started on "
                + (_Settings.Webserver.Ssl.Enable ? "https://" : "http://")
                + _Settings.Webserver.Hostname
                + ":" + _Settings.Webserver.Port);

            if (_AcmeService != null)
            {
                try
                {
                    _AcmeListener = new AcmeChallengeListener(
                        _Settings.Acme,
                        _AcmeService.ChallengeProvider,
                        _Settings.Webserver.Port,
                        _Logging);
                    _Logging.Info(_Header + "ACME HTTP-01 listener started on http://" + _Settings.Acme.HttpChallengeHostname + ":" + _Settings.Acme.HttpChallengePort);
                }
                catch (Exception e)
                {
                    _Logging.Warn(_Header + "could not start the ACME HTTP-01 listener on port " + _Settings.Acme.HttpChallengePort + " (" + e.Message + "); certificates cannot be validated until it can bind");
                }
                _AcmeService.Start();
            }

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
            if (path.Equals(Constants.LivenessPath, StringComparison.OrdinalIgnoreCase)) return true;

            if (_Settings.Management != null && _Settings.Management.Enable)
            {
                string basePath = _Settings.Management.BasePath ?? "/_sb/v1.0/";
                if (path.StartsWith(basePath, StringComparison.OrdinalIgnoreCase)) return true;
                if (path.Equals(basePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) return true;

                // The management API always serves its OpenAPI document and Swagger UI at these fixed root
                // paths, whether or not the gateway OpenAPI document is enabled.
                if (path.Equals("/openapi.json", StringComparison.OrdinalIgnoreCase)) return true;
                if (path.Equals("/swagger", StringComparison.OrdinalIgnoreCase)) return true;
            }

            if (_Settings.OpenApi != null && _Settings.OpenApi.Enable)
            {
                if (path.Equals(_Settings.OpenApi.DocumentPath ?? "/openapi.json", StringComparison.OrdinalIgnoreCase)) return true;
                if (_Settings.OpenApi.EnableSwaggerUi && path.Equals(_Settings.OpenApi.SwaggerUiPath ?? "/swagger", StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>
        /// The liveness URL for a listener: http or https, a loopback address when it listens on every address, the
        /// port, and <see cref="Constants.LivenessPath"/>.
        /// </summary>
        /// <param name="webserver">Web server settings.</param>
        /// <returns>URL.</returns>
        public static string LivenessUrl(WebserverSettings webserver)
        {
            ArgumentNullException.ThrowIfNull(webserver);
            string host = webserver.Hostname;
            if (String.IsNullOrWhiteSpace(host) || host == "*" || host == "+" || host == "0.0.0.0" || host == "::" || host == "[::]")
                host = "127.0.0.1";
            else if (host.Contains(':') && !host.StartsWith("[", StringComparison.Ordinal))
                host = "[" + host + "]";
            return (webserver.Ssl != null && webserver.Ssl.Enable ? "https://" : "http://") + host + ":" + webserver.Port + Constants.LivenessPath;
        }

        /// <summary>
        /// Write <see cref="LivenessUrl"/> to a file, for a container health check that cannot read the settings.
        /// Nothing is written when the path is empty; a failure is logged, never thrown.
        /// </summary>
        /// <param name="path">File path; may be null.</param>
        /// <param name="webserver">Web server settings.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <returns>True when the file was written.</returns>
        public static bool WriteHealthcheckFile(string path, WebserverSettings webserver, LoggingModule logging)
        {
            if (String.IsNullOrWhiteSpace(path) || webserver == null) return false;
            try
            {
                File.WriteAllText(path, LivenessUrl(webserver));
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                logging?.Warn(_Header + "could not write the health check URL to " + path + ": " + e.Message);
                return false;
            }
        }

        private static async Task LivenessAsync(HttpContextBase ctx)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = Constants.TextContentType;
            ctx.Response.Headers.Set("Cache-Control", "no-store");
            if (ctx.Request.Method == HttpMethod.HEAD) await ctx.Response.Send().ConfigureAwait(false);
            else await ctx.Response.Send("OK").ConfigureAwait(false);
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

        /// <summary>
        /// Remove default response headers that a proxy must not add. Watson 8 no longer ships them, but settings files
        /// written with earlier versions list them under <c>Webserver.Headers.DefaultHeaders</c>, and the web server adds
        /// its defaults to every response that lacks them. <c>Accept</c>, <c>Accept-Language</c>, <c>Accept-Charset</c>,
        /// and <c>Host</c> are request headers that mean nothing on a response and leak the container host name; they
        /// are removed whatever their value. The old stock <c>Cache-Control: no-cache</c> would change the cacheability
        /// of every proxied response that has no <c>Cache-Control</c> of its own; it is removed only when it still has
        /// that value, so another one configured on purpose stays. Management API, OpenAPI, and Swagger responses
        /// still get <c>no-cache</c> through the pre-routing hook.
        /// </summary>
        /// <param name="settings">Web server settings; may be null.</param>
        public static void RemoveRequestHeaderDefaults(WebserverSettings settings)
        {
            if (settings?.Headers?.DefaultHeaders == null) return;
            foreach (string name in RequestOnlyDefaultHeaders) settings.Headers.DefaultHeaders.Remove(name);
            if (settings.Headers.DefaultHeaders.TryGetValue("Cache-Control", out string cacheControl)
                && String.Equals(cacheControl?.Trim(), "no-cache", StringComparison.OrdinalIgnoreCase))
                settings.Headers.DefaultHeaders.Remove("Cache-Control");
        }

        /// <summary>
        /// Request headers that earlier web server versions shipped as response defaults; see <see cref="RemoveRequestHeaderDefaults"/>.
        /// </summary>
        public static readonly IReadOnlyList<string> RequestOnlyDefaultHeaders = new[] { "Accept", "Accept-Language", "Accept-Charset", "Host" };

        private async Task PreRoutingAsync(HttpContextBase ctx)
        {
            bool infrastructure = IsInfrastructurePath(ctx?.Request?.Url?.RawWithoutQuery);
            // Infrastructure routes (the management API) read their bodies themselves; gateway routes stream large ones.
            await GatewayService.BufferRequestBodyAsync(ctx, !infrastructure).ConfigureAwait(false);
            if (!infrastructure) return;
            ctx.Response.Headers.Set("Access-Control-Allow-Origin", "*");
            ctx.Response.Headers.Set("Access-Control-Allow-Methods", "OPTIONS, HEAD, GET, PUT, POST, DELETE, PATCH");
            ctx.Response.Headers.Set("Access-Control-Allow-Headers", "*");
            // Management responses carry state that changes; the gateway's own responses leave caching to the origin.
            if (ctx.Response.Headers.Get("Cache-Control") == null) ctx.Response.Headers.Set("Cache-Control", "no-cache");
        }

        #endregion
    }
}
