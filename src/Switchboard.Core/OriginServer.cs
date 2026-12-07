namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Policies;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using Switchboard.Core.Models;
    using WatsonWebserver.Core;

    /// <summary>
    /// Origin server.
    /// </summary>
    public class OriginServer : IOriginPolicies
    {
        #region Public-Members

        /// <summary>
        /// Unique identifier for this origin server.
        /// </summary>
        public string Identifier { get; set; } = null;

        /// <summary>
        /// Name for this origin server.
        /// </summary>
        public string Name { get; set; } = null;

        /// <summary>
        /// Hostname.
        /// </summary>
        public string Hostname
        {
            get
            {
                return _Hostname;
            }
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
            get
            {
                return _Port;
            }
            set
            {
                if (value < 0 || value > 65535) throw new ArgumentOutOfRangeException(nameof(Port));
                _Port = value;
            }
        }

        /// <summary>
        /// Enable or disable SSL.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// Interval at which health is checked against this origin.
        /// Default is 10 seconds (10000).  Minimum is 1 second (1000).
        /// </summary>
        public int HealthCheckIntervalMs
        {
            get
            {
                return _HealthCheckIntervalMs;
            }
            set
            {
                if (value < 1000) throw new ArgumentOutOfRangeException(nameof(HealthCheckIntervalMs));
                _HealthCheckIntervalMs = value;
            }
        }

        /// <summary>
        /// Number of consecutive failed health checks before marking an origin as unhealthy.
        /// </summary>
        public int UnhealthyThreshold
        {
            get
            {
                return _UnhealthyThreshold;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(UnhealthyThreshold));
                _UnhealthyThreshold = value;
            }
        }

        /// <summary>
        /// Number of consecutive successful health checks before marking an origin as healthy.
        /// </summary>
        public int HealthyThreshold
        {
            get
            {
                return _HealthyThreshold;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(HealthyThreshold));
                _HealthyThreshold = value;
            }
        }

        /// <summary>
        /// HTTP method to use when performing a healthcheck.
        /// Default is GET.
        /// </summary>
        public HttpMethod HealthCheckMethod { get; set; } = HttpMethod.GET;

        /// <summary>
        /// URL to use when performing a healthcheck.
        /// Default is /.
        /// </summary>
        public string HealthCheckUrl
        {
            get
            {
                return _HealthCheckUrl;
            }
            set
            {
                if (String.IsNullOrEmpty(value)) value = "/";
                _HealthCheckUrl = value;
            }
        }

        /// <summary>
        /// Boolean indicating if the backend is healthy.
        /// </summary>
        [JsonIgnore]
        public bool Healthy { get; internal set; } = false;

        /// <summary>
        /// Maximum number of parallel requests to this backend.
        /// Default is 10.
        /// </summary>
        public int MaxParallelRequests
        {
            get
            {
                return _MaxParallelRequests;
            }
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
            get
            {
                return _RateLimitRequestsThreshold;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(RateLimitRequestsThreshold));
                _RateLimitRequestsThreshold = value;
            }
        }

        /// <summary>
        /// Duration, in milliseconds, over which a newly-healthy origin's effective routing weight ramps
        /// up from a small floor to full (slow start). Default is 0 (disabled). Minimum is 0. Maximum is
        /// 600000. Values are clamped into range.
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
        /// Consecutive failed proxied requests that ejects this origin from routing via passive health
        /// checking. Default is 5. Minimum is 0 (0 disables passive ejection). Maximum is 1000. Values are
        /// clamped into range.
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
        /// Duration, in milliseconds, this origin stays ejected after passive health checking trips.
        /// Default is 30000. Minimum is 1000. Maximum is 3600000. Values are clamped into range.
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
        /// True to log each request proxied to this origin (method, origin URL, endpoint, request ID, client
        /// address, attempt, and body size) at Debug severity, like the other per-request logging flags.
        /// </summary>
        public bool LogRequest { get; set; } = false;

        /// <summary>
        /// True to log the request body.
        /// </summary>
        public bool LogRequestBody { get; set; } = false;

        /// <summary>
        /// True to log each response from this origin (status, duration, and relayed body size) at Debug
        /// severity, or the failure (timeout phase) when no response arrived.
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
        /// URL.
        /// </summary>
        [JsonIgnore]
        public string UrlPrefix
        {
            get
            {
                return (Ssl ? "https://" : "http://") + Hostname + ":" + Port;
            }
        }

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

        #region Internal-Members

        internal readonly object Lock = new object();
        internal int HealthCheckSuccess = 0;
        internal int HealthCheckFailure = 0;
        internal bool ModelsDiscovered = false;
        internal int ActiveRequests = 0;
        internal int PendingRequests = 0;

        // Runtime health telemetry, maintained by HealthCheckService under Lock and surfaced through
        // OriginServerHealthStatus.FromOrigin. In-memory only; never persisted.
        internal DateTime? FirstCheckUtc = null;
        internal DateTime? LastCheckUtc = null;
        internal DateTime? LastHealthyUtc = null;
        internal DateTime? LastUnhealthyUtc = null;
        internal DateTime? LastStateChangeUtc = null;
        internal long TotalUptimeMs = 0;
        internal long TotalDowntimeMs = 0;

        // Cumulative healthy and unhealthy time including the current, still-open period. Totals are only
        // banked on a state change, so an origin healthy since startup has banked nothing and must have its
        // open period added. Caller must hold Lock. Both are zero until the first health check.
        internal void ComputeUptime(DateTime nowUtc, out long uptimeMs, out long downtimeMs)
        {
            uptimeMs = TotalUptimeMs;
            downtimeMs = TotalDowntimeMs;

            if (LastStateChangeUtc.HasValue)
            {
                long currentPeriodMs = (long)(nowUtc - LastStateChangeUtc.Value).TotalMilliseconds;
                if (currentPeriodMs < 0) currentPeriodMs = 0;

                if (Healthy) uptimeMs += currentPeriodMs;
                else downtimeMs += currentPeriodMs;
            }
        }
        internal string LastError = null;
        internal readonly List<HealthCheckRecord> CheckHistory = new List<HealthCheckRecord>();

        // Passive-health and latency state, maintained by GatewayService from proxied-request outcomes.
        // EwmaLatencyMs is guarded by Lock (double reads/writes are not atomic); the failure counter and
        // ejection deadline are also mutated under Lock alongside the passive-health decision.
        internal double EwmaLatencyMs = 0.0;
        internal bool HasLatencySample = false;
        internal int ConsecutiveProxyFailures = 0;
        internal DateTime? EjectedUntilUtc = null;
        internal SemaphoreSlim Semaphore
        {
            get
            {
                if (_Semaphore == null) _Semaphore = new SemaphoreSlim(_MaxParallelRequests, _MaxParallelRequests);
                return _Semaphore;
            }
            set
            {
                _Semaphore = value;
            }
        }

        #endregion

        #region Private-Members
#nullable enable
        private HealthCheckRules _HealthCheckRules = new HealthCheckRules();
        private OriginConnectionSettings _Connection = new OriginConnectionSettings();
#nullable restore

        private string _Hostname = "localhost";
        private int _Port = 8000;
        private int _HealthCheckIntervalMs = 10000;
        private int _UnhealthyThreshold = 2;
        private int _HealthyThreshold = 2;
        private int _MaxParallelRequests = 10;
        private int _RateLimitRequestsThreshold = 30;
        private string _HealthCheckUrl = "/";
        private SemaphoreSlim _Semaphore = null;
        private int _MaxCaptureRequestBodySize = 65536;
        private int _MaxCaptureResponseBodySize = 65536;
        private int _SlowStartMs = 0;
        private int _MaxFailures = 5;
        private int _EjectionDurationMs = 30000;

        #endregion

        #region Constructors-and-Factories

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
