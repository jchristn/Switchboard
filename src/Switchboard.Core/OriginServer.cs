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
        /// Enable or disable SSL (https to the origin). Ignored for a <see cref="OriginTypeEnum.Tcp"/> origin: the TCP
        /// proxy relays bytes as they are, its health check is a TCP connect, and <c>Connection.Tls</c> is not validated.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// What kind of traffic this origin receives. Default is <see cref="OriginTypeEnum.Http"/>. HTTP endpoints
        /// may reference only <c>Http</c> origins. The default health check follows the type: an HTTP request
        /// for <c>Http</c>, a TCP connect for <c>Tcp</c> (<see cref="HealthCheckRules"/> apply to HTTP checks only).
        /// </summary>
        public OriginTypeEnum Type { get; set; } = OriginTypeEnum.Http;

#nullable enable

        /// <summary>
        /// Identifier of another origin whose health, passive ejection, and drain state this origin uses, or
        /// null (the default) for an origin with its own. An origin with a source runs no health check of its
        /// own; its state is read live from the source, not copied. The source must exist, must not be this
        /// origin, and must not have a <c>HealthFrom</c> of its own (one level only). Empty is stored as null.
        /// </summary>
        public string? HealthFrom
        {
            get => _HealthFrom;
            set => _HealthFrom = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Telemetry labels: up to 4 key and value pairs added as attributes to this origin's metrics and spans.
        /// Keys match <c>^[a-z][a-z0-9_]{0,31}$</c> and may not shadow an existing metric attribute; values are
        /// at most 64 characters (see <see cref="Switchboard.Core.Policies.OriginValidator"/>). Never null; null
        /// is stored as empty. The setter copies the dictionary. To change labels at runtime, assign a new
        /// dictionary rather than editing this one in place.
        /// </summary>
        public Dictionary<string, string> Labels
        {
            get => _Labels;
            set => _Labels = value == null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(value, StringComparer.Ordinal);
        }

        /// <summary>
        /// The origin whose health, passive ejection, and drain state this origin uses: the resolved
        /// <see cref="HealthFrom"/> source, or this origin when it has none or the source could not be resolved.
        /// Every decision about whether an origin can take traffic reads its state from this object. The source
        /// is resolved by the health check service whenever the origin list changes. Never null. Thread-safe.
        /// </summary>
        [JsonIgnore]
        public OriginServer StateOwner
        {
            get
            {
                OriginServer? source = Volatile.Read(ref _HealthSource);
                return source ?? this;
            }
        }

        /// <summary>
        /// True when this origin itself has been drained, through the management API (persisted for configured
        /// origins, runtime-only for expanded instances) or, for an expanded instance, because its address left
        /// DNS. A draining origin gets no new requests; requests in flight finish. Whether the origin can take new
        /// requests also depends on its parent and state owner: see <see cref="IsDraining"/>. Default is false.
        /// Not read from or written to the settings file. Thread-safe.
        /// </summary>
        [JsonIgnore]
        public bool Draining
        {
            get => Volatile.Read(ref _Draining) || Volatile.Read(ref _AddressRemoved);
        }

        /// <summary>
        /// When the current drain of this origin started (UTC), or null when <see cref="Draining"/> is false.
        /// Thread-safe.
        /// </summary>
        [JsonIgnore]
        public DateTime? DrainStartedUtc
        {
            get
            {
                long ticks = Interlocked.Read(ref _DrainStartedTicks);
                return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
            }
        }

        /// <summary>
        /// True when this origin takes no new requests because a drain applies to it: its own
        /// (<see cref="Draining"/>), its <see cref="StateOwner"/>'s (a <c>HealthFrom</c> follower drains with its
        /// source), or, for an expanded instance, its <see cref="Parent"/>'s or the parent's state owner's. Origin
        /// selection skips such an origin. Thread-safe.
        /// </summary>
        [JsonIgnore]
        public bool IsDraining
        {
            get => DrainSource != null;
        }

        /// <summary>
        /// The origin whose drain makes this origin draining (this origin, its parent, its state owner, or its
        /// parent's state owner), or null when no drain applies. Thread-safe.
        /// </summary>
        [JsonIgnore]
        public OriginServer? DrainSource
        {
            get
            {
                if (Draining) return this;
                OriginServer? parent = Parent;
                if (parent != null && parent.Draining) return parent;
                OriginServer owner = StateOwner;
                if (!ReferenceEquals(owner, this))
                {
                    if (owner.Draining) return owner;
                    if (owner.Parent != null && owner.Parent.Draining) return owner.Parent;
                }
                if (parent != null)
                {
                    OriginServer parentOwner = parent.StateOwner;
                    if (!ReferenceEquals(parentOwner, parent) && parentOwner.Draining) return parentOwner;
                }
                return null;
            }
        }

        /// <summary>
        /// Requests in flight to this origin: requests being proxied plus requests waiting for a slot
        /// (<see cref="MaxParallelRequests"/>), including open WebSocket tunnels. Thread-safe.
        /// </summary>
        [JsonIgnore]
        public long InFlightRequests
        {
            get
            {
                // Pending first: a request leaves pending only after it was counted active, so reading in this order can
                // count it twice but never miss it.
                long pending = Volatile.Read(ref PendingRequests);
                return pending + Volatile.Read(ref ActiveRequests);
            }
        }

        /// <summary>
        /// Open TCP connections relayed to this origin. Zero until the TCP proxy reports connections through
        /// <see cref="TcpConnectionOpened"/> and <see cref="TcpConnectionClosed"/>. Thread-safe.
        /// </summary>
        [JsonIgnore]
        public long TcpConnections
        {
            get => Interlocked.Read(ref _TcpConnections);
        }

        /// <summary>
        /// Open WebSocket connections relayed to this origin (byte-relayed tunnels and intercepted connections), counted
        /// from the origin's 101 until the connection ends (7.2.0). They are also counted in <see cref="InFlightRequests"/>.
        /// Thread-safe.
        /// </summary>
        [JsonIgnore]
        public long WebSocketConnections
        {
            get => Interlocked.Read(ref _WebSocketConnections);
        }

        /// <summary>
        /// For a virtual instance created from DNS (<see cref="OriginConnectionSettings.ExpandAddresses"/>), the
        /// configured origin it was expanded from; null for a configured origin. Thread-safe.
        /// </summary>
        [JsonIgnore]
        public OriginServer? Parent
        {
            get => Volatile.Read(ref _Parent);
            internal set => Volatile.Write(ref _Parent, value);
        }

        /// <summary>
        /// For a virtual instance, the address it connects to (the hostname is still sent as <c>Host</c> and used for
        /// TLS); null for a configured origin, which connects to whatever its hostname resolves to. Thread-safe.
        /// </summary>
        [JsonIgnore]
        public System.Net.IPAddress? Address
        {
            get => Volatile.Read(ref _Address);
            internal set => Volatile.Write(ref _Address, value);
        }

        /// <summary>
        /// For an origin with <see cref="OriginConnectionSettings.ExpandAddresses"/>, its virtual instances, one per
        /// address from the last DNS refresh (including instances still draining after their address left DNS),
        /// ordered by address. Empty for any other origin, and until the first successful refresh; while empty the
        /// origin is used as an ordinary origin. Instances are runtime-only: they are never stored. Never null; the
        /// list is a snapshot replaced as a whole on each refresh. Thread-safe.
        /// </summary>
        [JsonIgnore]
        public IReadOnlyList<OriginServer> Instances
        {
            get => Volatile.Read(ref _Instances);
            internal set => Volatile.Write(ref _Instances, value ?? Array.Empty<OriginServer>());
        }

        /// <summary>
        /// For a virtual instance discovered from a DNS SRV record (<see cref="OriginConnectionSettings.Srv"/>, 7.4.0), the
        /// SRV target host name it was resolved from (without the trailing dot); null for any other origin. The instance
        /// connects to <see cref="Address"/> on <see cref="Port"/> (the record's port); <c>Host</c> and TLS still use the
        /// origin's <see cref="Hostname"/>. Thread-safe.
        /// </summary>
        [JsonIgnore]
        public string? SrvTarget
        {
            get => Volatile.Read(ref _SrvTarget);
            internal set => Volatile.Write(ref _SrvTarget, value);
        }

        /// <summary>
        /// For a virtual instance discovered from a DNS SRV record (7.4.0), the record's priority (lower is preferred); null
        /// for any other origin.
        /// </summary>
        [JsonIgnore]
        public int? SrvPriority
        {
            get { lock (_DrainLock) return _SrvPriority; }
            internal set { lock (_DrainLock) _SrvPriority = value; }
        }

        /// <summary>
        /// For a virtual instance discovered from a DNS SRV record (7.4.0), the record's weight; null for any other origin.
        /// </summary>
        [JsonIgnore]
        public int? SrvWeight
        {
            get { lock (_DrainLock) return _SrvWeight; }
            internal set { lock (_DrainLock) _SrvWeight = value; }
        }

#nullable restore

        /// <summary>
        /// Smallest <see cref="HealthCheckIntervalMs"/>: 250. 7.2.0 (1000 in earlier versions).
        /// </summary>
        public const int MinHealthCheckIntervalMs = 250;

        /// <summary>
        /// Interval at which health is checked against this origin, in milliseconds.
        /// Default is 10 seconds (10000). Minimum is <see cref="MinHealthCheckIntervalMs"/> (250). Values are not
        /// clamped. A check never starts while the previous check of the same target is still running: a check that
        /// takes longer than the interval is followed by the next one as soon as it finishes.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is below <see cref="MinHealthCheckIntervalMs"/>.</exception>
        public int HealthCheckIntervalMs
        {
            get
            {
                return _HealthCheckIntervalMs;
            }
            set
            {
                _HealthCheckIntervalMs = CheckHealthCheckIntervalMs(value);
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
        /// Longest ejection, in milliseconds, that backoff can reach. An origin ejected again within
        /// <see cref="EjectionBackoffWindowMs"/> of returning has its ejection time doubled each time, up to this
        /// value (or <see cref="EjectionDurationMs"/> when that is larger). Default is 300000. Minimum is 1000.
        /// Maximum is 3600000. Values are clamped into range.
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
        /// doubles the previous ejection time (up to <see cref="MaxEjectionDurationMs"/>). An ejection after the
        /// window uses <see cref="EjectionDurationMs"/> again. Default is 60000. Minimum is 0 (0 disables
        /// backoff). Maximum is 3600000. Values are clamped into range.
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

#nullable enable
        // The resolved HealthFrom source, or null when this origin owns its state. Set by
        // OriginStateResolver.Resolve; read through StateOwner.
        internal OriginServer? HealthSource
        {
            get => Volatile.Read(ref _HealthSource);
            set => Volatile.Write(ref _HealthSource, value);
        }
#nullable restore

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

        // Early return and backoff state for passive ejection, maintained by PassiveEjection under Lock on the
        // state owner. EjectedAtUtc is when the current or last ejection started; EjectionEndedUtc is when it
        // ended (its planned end until it ends early); EjectionBackoffLevel is the number of doublings applied to
        // it; EjectionChecksPassed counts consecutive passing active health checks begun after it started; and
        // EjectionReturnedUtc is the last early return, which starts slow start.
        internal DateTime? EjectedAtUtc = null;
        internal DateTime? EjectionEndedUtc = null;
        internal DateTime? EjectionReturnedUtc = null;
        internal int EjectionBackoffLevel = 0;
        internal int EjectionChecksPassed = 0;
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
        private string? _HealthFrom = null;
        private Dictionary<string, string> _Labels = new Dictionary<string, string>(StringComparer.Ordinal);
        private OriginServer? _HealthSource = null;
        private OriginServer? _Parent = null;
        private System.Net.IPAddress? _Address = null;
        private IReadOnlyList<OriginServer> _Instances = Array.Empty<OriginServer>();
        private string? _SrvTarget = null;
        private int? _SrvPriority = null;
        private int? _SrvWeight = null;
        private int _SrvPriorityRank = 0;
        private long _SrvWeightScaleBits = BitConverter.DoubleToInt64Bits(1.0);
        private bool _Draining = false;
        private bool _AddressRemoved = false;
        private long _DrainStartedTicks = 0;
        private long _TcpConnections = 0;
        private long _WebSocketConnections = 0;
        private OriginDrainOptions? _DrainOptions = null;
        private readonly object _DrainLock = new object();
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
        private int _MaxEjectionDurationMs = 300000;
        private int _EjectionBackoffWindowMs = 60000;

        #endregion

        #region Constructors-and-Factories

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record that the TCP proxy opened a connection to this origin. Call <see cref="TcpConnectionClosed"/>
        /// exactly once when it closes. The count is reported by the drain status API and counts toward an idle
        /// drain. Thread-safe.
        /// </summary>
        public void TcpConnectionOpened()
        {
            Interlocked.Increment(ref _TcpConnections);
        }

        /// <summary>
        /// Record that a TCP connection reported by <see cref="TcpConnectionOpened"/> closed. The count never goes
        /// below zero. Thread-safe.
        /// </summary>
        public void TcpConnectionClosed()
        {
            long after = Interlocked.Decrement(ref _TcpConnections);
            if (after < 0) Interlocked.CompareExchange(ref _TcpConnections, 0, after);
        }

        #endregion

        #region Internal-Methods
#nullable enable

        // Set this origin's own drain flag. Draining again keeps the original start time; startedUtc (when given)
        // is the persisted start time so instances sharing a database agree. options (7.2.0) are the drain's options,
        // null for a drain without them; an undrain clears them. Returns true when the flag changed.
        internal bool ApplyDrain(bool draining, DateTime? startedUtc, OriginDrainOptions? options = null)
        {
            lock (_DrainLock)
            {
                bool was = _Draining;
                _Draining = draining;
                Volatile.Write(ref _DrainOptions, draining && options != null && !options.IsDefault ? options.Clone() : null);
                if (draining)
                {
                    long ticks = (startedUtc ?? (was ? DrainStartedUtc : null) ?? DateTime.UtcNow).ToUniversalTime().Ticks;
                    Interlocked.Exchange(ref _DrainStartedTicks, ticks);
                }
                else if (!_AddressRemoved)
                {
                    Interlocked.Exchange(ref _DrainStartedTicks, 0);
                }
                return was != draining;
            }
        }

        // For an expanded instance: mark that its address left (or came back to) DNS. Returns true when it changed.
        internal bool ApplyAddressRemoved(bool removed)
        {
            lock (_DrainLock)
            {
                bool was = _AddressRemoved;
                _AddressRemoved = removed;
                if (removed && !was && !_Draining) Interlocked.Exchange(ref _DrainStartedTicks, DateTime.UtcNow.Ticks);
                if (!removed && !_Draining) Interlocked.Exchange(ref _DrainStartedTicks, 0);
                return was != removed;
            }
        }

        // For an SRV instance (7.4.0): the rank of its SRV priority among the origin's current targets (0 = lowest value),
        // used as OriginBinding.SubPriority; 0 for any other origin.
        internal int SrvPriorityRank
        {
            get => Volatile.Read(ref _SrvPriorityRank);
            set => Volatile.Write(ref _SrvPriorityRank, value);
        }

        // For an SRV instance (7.4.0): the factor its SRV weight applies to the binding weight (OriginBinding.WeightScale);
        // 1 for any other origin.
        internal double SrvWeightScale
        {
            get => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _SrvWeightScaleBits));
            set => Interlocked.Exchange(ref _SrvWeightScaleBits, BitConverter.DoubleToInt64Bits(value));
        }

        // True while the instance's address is absent from DNS.
        internal bool AddressRemoved
        {
            get => Volatile.Read(ref _AddressRemoved);
        }

        // The interval setters of OriginServer and OriginServerConfig: the value, or the exception for one below the minimum.
        internal static int CheckHealthCheckIntervalMs(int value)
        {
            if (value < MinHealthCheckIntervalMs)
                throw new ArgumentOutOfRangeException(
                    nameof(HealthCheckIntervalMs),
                    "HealthCheckIntervalMs must be at least " + MinHealthCheckIntervalMs + " (was " + value + ").");
            return value;
        }

        // The options of this origin's own drain (7.2.0), or null when it is not draining or was drained without options.
        // Read them from the drain source (DrainSource), whose drain is the one that applies.
        internal OriginDrainOptions? DrainOptions
        {
            get => Volatile.Read(ref _DrainOptions);
        }

        // The deadline of this origin's own drain in milliseconds from its start (7.2.0), or null when its drain gave none:
        // the per-origin lookup that overrides Affinity.DrainTimeoutMs (pins) and TcpEndpoint.DrainTimeoutMs (TCP sessions).
        internal int? DrainDeadlineMs
        {
            get => Volatile.Read(ref _DrainOptions)?.DeadlineMs;
        }

        // A WebSocket to this origin was upgraded (101) or ended.
        internal void WebSocketOpened()
        {
            Interlocked.Increment(ref _WebSocketConnections);
        }

        internal void WebSocketClosed()
        {
            long after = Interlocked.Decrement(ref _WebSocketConnections);
            if (after < 0) Interlocked.CompareExchange(ref _WebSocketConnections, 0, after);
        }

        #endregion

#nullable restore
        #region Private-Methods

        #endregion
    }
}
