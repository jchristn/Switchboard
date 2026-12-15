#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Policies;
    using System.Text.Json.Serialization;
    using Switchboard.Core;

    /// <summary>
    /// Origin server configuration.
    /// This class contains only configuration data that is stored in the database.
    /// Runtime state is maintained separately in OriginServerState.
    /// </summary>
    public class OriginServerConfig : IOriginPolicies
    {
        #region Public-Members

        /// <summary>
        /// Unique GUID for this origin server.
        /// Derived deterministically from <see cref="Identifier"/> so it is stable across reads; the
        /// database keys origin servers by identifier and does not persist a GUID column.
        /// </summary>
        public Guid GUID => DeterministicGuid.FromString(Identifier);

        /// <summary>
        /// Unique identifier for this origin server.
        /// Primary key.
        /// </summary>
        public string Identifier
        {
            get => _Identifier;
            set
            {
                if (String.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(Identifier));
                _Identifier = value;
            }
        }

        /// <summary>
        /// Display name for this origin server.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Hostname.
        /// </summary>
        public string Hostname
        {
            get => _Hostname;
            set
            {
                if (String.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(Hostname));
                _Hostname = value;
            }
        }

        /// <summary>
        /// TCP port.
        /// </summary>
        public int Port
        {
            get => _Port;
            set
            {
                if (value < 0 || value > 65535) throw new ArgumentOutOfRangeException(nameof(Port));
                _Port = value;
            }
        }

        /// <summary>
        /// Enable or disable SSL (https to the origin). Ignored for a <see cref="OriginTypeEnum.Tcp"/> origin: the TCP
        /// proxy relays bytes as they are, its health check is a TCP connect, and <c>Connection.Tls</c> is not validated.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// What kind of traffic this origin receives. Default is <see cref="OriginTypeEnum.Http"/>. HTTP endpoints
        /// may reference only <c>Http</c> origins. The default health check follows the type: an HTTP request
        /// for <c>Http</c>, a TCP connect for <c>Tcp</c> (<see cref="HealthCheckRules"/> apply to HTTP checks only).
        /// Stored in the <c>type</c> column.
        /// </summary>
        public OriginTypeEnum Type { get; set; } = OriginTypeEnum.Http;

        /// <summary>
        /// Identifier of another origin whose health, passive ejection, and drain state this origin uses, or
        /// null (the default) for an origin with its own. An origin with a source runs no health check of its
        /// own. The source must exist, must not be this origin, and must not have a <c>HealthFrom</c> of its
        /// own (one level only). Empty is stored as null. Stored in the <c>health_from</c> column.
        /// </summary>
        public string? HealthFrom
        {
            get => _HealthFrom;
            set => _HealthFrom = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Telemetry labels: at most 4 key and value pairs added as attributes to this origin's metrics and
        /// spans. Keys match <c>^[a-z][a-z0-9_]{0,31}$</c> and may not shadow an existing metric attribute;
        /// values are at most 64 characters. Never null; null is stored as empty. Stored as rows in the
        /// <c>origin_labels</c> table.
        /// </summary>
        public Dictionary<string, string> Labels
        {
            get => _Labels;
            set => _Labels = value == null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(value, StringComparer.Ordinal);
        }

        /// <summary>
        /// True while the origin is draining: it gets no new requests, and requests in flight finish. Default is
        /// false. Changed only through <c>POST /origins/{id}/drain</c> and <c>/undrain</c>; the value in a create or
        /// update body is ignored (create stores false, update keeps the stored value). Instances sharing the
        /// database apply it on their next configuration reload. Stored in the <c>draining</c> column.
        /// </summary>
        public bool Draining { get; set; } = false;

        /// <summary>
        /// When the current drain started (UTC), or null when the origin is not draining. Set by the drain route;
        /// ignored in create and update bodies like <see cref="Draining"/>. Stored in the <c>drain_started_utc</c> column.
        /// </summary>
        public DateTime? DrainStartedUtc { get; set; } = null;

        /// <summary>
        /// The options the current drain was started with (7.2.0): its deadline, and whether WebSockets on the origin are
        /// closed at it. Null when the origin is not draining or was drained without options (7.1.0 behavior). Set by the
        /// drain route and <c>SwitchboardOrigins.DrainAsync</c>; ignored in create and update bodies like
        /// <see cref="Draining"/>. Stored in the nullable <c>drain_deadline_ms</c>, <c>drain_close_websockets</c>, and
        /// <c>drain_websocket_close_code</c> columns.
        /// </summary>
        public OriginDrainOptions? DrainOptions { get; set; } = null;

        /// <summary>
        /// Interval at which health is checked against this origin, in milliseconds.
        /// Default is 10 seconds (10000). Minimum is <see cref="OriginServer.MinHealthCheckIntervalMs"/> (250).
        /// Values are not clamped.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is below <see cref="OriginServer.MinHealthCheckIntervalMs"/>.</exception>
        public int HealthCheckIntervalMs
        {
            get => _HealthCheckIntervalMs;
            set => _HealthCheckIntervalMs = OriginServer.CheckHealthCheckIntervalMs(value);
        }

        /// <summary>
        /// HTTP method to use when performing a healthcheck.
        /// Default is GET (7.4.0; HEAD before, which differed from the settings file).
        /// </summary>
        public string HealthCheckMethod
        {
            get => _HealthCheckMethod;
            set
            {
                if (String.IsNullOrEmpty(value)) value = "HEAD";
                _HealthCheckMethod = value.ToUpperInvariant();
            }
        }

        /// <summary>
        /// URL to use when performing a healthcheck.
        /// Default is /.
        /// </summary>
        public string HealthCheckUrl
        {
            get => _HealthCheckUrl;
            set
            {
                if (String.IsNullOrEmpty(value)) value = "/";
                _HealthCheckUrl = value;
            }
        }

        /// <summary>
        /// Number of consecutive failed health checks before marking an origin as unhealthy.
        /// Default is 2.
        /// </summary>
        public int UnhealthyThreshold
        {
            get => _UnhealthyThreshold;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(UnhealthyThreshold));
                _UnhealthyThreshold = value;
            }
        }

        /// <summary>
        /// Number of consecutive successful health checks before marking an origin as healthy.
        /// Default is 2 (7.4.0; 1 before, which differed from the settings file).
        /// </summary>
        public int HealthyThreshold
        {
            get => _HealthyThreshold;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(HealthyThreshold));
                _HealthyThreshold = value;
            }
        }

        /// <summary>
        /// Maximum number of parallel requests to this backend.
        /// Default is 10.
        /// </summary>
        public int MaxParallelRequests
        {
            get => _MaxParallelRequests;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxParallelRequests));
                _MaxParallelRequests = value;
            }
        }

        /// <summary>
        /// Threshold at which 429 rate limit responses are sent.
        /// Default is 30.
        /// </summary>
        public int RateLimitRequestsThreshold
        {
            get => _RateLimitRequestsThreshold;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(RateLimitRequestsThreshold));
                _RateLimitRequestsThreshold = value;
            }
        }

        /// <summary>
        /// True to log requests to this origin.
        /// </summary>
        public bool LogRequest { get; set; } = false;

        /// <summary>
        /// True to log the request body.
        /// </summary>
        public bool LogRequestBody { get; set; } = false;

        /// <summary>
        /// True to log responses from this origin.
        /// </summary>
        public bool LogResponse { get; set; } = false;

        /// <summary>
        /// True to log the response body.
        /// </summary>
        public bool LogResponseBody { get; set; } = false;

        /// <summary>
        /// Enable capture of request body for this origin.
        /// Default is false.
        /// </summary>
        public bool CaptureRequestBody { get; set; } = false;

        /// <summary>
        /// Enable capture of response body for this origin.
        /// Default is false.
        /// </summary>
        public bool CaptureResponseBody { get; set; } = false;

        /// <summary>
        /// Enable capture of request headers for this origin.
        /// Default is true.
        /// </summary>
        public bool CaptureRequestHeaders { get; set; } = true;

        /// <summary>
        /// Enable capture of response headers for this origin.
        /// Default is true.
        /// </summary>
        public bool CaptureResponseHeaders { get; set; } = true;

        /// <summary>
        /// Maximum request body size to capture in bytes.
        /// Default is 64KB.
        /// </summary>
        public int MaxCaptureRequestBodySize
        {
            get => _MaxCaptureRequestBodySize;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MaxCaptureRequestBodySize));
                _MaxCaptureRequestBodySize = value;
            }
        }

        /// <summary>
        /// Maximum response body size to capture in bytes.
        /// Default is 64KB.
        /// </summary>
        public int MaxCaptureResponseBodySize
        {
            get => _MaxCaptureResponseBodySize;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MaxCaptureResponseBodySize));
                _MaxCaptureResponseBodySize = value;
            }
        }

        /// <summary>
        /// Duration, in milliseconds, over which a newly-healthy origin's effective routing weight ramps
        /// from a small floor up to its full weight (slow start), so a cold backend is not flooded the
        /// instant it becomes healthy. Default is 0 (disabled). Minimum is 0. Maximum is 600000 (10 minutes).
        /// Values are clamped into range.
        /// </summary>
        public int SlowStartMs
        {
            get => _SlowStartMs;
            set
            {
                if (value < 0) value = 0;
                if (value > 600000) value = 600000;
                _SlowStartMs = value;
            }
        }

        /// <summary>
        /// Number of consecutive failed proxied requests (transport errors or, when enabled, upstream 5xx)
        /// that ejects this origin from the routing pool via passive health checking. Default is 5.
        /// Minimum is 0 (0 disables passive ejection). Maximum is 1000. Values are clamped into range.
        /// </summary>
        public int MaxFailures
        {
            get => _MaxFailures;
            set
            {
                if (value < 0) value = 0;
                if (value > 1000) value = 1000;
                _MaxFailures = value;
            }
        }

        /// <summary>
        /// Duration, in milliseconds, that an origin remains ejected from the routing pool after passive
        /// health checking trips, before it is eligible for traffic again. Default is 30000 (30 seconds).
        /// Minimum is 1000. Maximum is 3600000 (1 hour). Values are clamped into range.
        /// </summary>
        public int EjectionDurationMs
        {
            get => _EjectionDurationMs;
            set
            {
                if (value < 1000) value = 1000;
                if (value > 3600000) value = 3600000;
                _EjectionDurationMs = value;
            }
        }

        /// <summary>
        /// Longest ejection, in milliseconds, that backoff can reach: an origin ejected again within
        /// <see cref="EjectionBackoffWindowMs"/> of returning has its ejection time doubled each time, up to this
        /// value (or <see cref="EjectionDurationMs"/> when that is larger). Default is 300000 (5 minutes).
        /// Minimum is 1000. Maximum is 3600000 (1 hour). Values are clamped into range.
        /// </summary>
        public int MaxEjectionDurationMs
        {
            get => _MaxEjectionDurationMs;
            set
            {
                if (value < 1000) value = 1000;
                if (value > 3600000) value = 3600000;
                _MaxEjectionDurationMs = value;
            }
        }

        /// <summary>
        /// Window, in milliseconds, after an origin returns from passive ejection during which a new ejection
        /// doubles the previous ejection time. Default is 60000 (1 minute). Minimum is 0 (0 disables backoff).
        /// Maximum is 3600000 (1 hour). Values are clamped into range.
        /// </summary>
        public int EjectionBackoffWindowMs
        {
            get => _EjectionBackoffWindowMs;
            set
            {
                if (value < 0) value = 0;
                if (value > 3600000) value = 3600000;
                _EjectionBackoffWindowMs = value;
            }
        }

        /// <summary>
        /// Timestamp when this record was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Timestamp when this record was last modified.
        /// </summary>
        public DateTime? ModifiedUtc { get; set; } = null;

        /// <summary>
        /// Where this origin is defined on the instance that answered. Set by the management API on every origin it
        /// returns; not stored, and ignored on create and update. <see cref="ConfigurationSourceEnum.SettingsFile"/> means
        /// the origin comes from this instance's settings file, which stays the source of truth, so the management API
        /// refuses to update or delete it (409 <c>SettingsFileOrigin</c>); drain and undrain still work. Default is <see cref="ConfigurationSourceEnum.Database"/>.
        /// </summary>
        public ConfigurationSourceEnum Source { get; set; } = ConfigurationSourceEnum.Database;

        /// <summary>
        /// URL prefix for this origin server.
        /// </summary>
        [JsonIgnore]
        public string UrlPrefix => (Ssl ? "https://" : "http://") + Hostname + ":" + Port;

#nullable enable

        /// <summary>
        /// Additional active health check criteria (expected status codes, body match, headers, Host header,
        /// separate port, probe timeout). Never null.
        /// </summary>
        public HealthCheckRules HealthCheckRules
        {
            get => _HealthCheckRules;
            set => _HealthCheckRules = value ?? new HealthCheckRules();
        }

        /// <summary>
        /// Connection pooling and DNS refresh for proxied requests to this origin. Never null.
        /// </summary>
        public OriginConnectionSettings Connection
        {
            get => _Connection;
            set => _Connection = value ?? new OriginConnectionSettings();
        }

#nullable restore

        #endregion

        #region Private-Members
#nullable enable
        private HealthCheckRules _HealthCheckRules = new HealthCheckRules();
        private OriginConnectionSettings _Connection = new OriginConnectionSettings();
        private string? _HealthFrom = null;
        private Dictionary<string, string> _Labels = new Dictionary<string, string>(StringComparer.Ordinal);
#nullable restore

        private string _Identifier = Guid.NewGuid().ToString();
        private string _Hostname = "localhost";
        private int _Port = 8000;
        private int _HealthCheckIntervalMs = 10000;
        private string _HealthCheckMethod = "GET";
        private string _HealthCheckUrl = "/";
        private int _UnhealthyThreshold = 2;
        private int _HealthyThreshold = 2;
        private int _MaxParallelRequests = 10;
        private int _RateLimitRequestsThreshold = 30;
        private int _MaxCaptureRequestBodySize = 65536;
        private int _MaxCaptureResponseBodySize = 65536;
        private int _SlowStartMs = 0;
        private int _MaxFailures = 5;
        private int _EjectionDurationMs = 30000;
        private int _MaxEjectionDurationMs = 300000;
        private int _EjectionBackoffWindowMs = 60000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OriginServerConfig()
        {
        }

        /// <summary>
        /// Instantiate with identifier.
        /// </summary>
        /// <param name="identifier">Unique identifier.</param>
        public OriginServerConfig(string identifier)
        {
            Identifier = identifier ?? throw new ArgumentNullException(nameof(identifier));
        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
