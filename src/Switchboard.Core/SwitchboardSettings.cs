namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading.Tasks;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using WatsonWebserver.Core;

    /// <summary>
    /// Settings.
    /// </summary>
    public class SwitchboardSettings
    {
        #region Public-Members

        /// <summary>
        /// Logging settings.
        /// </summary>
        public LoggingSettings Logging
        {
            get
            {
                return _Logging;
            }
            set
            {
                if (value == null) value = new LoggingSettings();
                _Logging = value;
            }
        }

        /// <summary>
        /// Endpoints.
        /// </summary>
        public List<ApiEndpoint> Endpoints
        {
            get
            {
                return _Endpoints;
            }
            set
            {
                if (value == null) value = new List<ApiEndpoint>();
                _Endpoints = value;
            }
        }

        /// <summary>
        /// Origin servers.
        /// </summary>
        public List<OriginServer> Origins
        {
            get
            {
                return _Origins;
            }
            set
            {
                if (value == null) value = new List<OriginServer>();
                _Origins = value;
            }
        }

        /// <summary>
        /// TCP endpoints: where the connections accepted on each TCP listener are relayed (at most one per listener).
        /// Entries in the settings file are synced to the database at startup, like <see cref="Endpoints"/>; the
        /// database copy is merged in on every configuration reload. Default is empty. Null sets an empty list. Never null.
        /// </summary>
        public List<TcpEndpoint> TcpEndpoints
        {
            get => _TcpEndpoints;
            set => _TcpEndpoints = value ?? new List<TcpEndpoint>();
        }

        /// <summary>
        /// List of blocked headers.  These headers are not forwarded from incoming requests to origin servers.
        /// </summary>
        public List<string> BlockedHeaders
        {
            get
            {
                return _BlockedHeaders;
            }
            set
            {
                if (value == null) value = new List<string>();
                _BlockedHeaders = value;
            }
        }

        /// <summary>
        /// Deprecated in v7. Before v7 this section configured the single web server that carried both gateway and
        /// management traffic. It is still read, as the management listener's bind and Watson settings (see
        /// <see cref="ApplyLegacyWebserver"/>), with a warning at startup; it no longer carries gateway traffic, which
        /// <see cref="Listeners"/> configures. Use <c>Management.Hostname</c>, <c>Management.Port</c>, and
        /// <c>Management.Ssl</c> instead. Default is null (absent). Restart required.
        /// </summary>
        public WebserverSettings Webserver
        {
            get
            {
                return _Webserver;
            }
            set
            {
                _Webserver = value;
            }
        }

        /// <summary>
        /// The sockets that carry proxied traffic: HTTP listeners and TCP listeners. Endpoints name the listeners they
        /// serve. When endpoints are configured, at least one HTTP listener is required. Default is no listeners. Never
        /// null. Restart required.
        /// </summary>
        public ListenersSettings Listeners
        {
            get
            {
                return _Listeners;
            }
            set
            {
                if (value == null) value = new ListenersSettings();
                _Listeners = value;
            }
        }

        /// <summary>
        /// OpenAPI documentation settings.
        /// Set Enable to true to generate OpenAPI documentation.
        /// </summary>
        public OpenApiDocumentSettings OpenApi
        {
            get
            {
                return _OpenApi;
            }
            set
            {
                if (value == null) value = new OpenApiDocumentSettings();
                _OpenApi = value;
            }
        }

        /// <summary>
        /// Database configuration settings.
        /// Enable to store configuration in database instead of JSON file.
        /// </summary>
        public DatabaseSettings Database
        {
            get
            {
                return _Database;
            }
            set
            {
                if (value == null) value = new DatabaseSettings();
                _Database = value;
            }
        }

        /// <summary>
        /// Management API settings.
        /// Enable to expose REST API for configuration management.
        /// </summary>
        public ManagementSettings Management
        {
            get
            {
                return _Management;
            }
            set
            {
                if (value == null) value = new ManagementSettings();
                _Management = value;
            }
        }

        /// <summary>
        /// Request history capture settings.
        /// Enable to capture and store request/response history.
        /// </summary>
        public RequestHistorySettings RequestHistory
        {
            get
            {
                return _RequestHistory;
            }
            set
            {
                if (value == null) value = new RequestHistorySettings();
                _RequestHistory = value;
            }
        }

        /// <summary>
        /// Traffic analytics settings (ANALYTICS.md).
        /// </summary>
        public AnalyticsSettings Analytics
        {
            get
            {
                return _Analytics;
            }
            set
            {
                if (value == null) value = new AnalyticsSettings();
                _Analytics = value;
            }
        }

        /// <summary>
        /// Management API history: a record of each request on the management listener (caller, route, status,
        /// duration), kept apart from gateway request history. On by default. Never null.
        /// </summary>
        public ManagementHistorySettings ManagementHistory
        {
            get
            {
                return _ManagementHistory;
            }
            set
            {
                if (value == null) value = new ManagementHistorySettings();
                _ManagementHistory = value;
            }
        }

        /// <summary>
        /// TCP session history settings (v7): one record per connection accepted on a TCP listener, written when it
        /// closes, kept as the TCP history policy decides.
        /// </summary>
        public TcpSessionHistorySettings TcpSessionHistory
        {
            get
            {
                return _TcpSessionHistory;
            }
            set
            {
                if (value == null) value = new TcpSessionHistorySettings();
                _TcpSessionHistory = value;
            }
        }

        /// <summary>
        /// Telemetry settings.
        /// Enable to export metrics, traces, and logs via OpenTelemetry.
        /// </summary>
        public TelemetrySettings Telemetry
        {
            get
            {
                return _Telemetry;
            }
            set
            {
                if (value == null) value = new TelemetrySettings();
                _Telemetry = value;
            }
        }

        /// <summary>
        /// Client identification behind other proxies (trusted proxies, forwarded headers) and the forwarding
        /// headers sent to origins. Never null.
        /// </summary>
        public ForwardingSettings Forwarding
        {
            get
            {
                return _Forwarding;
            }
            set
            {
                if (value == null) value = new ForwardingSettings();
                _Forwarding = value;
            }
        }

        /// <summary>
        /// Where the response cache keeps its entries (memory, a PepperX node, or a Redis server). Endpoints opt in to caching with
        /// their <c>Cache</c> policy. Never null.
        /// </summary>
        public ResponseCacheSettings ResponseCache
        {
            get
            {
                return _ResponseCache;
            }
            set
            {
                if (value == null) value = new ResponseCacheSettings();
                _ResponseCache = value;
            }
        }

        /// <summary>
        /// Automatic TLS certificates from Let's Encrypt or another ACME service. Disabled by default. Never null.
        /// </summary>
        public AcmeSettings Acme
        {
            get
            {
                return _Acme;
            }
            set
            {
                if (value == null) value = new AcmeSettings();
                _Acme = value;
            }
        }

        /// <summary>
        /// Certificates per host name (7.4.0): certificates kept per name and chosen by SNI during the handshake,
        /// on-demand TLS, and the internal certificate authority. Everything is off by default. Never null.
        /// </summary>
        public CertificatesSettings Certificates
        {
            get
            {
                return _Certificates;
            }
            set
            {
                if (value == null) value = new CertificatesSettings();
                _Certificates = value;
            }
        }

        /// <summary>
        /// Default CORS policy for endpoints that do not define their own. Disabled by default, so Switchboard
        /// adds no CORS headers unless configured. Never null.
        /// </summary>
        public CorsPolicy Cors
        {
            get
            {
                return _Cors;
            }
            set
            {
                if (value == null) value = new CorsPolicy();
                _Cors = value;
            }
        }

        /// <summary>
        /// Replacement bodies for responses Switchboard generates itself, keyed by status code. Responses relayed
        /// from origins are never altered. Default is empty. Never null.
        /// </summary>
        public List<ErrorResponseTemplate> ErrorResponses
        {
            get
            {
                return _ErrorResponses;
            }
            set
            {
                if (value == null) value = new List<ErrorResponseTemplate>();
                _ErrorResponses = value;
            }
        }

        /// <summary>
        /// Secret used to sign session-affinity cookies (HMAC-SHA256). When null or empty, a random secret is
        /// generated at startup, so cookies issued by one process are not honored after a restart or by other
        /// instances. Set the same value on every instance behind a load balancer. Default is null.
        /// </summary>
        public string AffinityCookieSecret { get; set; } = null;

        /// <summary>
        /// Where state shared between Switchboard instances is kept: counters of rate limits with <c>Scope</c>
        /// <c>Shared</c>, and affinity learned from response headers. Default is the memory store, which shares
        /// nothing with other instances. Restart required. Never null.
        /// </summary>
        public SharedStateSettings SharedState
        {
            get
            {
                return _SharedState;
            }
            set
            {
                if (value == null) value = new SharedStateSettings();
                _SharedState = value;
            }
        }

        /// <summary>
        /// The hook buffer budget: the most bytes this instance holds at once for decision bodies, buffered responses,
        /// single events or lines, and intercepted WebSocket messages. Default is no limit. Read at start; restart required.
        /// Never null. Added in 7.2.0.
        /// </summary>
        public HookBufferSettings HookBuffers
        {
            get
            {
                return _HookBuffers;
            }
            set
            {
                if (value == null) value = new HookBufferSettings();
                _HookBuffers = value;
            }
        }

        /// <summary>
        /// Scripts in Python, JavaScript, and C# that inspect and change requests and responses, and the interpreters that run
        /// them. Default has no scripts. Read at start; restart required. The management API cannot change it. Never null.
        /// Added in 7.5.0.
        /// </summary>
        public ScriptingSettings Scripting
        {
            get
            {
                return _Scripting;
            }
            set
            {
                if (value == null) value = new ScriptingSettings();
                _Scripting = value;
            }
        }

        /// <summary>
        /// Graceful shutdown: how long the instance keeps serving after it reports not ready, and how long it waits for
        /// requests and connections in flight. Read when the shutdown starts. Never null.
        /// </summary>
        public ShutdownSettings Shutdown
        {
            get
            {
                return _Shutdown;
            }
            set
            {
                if (value == null) value = new ShutdownSettings();
                _Shutdown = value;
            }
        }


        #endregion

        #region Private-Members

        private LoggingSettings _Logging = new LoggingSettings();
        private List<ApiEndpoint> _Endpoints = new List<ApiEndpoint>();
        private List<OriginServer> _Origins = new List<OriginServer>();
        private List<TcpEndpoint> _TcpEndpoints = new List<TcpEndpoint>();
        private WebserverSettings _Webserver = null;
        private ListenersSettings _Listeners = new ListenersSettings();
        private OpenApiDocumentSettings _OpenApi = new OpenApiDocumentSettings();
        private DatabaseSettings _Database = new DatabaseSettings();
        private ManagementSettings _Management = new ManagementSettings();
        private RequestHistorySettings _RequestHistory = new RequestHistorySettings();
        private AnalyticsSettings _Analytics = new AnalyticsSettings();
        private ManagementHistorySettings _ManagementHistory = new ManagementHistorySettings();
        private TcpSessionHistorySettings _TcpSessionHistory = new TcpSessionHistorySettings();
        private TelemetrySettings _Telemetry = new TelemetrySettings();
        private ForwardingSettings _Forwarding = new ForwardingSettings();
        private CorsPolicy _Cors = new CorsPolicy();
        private ResponseCacheSettings _ResponseCache = new ResponseCacheSettings();
        private AcmeSettings _Acme = new AcmeSettings();
        private CertificatesSettings _Certificates = new CertificatesSettings();
        private SharedStateSettings _SharedState = new SharedStateSettings();
        private ShutdownSettings _Shutdown = new ShutdownSettings();
        private HookBufferSettings _HookBuffers = new HookBufferSettings();
        private ScriptingSettings _Scripting = new ScriptingSettings();
        private List<ErrorResponseTemplate> _ErrorResponses = new List<ErrorResponseTemplate>();
        private List<string> _BlockedHeaders = new List<string>
        {
            "alt-svc",
            "connection",
            "date",
            "host",
            "keep-alive",
            "proxy-authorization",
            "proxy-connection",
            "set-cookie",
            "transfer-encoding",
            "upgrade",
            "via",
            "x-forwarded-for",
            "x-request-id"
        };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SwitchboardSettings()
        {

        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a legacy <see cref="Webserver"/> section as the management listener's bind settings: its
        /// <c>Hostname</c>, <c>Port</c>, and <c>Ssl</c> fill each of <c>Management.Hostname</c>, <c>Management.Port</c>,
        /// and <c>Management.Ssl</c> that the settings did not set. A value set in <c>Management</c> wins. Safe to call
        /// more than once.
        /// </summary>
        /// <returns>The deprecation warning to log (naming the replacement, and saying when <c>Management.Port</c>
        /// overrides <c>Webserver.Port</c>), or null when there is no <see cref="Webserver"/> section.</returns>
        public string ApplyLegacyWebserver()
        {
            if (_Webserver == null) return null;

            string warning = "the Webserver section is deprecated: in v7 it only sets the management listener's address, "
                + "port, and TLS (use Management.Hostname, Management.Port, and Management.Ssl instead), and gateway traffic "
                + "is served by Listeners.Http; see docs/V6_TO_V7_MIGRATION.md";

            if (_Management.PortSpecified)
            {
                if (_Management.Port != _Webserver.Port)
                    warning += ". Both Management.Port (" + _Management.Port + ") and Webserver.Port (" + _Webserver.Port
                        + ") are set; Management.Port is used";
            }
            else
            {
                _Management.Port = _Webserver.Port;
            }

            if (!_Management.HostnameSpecified) _Management.Hostname = _Webserver.Hostname;
            if (!_Management.SslSpecified && _Webserver.Ssl != null) _Management.Ssl = _Webserver.Ssl;
            return warning;
        }

        /// <summary>
        /// Read the deprecated <c>Listeners.ShutdownTimeoutMs</c> as <c>Shutdown.DrainTimeoutMs</c> when the settings did
        /// not set <c>Shutdown.DrainTimeoutMs</c>. A value set in <c>Shutdown</c> wins. Safe to call more than once.
        /// </summary>
        /// <returns>The deprecation warning to log, or null when <c>Listeners.ShutdownTimeoutMs</c> is absent.</returns>
        public string ApplyLegacyShutdownTimeout()
        {
            if (_Listeners == null || !_Listeners.ShutdownTimeoutMs.HasValue) return null;

            string warning = "Listeners.ShutdownTimeoutMs is deprecated; use Shutdown.DrainTimeoutMs";
            if (_Shutdown.DrainTimeoutMsSpecified)
            {
                if (_Shutdown.DrainTimeoutMs != _Listeners.ShutdownTimeoutMs.Value)
                    warning += ". Both are set; Shutdown.DrainTimeoutMs (" + _Shutdown.DrainTimeoutMs + ") is used";
            }
            else
            {
                _Shutdown.DrainTimeoutMs = _Listeners.ShutdownTimeoutMs.Value;
            }

            return warning;
        }

        /// <summary>
        /// Build the Watson settings for the management listener: the legacy <see cref="Webserver"/> section when there is
        /// one (keeping its protocol, IO, header, and access control settings, keep-alive included, as written), otherwise
        /// Watson's defaults with keep-alive on (<c>IO.EnableKeepAlive</c> true, as on gateway listeners), with
        /// <c>Hostname</c>, <c>Port</c>, and <c>Ssl</c> taken from <see cref="Management"/>. The returned object shares
        /// <c>Management.Ssl</c>, so a certificate assigned to one is seen by the other. Call
        /// <see cref="ApplyLegacyWebserver"/> first.
        /// </summary>
        /// <returns>Web server settings. Never null.</returns>
        public WebserverSettings BuildManagementWebserverSettings()
        {
            WebserverSettings web = _Webserver;
            if (web == null)
            {
                web = new WebserverSettings();
                web.IO.EnableKeepAlive = true;
            }
            web.Hostname = String.IsNullOrWhiteSpace(_Management.Hostname) ? "*" : _Management.Hostname;
            web.Port = _Management.Port < 0 ? 0 : _Management.Port;
            web.Ssl = _Management.Ssl;
            return web;
        }

        #endregion

        #region Private-Methods

        #endregion
    }
}
