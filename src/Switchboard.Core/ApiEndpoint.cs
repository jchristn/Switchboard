namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Policies;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Models;

    /// <summary>
    /// API endpoint.
    /// </summary>
    public class ApiEndpoint : IEndpointPolicies
    {
        #region Public-Members

        /// <summary>
        /// Unique identifier for this API endpoint.
        /// </summary>
        public string Identifier { get; set; } = null;

        /// <summary>
        /// Name for this API endpoint.
        /// </summary>
        public string Name { get; set; } = null;

        /// <summary>
        /// Number of milliseconds to wait before considering the request to be timed out.
        /// Default is 60 seconds.
        /// </summary>
        public int TimeoutMs
        {
            get
            {
                return _TimeoutMs;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(TimeoutMs));
                _TimeoutMs = value;
            }
        }

        /// <summary>
        /// Load-balancing mode.
        /// </summary>
        public LoadBalancingMode LoadBalancing { get; set; } = LoadBalancingMode.RoundRobin;

        /// <summary>
        /// True to enable sticky sessions (session affinity). When enabled, requests are consistently
        /// hashed to the same origin using <see cref="StickySessionHeader"/> when set, or the client IP
        /// address otherwise, overriding the base load-balancing mode. Default is false.
        /// </summary>
        public bool StickySessionEnabled { get; set; } = false;

        /// <summary>
        /// Name of the request header whose value is the sticky-session affinity key. When null (the
        /// default) and sticky sessions are enabled, the client IP address is used instead.
        /// </summary>
        public string StickySessionHeader { get; set; } = null;

        /// <summary>
        /// Maximum number of additional origins to try after a failed attempt (transport error or, when
        /// <see cref="RetryOn5xx"/> is enabled, an upstream 5xx) before returning an error. Retries apply
        /// only to idempotent methods and only while no response bytes have been sent. Default is 0.
        /// Minimum is 0. Maximum is 10. Values are clamped into range.
        /// </summary>
        public int MaxRetries
        {
            get => _MaxRetries;
            set
            {
                if (value < 0) value = 0;
                if (value > 10) value = 10;
                _MaxRetries = value;
            }
        }

        /// <summary>
        /// True to treat an upstream 5xx response as a retryable failure when <see cref="MaxRetries"/> is
        /// greater than 0. Default is true.
        /// </summary>
        public bool RetryOn5xx { get; set; } = true;

        /// <summary>
        /// Boolean indicating whether or not the auth context header should be included for authenticated requests.
        /// </summary>
        public bool IncludeAuthContextHeader { get; set; } = true;

        /// <summary>
        /// True to terminate HTTP/1.0 requests.
        /// </summary>
        public bool BlockHttp10 { get; set; } = false;

        /// <summary>
        /// True to send the client's <c>Host</c> header (the <c>:authority</c> pseudo-header on HTTP/2 and HTTP/3) to
        /// the origin unchanged, instead of the origin's <c>hostname:port</c>. Default is false. A request
        /// <see cref="HeaderRules"/> rule that sets <c>Host</c> takes precedence. For https origins the TLS server
        /// name (SNI) and the certificate check still use the origin's <c>Connection.Tls.ServerName</c>, or its
        /// hostname when none is set.
        /// </summary>
        public bool PreserveHost { get; set; } = false;

        /// <summary>
        /// True to send the request path to the origin exactly as received or rewritten, with '.' and '..' segments and
        /// percent-encoding preserved, and to allow such segments in a decision's RewritePath. Only for origins that treat
        /// the path as an opaque key; route matching, IP filters, and every path-based policy still see the path as
        /// received. Default false (7.1.0 behavior). 7.2.0.
        /// </summary>
        /// <remarks>
        /// Security: an origin that does resolve dot segments may then serve a path that no route or policy of this
        /// endpoint checked (a request for <c>/public/../admin</c> matches a <c>/public/</c> route). Turn it on only for
        /// origins that treat the path literally. Applies to HTTP requests (static <c>RewriteUrls</c> and decision
        /// rewrites included) and to WebSocket upgrades.
        /// </remarks>
        public bool PreservePathDotSegments { get; set; } = false;

        /// <summary>
        /// True to enable logging of the full request.
        /// </summary>
        public bool LogRequestFull { get; set; } = false;

        /// <summary>
        /// True to log the request body.
        /// </summary>
        public bool LogRequestBody { get; set; } = false;

        /// <summary>
        /// True to log the response body.
        /// </summary>
        public bool LogResponseBody { get; set; } = false;

        /// <summary>
        /// Maximum request body size in bytes; 0 for no limit.  Default is 512MB.
        /// A request that declares a larger Content-Length is answered with 413 before any of its body is read, and
        /// a body with no declared length (chunked, gRPC) is stopped as soon as the bytes read pass the limit.
        /// </summary>
        public long MaxRequestBodySize
        {
            get
            {
                return _MaxRequestBodySize;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MaxRequestBodySize));
                _MaxRequestBodySize = value;
            }
        }

        /// <summary>
        /// Origin server identifiers. In settings files this is written as <c>OriginServers</c> through
        /// <see cref="OriginServerEntries"/>, which also accepts weight, priority, and canary per origin.
        /// </summary>
        [JsonIgnore]
        public List<string> OriginServers
        {
            get
            {
                return _OriginServers;
            }
            set
            {
                if (value == null) value = new List<string>();
                _OriginServers = value;
            }
        }

        /// <summary>
        /// Per-endpoint origin bindings carrying weight, priority tier, and canary header match for each
        /// origin. Populated from endpoint-origin mappings for database-managed endpoints. When empty (for
        /// example, file-configured endpoints), the load balancer treats every entry in
        /// <see cref="OriginServers"/> as a default binding (weight 100, priority 0, no canary).
        /// </summary>
        [JsonIgnore]
        public List<OriginBinding> OriginBindings
        {
            get
            {
                return _OriginBindings;
            }
            set
            {
                if (value == null) value = new List<OriginBinding>();
                _OriginBindings = value;
            }
        }

        /// <summary>
        /// The endpoint's origins as they appear in settings files under <c>OriginServers</c>: each entry is an
        /// origin identifier, or an object such as <c>{ "Identifier": "standby", "Priority": 1 }</c> that also
        /// sets <c>Weight</c> (default 100), <c>Priority</c> (default 0, lower is preferred), <c>CanaryHeader</c>,
        /// and <c>CanaryValue</c>. Reading it returns <see cref="OriginBindings"/>, or a default binding per entry
        /// of <see cref="OriginServers"/> when there are none; setting it sets both.
        /// </summary>
        [JsonPropertyName("OriginServers")]
        [JsonConverter(typeof(OriginServerEntryListConverter))]
        public List<OriginBinding> OriginServerEntries
        {
            get
            {
                if (_OriginBindings.Count > 0) return _OriginBindings;
                List<OriginBinding> defaults = new List<OriginBinding>();
                foreach (string id in _OriginServers)
                {
                    if (!String.IsNullOrEmpty(id)) defaults.Add(new OriginBinding(id));
                }
                return defaults;
            }
            set
            {
                List<OriginBinding> entries = value ?? new List<OriginBinding>();
                List<string> ids = new List<string>();
                List<OriginBinding> bindings = new List<OriginBinding>();
                foreach (OriginBinding b in entries)
                {
                    if (b == null || String.IsNullOrEmpty(b.Identifier)) continue;
                    ids.Add(b.Identifier);
                    bindings.Add(b);
                }
                _OriginServers = ids;
                // Keep the "no bindings means defaults" form when nothing is customized.
                _OriginBindings = bindings.TrueForAll(OriginServerEntryListConverter.IsDefault) ? new List<OriginBinding>() : bindings;
            }
        }

        /// <summary>
        /// Last-used index.
        /// </summary>
        [JsonIgnore]
        public int LastIndex
        {
            get
            {
                return _LastIndex;
            }
            set
            {
                if (value < 0 || value > (_OriginServers.Count - 1)) throw new ArgumentOutOfRangeException(nameof(LastIndex));
                _LastIndex = value;
            }
        }

        /// <summary>
        /// True to use global blocked headers.  Headers in the global blocked headers will not be forwarded from incoming requests to origin servers.
        /// </summary>
        public bool UseGlobalBlockedHeaders { get; set; } = true;

        /// <summary>
        /// Header to add when passing authentication context to an origin server.  
        /// When set, the entire AuthenticationResult object will be JSON serialized and base64 encoded, and passed to the origin server using this header.
        /// </summary>
        public string AuthContextHeader { get; set; } = Constants.AuthContextHeader;

        /// <summary>
        /// Explicit list of blocked headers.  These headers are not forwarded from incoming requests to origin servers.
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
        /// Unauthenticated API endpoints.
        /// </summary>
        public ApiEndpointGroup Unauthenticated
        {
            get
            {
                return _Unauthenticated;
            }
            set
            {
                if (value == null) value = new ApiEndpointGroup();
                _Unauthenticated = value;
            }
        }

        /// <summary>
        /// Authenticated API endpoints.
        /// </summary>
        public ApiEndpointGroup Authenticated
        {
            get
            {
                return _Authenticated;
            }
            set
            {
                if (value == null) value = new ApiEndpointGroup();
                _Authenticated = value;
            }
        }

        /// <summary>
        /// Key is the upper-case HTTP method.
        /// Value is a dictionary where the key is the original URL and the value is the URL to which the request should be directed.
        /// An empty key applies to any method. Source patterns support {name} parameters and a final {*name} catch-all; values
        /// they capture replace {name} or {*name} placeholders in the target, for example /legacy/{*rest} to /v2/{rest}.
        /// </summary>
        public Dictionary<string, Dictionary<string, string>> RewriteUrls
        {
            get
            {
                return _RewriteUrls;
            }
            set
            {
                if (value == null) value = new Dictionary<string, Dictionary<string, string>>();
                _RewriteUrls = value;
            }
        }

        /// <summary>
        /// OpenAPI documentation metadata for routes in this endpoint.
        /// Optional - if not provided, minimal documentation is auto-generated.
        /// </summary>
        public OpenApiEndpointMetadata OpenApiDocumentation
        {
            get
            {
                return _OpenApiDocumentation;
            }
            set
            {
                if (value == null) value = new OpenApiEndpointMetadata();
                _OpenApiDocumentation = value;
            }
        }

        /// <summary>
        /// Enable capture of request body for this endpoint.
        /// Default is false.
        /// </summary>
        public bool CaptureRequestBody { get; set; } = false;

        /// <summary>
        /// Enable capture of response body for this endpoint.
        /// Default is false.
        /// </summary>
        public bool CaptureResponseBody { get; set; } = false;

        /// <summary>
        /// Enable capture of request headers for this endpoint.
        /// Default is true.
        /// </summary>
        public bool CaptureRequestHeaders { get; set; } = true;

        /// <summary>
        /// Enable capture of response headers for this endpoint.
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

#nullable enable

        /// <summary>
        /// Host names this endpoint serves: exact names (<c>api.example.com</c>) or a leading wildcard
        /// (<c>*.example.com</c>, which matches any subdomain but not the apex). Comparison is
        /// case-insensitive and ignores the port. Empty (the default) matches any host. When several
        /// endpoints match a request, exact hosts are preferred over wildcards, and wildcards over "any".
        /// At most 64 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxHosts"/>); the management API rejects more with 400.
        /// </summary>
        public List<string> Hosts
        {
            get => _Hosts;
            set => _Hosts = value ?? new List<string>();
        }

        /// <summary>
        /// Conditions on request headers, query parameters, or cookies that every route of this endpoint
        /// requires in addition to path and method. Default is empty.
        /// At most 64 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxMatchConditions"/>); the management API rejects more with 400.
        /// </summary>
        public List<MatchCondition> MatchConditions
        {
            get => _MatchConditions;
            set => _MatchConditions = value ?? new List<MatchCondition>();
        }

        /// <summary>
        /// Composable match expression (7.4.0): All (AND), Any (OR), and Not groups over conditions
        /// (<see cref="MatchExpression"/>). Combined with <c>MatchConditions</c> by AND: both must hold for the endpoint's
        /// routes to match, and an endpoint with either is tried before endpoints without conditions in its host tier.
        /// Null (the default) adds no condition. At most <see cref="Switchboard.Core.Policies.PolicyValidator.MaxMatchExpressionDepth"/>
        /// levels and <see cref="Switchboard.Core.Policies.PolicyValidator.MaxMatchExpressionNodes"/> nodes; the management
        /// API rejects more with 400.
        /// </summary>
        public MatchExpression? Match { get; set; } = null;

        /// <summary>
        /// Header rules applied to forwarded requests and to responses, in order. Default is empty.
        /// At most 128 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxHeaderRules"/>); the management API rejects more with 400.
        /// </summary>
        public List<HeaderRule> HeaderRules
        {
            get => _HeaderRules;
            set => _HeaderRules = value ?? new List<HeaderRule>();
        }

        /// <summary>
        /// Per-client rate limit. Disabled by default. Never null.
        /// </summary>
        public RateLimitPolicy RateLimit
        {
            get => _RateLimit;
            set => _RateLimit = value ?? new RateLimitPolicy();
        }

        /// <summary>
        /// CORS policy for this endpoint. Null (the default) inherits <c>SwitchboardSettings.Cors</c>.
        /// </summary>
        public CorsPolicy? Cors { get; set; } = null;

        /// <summary>
        /// Session affinity options (key source and cookie affinity). Never null.
        /// </summary>
        public AffinityPolicy Affinity
        {
            get => _Affinity;
            set => _Affinity = value ?? new AffinityPolicy();
        }

        /// <summary>
        /// Built-in authentication (API key, JWT) for authenticated routes. Disabled by default. Never null.
        /// </summary>
        public EndpointAuthenticationPolicy Authentication
        {
            get => _Authentication;
            set => _Authentication = value ?? new EndpointAuthenticationPolicy();
        }

        /// <summary>
        /// IP allow or deny list. Disabled by default. Never null.
        /// </summary>
        public IpFilterPolicy IpFilter
        {
            get => _IpFilter;
            set => _IpFilter = value ?? new IpFilterPolicy();
        }

        /// <summary>
        /// Maintenance mode. Disabled by default. Never null.
        /// </summary>
        public MaintenancePolicy Maintenance
        {
            get => _Maintenance;
            set => _Maintenance = value ?? new MaintenancePolicy();
        }

        /// <summary>
        /// Retry refinements (status codes, backoff, budget, Retry-After). Never null.
        /// </summary>
        public RetryPolicy RetryPolicy
        {
            get => _RetryPolicy;
            set => _RetryPolicy = value ?? new RetryPolicy();
        }

        /// <summary>
        /// Phase-specific timeouts (connect, response headers, idle). Never null.
        /// </summary>
        public TimeoutPolicy Timeouts
        {
            get => _Timeouts;
            set => _Timeouts = value ?? new TimeoutPolicy();
        }

        /// <summary>
        /// Response compression (gzip, Brotli, deflate). Disabled by default. Never null.
        /// </summary>
        public CompressionPolicy Compression
        {
            get => _Compression;
            set => _Compression = value ?? new CompressionPolicy();
        }

        /// <summary>
        /// Response caching. Disabled by default. Never null.
        /// </summary>
        public CachePolicy Cache
        {
            get => _Cache;
            set => _Cache = value ?? new CachePolicy();
        }

        /// <summary>
        /// Explicit key-to-origin pinning rules, evaluated before all other origin selection. Default is empty.
        /// At most 64 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxPinningRules"/>); the management API rejects more with 400.
        /// </summary>
        public List<PinningRule> PinningRules
        {
            get => _PinningRules;
            set => _PinningRules = value ?? new List<PinningRule>();
        }

        /// <summary>
        /// Request history volume controls (enabled, sample rate, errors always kept). Null (the default) inherits
        /// the listener's default, else records every request (see <see cref="HistoryPolicyResolver"/>).
        /// </summary>
        public HistoryPolicy? History { get; set; } = null;

        /// <summary>
        /// Hook settings (<see cref="EndpointHooksPolicy"/>): the key of the decision handler and of the WebSocket interceptor
        /// registered by the embedding application, and their limits. Default has no hooks. Null sets the default. Never null.
        /// </summary>
        public EndpointHooksPolicy Hooks
        {
            get => _Hooks;
            set => _Hooks = value ?? new EndpointHooksPolicy();
        }

        /// <summary>
        /// The request key hashed by the <see cref="LoadBalancingMode.Hash"/> mode (client IP by default), and the mode
        /// used for a request without it (RoundRobin by default); see <see cref="LoadBalancingKeyPolicy"/>. Added in
        /// 7.4.0. Ignored by the other modes. Null sets the default. Never null.
        /// </summary>
        public LoadBalancingKeyPolicy LoadBalancingKey
        {
            get => _LoadBalancingKey;
            set => _LoadBalancingKey = value ?? new LoadBalancingKeyPolicy();
        }

        /// <summary>
        /// What the endpoint does with a request its policies let through (7.4.0): <see cref="EndpointActionEnum.Proxy"/>
        /// (the default) sends it to an origin; <see cref="EndpointActionEnum.Respond"/> answers it from <see cref="Respond"/>
        /// and <see cref="EndpointActionEnum.Redirect"/> from <see cref="Redirect"/>, without an origin. Policies still apply
        /// first (IP filter, maintenance, authentication, the decision hook, rate limit, body size), and the response gets
        /// the endpoint's response decorations (request ID, CORS, response header rules, compression, rate limit headers).
        /// An endpoint that does not proxy must not list origins.
        /// </summary>
        public EndpointActionEnum Action { get; set; } = EndpointActionEnum.Proxy;

        /// <summary>
        /// The response of an endpoint whose <see cref="Action"/> is <see cref="EndpointActionEnum.Respond"/> (7.4.0). Null
        /// (the default) answers such an endpoint with an empty 200.
        /// </summary>
        public StaticResponse? Respond { get; set; } = null;

        /// <summary>
        /// The redirect of an endpoint whose <see cref="Action"/> is <see cref="EndpointActionEnum.Redirect"/> (7.4.0); required
        /// by validation for that action. Default is null.
        /// </summary>
        public RedirectResponse? Redirect { get; set; } = null;

        /// <summary>
        /// Origin response interception (7.4.0): rules evaluated in order on the final origin response; the first whose
        /// <c>Match</c> holds replaces the response (<see cref="ResponseRule"/>). Empty (the default) relays every response.
        /// At most 32 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxResponseRules"/>); the management API
        /// rejects more with 400. Null sets an empty list. Never null.
        /// </summary>
        public List<ResponseRule> ResponseRules
        {
            get => _ResponseRules;
            set => _ResponseRules = value ?? new List<ResponseRule>();
        }

        /// <summary>
        /// Identifiers of the HTTP listeners (<c>Listeners.Http[].Id</c>) this endpoint serves. Empty (the default) serves
        /// every HTTP listener. Requests on any other listener never match this endpoint. A listener this instance does
        /// not have is not an error: the endpoint is inactive on such an instance, so instances with different listener
        /// sets can share one database. At most 64 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxListeners"/>);
        /// the management API rejects more with 400. Null sets an empty list. Never null.
        /// </summary>
        public List<string> Listeners
        {
            get => _Listeners;
            set => _Listeners = value ?? new List<string>();
        }

#nullable restore

        #endregion

        #region Internal-Members

        internal readonly object Lock = new object();

        // Round-robin cursor used by the load balancer. Unvalidated (unlike LastIndex) so it can advance
        // over a filtered candidate subset without the range validation on LastIndex; guarded by Lock.
        internal int RoundRobinIndex = 0;

        #endregion

        #region Private-Members
#nullable enable
        private List<string> _Hosts = new List<string>();
        private List<MatchCondition> _MatchConditions = new List<MatchCondition>();
        private List<HeaderRule> _HeaderRules = new List<HeaderRule>();
        private RateLimitPolicy _RateLimit = new RateLimitPolicy();
        private AffinityPolicy _Affinity = new AffinityPolicy();
        private EndpointAuthenticationPolicy _Authentication = new EndpointAuthenticationPolicy();
        private IpFilterPolicy _IpFilter = new IpFilterPolicy();
        private MaintenancePolicy _Maintenance = new MaintenancePolicy();
        private RetryPolicy _RetryPolicy = new RetryPolicy();
        private TimeoutPolicy _Timeouts = new TimeoutPolicy();
        private CompressionPolicy _Compression = new CompressionPolicy();
        private CachePolicy _Cache = new CachePolicy();
        private List<PinningRule> _PinningRules = new List<PinningRule>();
        private EndpointHooksPolicy _Hooks = new EndpointHooksPolicy();
        private LoadBalancingKeyPolicy _LoadBalancingKey = new LoadBalancingKeyPolicy();
        private List<ResponseRule> _ResponseRules = new List<ResponseRule>();
        private List<string> _Listeners = new List<string>();
#nullable restore

        private int _TimeoutMs = 60000;
        private long _MaxRequestBodySize = (512 * 1024 * 1024);
        private int _MaxRetries = 0;
        private List<string> _OriginServers = new List<string>();
        private List<OriginBinding> _OriginBindings = new List<OriginBinding>();
        private int _LastIndex = 0;
        private List<string> _BlockedHeaders = new List<string>();
        private ApiEndpointGroup _Unauthenticated = new ApiEndpointGroup();
        private ApiEndpointGroup _Authenticated = new ApiEndpointGroup();
        private Dictionary<string, Dictionary<string, string>> _RewriteUrls = new Dictionary<string, Dictionary<string, string>>();
        private OpenApiEndpointMetadata _OpenApiDocumentation = new OpenApiEndpointMetadata();
        private int _MaxCaptureRequestBodySize = 65536;
        private int _MaxCaptureResponseBodySize = 65536;

        #endregion

        #region Constructors-and-Factories

        #endregion

        #region Public-Methods

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ApiEndpoint()
        {

        }

        /// <summary>
        /// Check whether this endpoint serves requests received on a listener: true when <see cref="Listeners"/> is empty,
        /// when <paramref name="listenerId"/> is null (no listener context), or when the list names it (compared without
        /// regard to case).
        /// </summary>
        /// <param name="listenerId">Listener identifier; may be null.</param>
        /// <returns>True when the endpoint serves the listener.</returns>
        public bool ServesListener(string listenerId)
        {
            return ServesListener(_Listeners, listenerId);
        }

        /// <summary>
        /// Check whether a <c>Listeners</c> list serves a listener: true when the list is null or empty, when
        /// <paramref name="listenerId"/> is null, or when the list names it (compared without regard to case).
        /// </summary>
        /// <param name="listeners">Listener identifiers; may be null.</param>
        /// <param name="listenerId">Listener identifier; may be null.</param>
        /// <returns>True when the list serves the listener.</returns>
        public static bool ServesListener(List<string> listeners, string listenerId)
        {
            if (listenerId == null || listeners == null || listeners.Count == 0) return true;
            foreach (string id in listeners)
            {
                if (String.Equals(id, listenerId, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        #endregion

        #region Private-Methods

        #endregion
    }
}
