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
        /// Webserver settings.
        /// </summary>
        public WebserverSettings Webserver
        {
            get
            {
                return _Webserver;
            }
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(Webserver));
                _Webserver = value;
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


        #endregion

        #region Private-Members

        private LoggingSettings _Logging = new LoggingSettings();
        private List<ApiEndpoint> _Endpoints = new List<ApiEndpoint>();
        private List<OriginServer> _Origins = new List<OriginServer>();
        private WebserverSettings _Webserver = new WebserverSettings();
        private OpenApiDocumentSettings _OpenApi = new OpenApiDocumentSettings();
        private DatabaseSettings _Database = new DatabaseSettings();
        private ManagementSettings _Management = new ManagementSettings();
        private RequestHistorySettings _RequestHistory = new RequestHistorySettings();
        private TelemetrySettings _Telemetry = new TelemetrySettings();
        private ForwardingSettings _Forwarding = new ForwardingSettings();
        private CorsPolicy _Cors = new CorsPolicy();
        private ResponseCacheSettings _ResponseCache = new ResponseCacheSettings();
        private AcmeSettings _Acme = new AcmeSettings();
        private SharedStateSettings _SharedState = new SharedStateSettings();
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

        #endregion

        #region Private-Methods

        #endregion
    }
}
