namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Net.Sockets;
    using System.Reflection;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RestWrapper;
    using SerializationHelper;
    using Switchboard.Core;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Timestamps;
    using UrlMatcher;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using SwitchboardApiErrorResponse = Switchboard.Core.ApiErrorResponse;
    using SwitchboardAuthenticationResultEnum = Switchboard.Core.AuthenticationResultEnum;
    using SwitchboardAuthorizationResultEnum = Switchboard.Core.AuthorizationResultEnum;
    using HttpMethod = WatsonWebserver.Core.HttpMethod;

    /// <summary>
    /// Gateway service: matches requests to endpoints, applies endpoint policies (IP filtering, maintenance,
    /// authentication, rate limiting, CORS, header rules), selects an origin, and proxies the request,
    /// including chunked, server-sent-event, and WebSocket traffic.
    /// </summary>
    public partial class GatewayService : IDisposable
    {
#pragma warning disable CS1998 // Async method lacks 'await' operators and will run synchronously

        #region Public-Members

        /// <summary>
        /// Request history capture service.
        /// If set, requests will be captured for history tracking.
        /// </summary>
        public RequestHistoryCaptureService RequestHistoryService { get; set; } = null;

        /// <summary>
        /// Response cache, used by endpoints whose cache policy is enabled. Null disables caching.
        /// </summary>
        public ResponseCacheService ResponseCache { get; set; } = null;

        /// <summary>
        /// Analytics recorder (ANALYTICS.md): one record per request, written when the request ends, and the origin
        /// connection setups. Null records nothing.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder Analytics
        {
            get => _Analytics;
            set
            {
                _Analytics = value;
                _HttpClients.Analytics = value;
            }
        }

        /// <summary>
        /// This instance's analytics identifier (<c>Analytics.InstanceId</c>), stamped on slow requests. Null stamps an
        /// empty identifier.
        /// </summary>
        public string AnalyticsInstanceId
        {
            get => _AnalyticsInstanceId;
            set => _AnalyticsInstanceId = value;
        }

        /// <summary>
        /// New identifiers of running listeners renamed since startup (shared with the management API and the TCP proxy).
        /// A request's <see cref="RequestFacts.ListenerAlias"/> comes from it. Default is an empty map; null is ignored.
        /// </summary>
        public ListenerAliasMap ListenerAliases
        {
            get => _ListenerAliases;
            set => _ListenerAliases = value ?? _ListenerAliases;
        }

        /// <summary>
        /// WebSocket tunnels open now (upgraded by the origin and not yet closed), all listeners. Thread-safe.
        /// </summary>
        public long WebSocketTunnelsOpen
        {
            get => Interlocked.Read(ref _WebSocketTunnelsOpen);
        }

        /// <summary>
        /// Server-sent event streams being relayed now, all listeners. Thread-safe.
        /// </summary>
        public long SseStreamsOpen
        {
            get => Interlocked.Read(ref _SseStreamsOpen);
        }

        /// <summary>
        /// Limiter for rate limits with <c>Scope</c> <c>Shared</c>, counting in the shared state store. Null makes
        /// such limits count per instance, like <c>Instance</c> scope.
        /// </summary>
        public Switchboard.Core.SharedState.SharedRateLimiter SharedRateLimiter { get; set; } = null;

        /// <summary>
        /// Affinity learned from origin response headers (<c>Affinity.LearnFromResponseHeader</c>). Null disables it.
        /// </summary>
        public Switchboard.Core.SharedState.LearnedAffinityService LearnedAffinity { get; set; } = null;

        /// <summary>
        /// Logging module.
        /// </summary>
        public LoggingModule Logging
        {
            get => _Logging;
            set => _Logging = value ?? throw new ArgumentNullException(nameof(Logging));
        }

        /// <summary>
        /// Smoothing factor (alpha) for the per-origin exponentially-weighted moving average of response
        /// latency used by the <see cref="LoadBalancingMode.LatencyBased"/> mode. Higher values weight
        /// recent samples more heavily. Default is 0.3. Minimum is 0.01. Maximum is 1.0. Values are clamped.
        /// </summary>
        public double EwmaSmoothingFactor
        {
            get => _EwmaSmoothingFactor;
            set
            {
                if (value < 0.01) value = 0.01;
                if (value > 1.0) value = 1.0;
                _EwmaSmoothingFactor = value;
            }
        }

        /// <summary>
        /// Looks up a valid credential by plaintext key for built-in API key authentication
        /// (<c>UseCredentialStore</c>). Set by the daemon when a database is configured. May be null.
        /// </summary>
        public Func<string, CancellationToken, Task<Credential>> CredentialLookup
        {
            get => _CredentialLookup;
            set
            {
                _CredentialLookup = value;
                _CachedCredentials = value == null ? null : new CachedCredentialLookup(value);
            }
        }

        /// <summary>
        /// Per-client rate limiter shared by all endpoints. Exposed for diagnostics and tests.
        /// </summary>
        public RateLimiter RateLimiter
        {
            get => _RateLimiter;
        }

        /// <summary>
        /// HTTP Basic authentication (7.4.0): the verification cache. Exposed for diagnostics and tests.
        /// </summary>
        public BasicAuthenticator BasicAuthenticator
        {
            get => _Basic;
        }

        /// <summary>
        /// Forward authentication (7.4.0): the subrequest client pool and the success cache. Exposed for diagnostics and
        /// tests.
        /// </summary>
        public ForwardAuthenticator ForwardAuthenticator
        {
            get => _ForwardAuth;
        }

        /// <summary>
        /// Pooled HTTP clients used to reach origins. Exposed for diagnostics and tests.
        /// </summary>
        public OriginHttpClientCache HttpClients
        {
            get => _HttpClients;
        }

        /// <summary>
        /// The hook buffer budget of this gateway (<c>SwitchboardSettings.HookBuffers</c>, read when it was constructed).
        /// </summary>
        internal HookBufferBudget HookBuffers
        {
            get => _HookBuffers;
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[GatewayService] ";
        private long _WebSocketTunnelsOpen = 0;
        private long _SseStreamsOpen = 0;
        private SwitchboardSettings _Settings = null;
        private HookBufferBudget _HookBuffers = new HookBufferBudget(0);
        private volatile SwitchboardCallbacks _Callbacks = null;
        private LoggingModule _Logging = null;
        private Serializer _Serializer = null;
        private Random _Random = new Random(Guid.NewGuid().GetHashCode());
        private readonly object _RandomLock = new object();
        private double _EwmaSmoothingFactor = 0.3;
        private bool _IsDisposed = false;

        private readonly RateLimiter _RateLimiter = new RateLimiter();
        private readonly RetryBudget _RetryBudget = new RetryBudget();
        private readonly OriginHttpClientCache _HttpClients = new OriginHttpClientCache();
        private Switchboard.Core.Analytics.AnalyticsRecorder _Analytics = null;
        private static readonly string[] _GrpcStatusValues = BuildGrpcStatusValues();
        private static readonly string[] _StatusCodeValues = BuildStatusCodeValues();
        private string _AnalyticsInstanceId = null;
        private ListenerAliasMap _ListenerAliases = new ListenerAliasMap();
        private readonly JwtAuthenticator _Jwt = new JwtAuthenticator();
        private readonly BasicAuthenticator _Basic = new BasicAuthenticator();
        private readonly ForwardAuthenticator _ForwardAuth = new ForwardAuthenticator();
        private Func<string, CancellationToken, Task<Credential>> _CredentialLookup = null;
        private CachedCredentialLookup _CachedCredentials = null;
        private readonly ConcurrentDictionary<string, IpAddressMatcher> _IpMatchers = new ConcurrentDictionary<string, IpAddressMatcher>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> _Http3DowngradeWarningTicks = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private AffinityCookieCodec _CookieCodec = null;
        private string _CookieSecret = null;
        private readonly object _CookieLock = new object();

        private static readonly PropertyInfo _InnerStreamProperty = null;

        private const int BUFFER_SIZE = 65536;

        #endregion

        #region Constructors-and-Factories

        static GatewayService()
        {
            Type contentLengthStream = typeof(Webserver).Assembly.GetType("WatsonWebserver.Http1.ContentLengthStream");
            _InnerStreamProperty = contentLengthStream?.GetProperty("InnerStream", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="callbacks">Callbacks.</param>
        /// <param name="logging">Logging.</param>
        /// <param name="serializer">Serializer.</param>
        public GatewayService(
            SwitchboardSettings settings,
            SwitchboardCallbacks callbacks,
            LoggingModule logging,
            Serializer serializer)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Callbacks = callbacks ?? throw new ArgumentNullException(nameof(callbacks));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
            // SB-5: one budget per gateway (so per daemon), read now; a settings change applies at the next start.
            _HookBuffers = new HookBufferBudget(settings.HookBuffers.MaxTotalBytes);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The callbacks requests consult: one current instance for every HTTP request, WebSocket upgrades included, read
        /// once per use into a local. Replaced through <see cref="SetCallbacks"/>. Never null. Thread safe.
        /// </summary>
        public SwitchboardCallbacks Callbacks
        {
            get => _Callbacks;
        }

        /// <summary>
        /// Replace the callbacks consulted by requests that start after this call. Thread safe.
        /// </summary>
        /// <param name="callbacks">Callbacks.</param>
        /// <exception cref="ArgumentNullException">Thrown when callbacks is null.</exception>
        public void SetCallbacks(SwitchboardCallbacks callbacks)
        {
            _Callbacks = callbacks ?? throw new ArgumentNullException(nameof(callbacks));
        }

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
                    StopWebSocketDrainTimer();
                    _HttpClients.Dispose();
                    _Jwt.Dispose();
                    _ForwardAuth.Dispose();
                    _Random = null;
                    _Serializer = null;
                    _Logging = null;
                    _Settings = null;
                }

                _IsDisposed = true;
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

        /// <summary>
        /// Initialize the gateway's built-in routes (the homepage and favicon, which a configured endpoint for the same
        /// path takes over) on a web server with no listener context.
        /// </summary>
        /// <param name="webserver">Webserver.</param>
        public void InitializeRoutes(WebserverBase webserver)
        {
            InitializeRoutes(webserver, null);
        }

        /// <summary>
        /// Initialize the gateway's built-in routes (the homepage and favicon, which a configured endpoint for the same
        /// path takes over) on one HTTP listener's web server.
        /// </summary>
        /// <param name="webserver">Webserver.</param>
        /// <param name="listener">The listener the web server serves; may be null (no listener context).</param>
        /// <exception cref="ArgumentNullException">Thrown when webserver is null.</exception>
        public void InitializeRoutes(WebserverBase webserver, HttpListenerSettings listener)
        {
            ArgumentNullException.ThrowIfNull(webserver);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, "/", ctx => GetRootRoute(ctx, listener));
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.HEAD, "/", ctx => HeadRootRoute(ctx, listener));
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, "/favicon.ico", GetFaviconRoute);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.HEAD, "/favicon.ico", HeadFaviconRoute);
        }

        /// <summary>
        /// Route for handling every OPTIONS request on a web server with no listener context. See
        /// <see cref="OptionsRoute(HttpContextBase, HttpListenerSettings)"/>.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <returns>Task.</returns>
        public Task OptionsRoute(HttpContextBase ctx)
        {
            return OptionsRoute(ctx, null);
        }

        /// <summary>
        /// Route for handling every OPTIONS request on a gateway listener. A CORS preflight is answered from the matched
        /// endpoint's CORS policy (or the global default) when that policy is enabled; otherwise an OPTIONS request that
        /// matches an endpoint's OPTIONS route is proxied to the origin, and any other OPTIONS request receives 204 with
        /// an <c>Allow</c> header and no CORS headers. Only endpoints that serve the listener are considered.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <param name="listener">The listener that received the request; may be null (every endpoint is considered).</param>
        /// <returns>Task.</returns>
        public async Task OptionsRoute(HttpContextBase ctx, HttpListenerSettings listener)
        {
            await BufferRequestBodyAsync(ctx).ConfigureAwait(false);
            string path = ctx.Request.Url.RawWithoutQuery;

            RequestFacts facts = BuildFacts(ctx, Guid.NewGuid(), listener);
            facts.AnalyticsMarks.StartTicks = Stopwatch.GetTimestamp();
            facts.AnalyticsMarks.BytesOut = -1;
            facts.AnalyticsMarks.BytesIn = -1;
            facts.AnalyticsMarks.GrpcStatus = -1;
            NameValueCollection headers = ctx.Request.Headers;

            if (CorsEvaluator.IsPreflight("OPTIONS", headers))
            {
                string requestedMethod = (headers.Get("access-control-request-method") ?? "GET").Trim().ToUpperInvariant();
                MatchingApiEndpoint target = RouteMatcher.FindEndpoint(_Settings.Endpoints, requestedMethod, path, facts)
                    ?? RouteMatcher.FindEndpoint(_Settings.Endpoints, "OPTIONS", path, facts);
                CorsPolicy policy = EffectiveCors(target?.Endpoint);

                if (policy != null && policy.Enabled)
                {
                    string corsEndpoint = target?.Endpoint.Identifier ?? "none";
                    bool allowed = CorsEvaluator.IsOriginAllowed(policy, headers.Get("origin"));
                    SwitchboardTelemetry.RecordCorsPreflight(corsEndpoint, allowed);
                    CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.CorsPreflights, facts, target?.Endpoint.Identifier);
                    if (!allowed)
                    {
                        _Logging.Debug(_Header + "CORS preflight from disallowed origin for " + path + " on endpoint " + corsEndpoint);
                        RecordGatewayResponse(ctx, facts, target?.Endpoint, 204, TelemetryLabels.Policy.CorsPreflightRejected);
                    }

                    NameValueCollection preflight = CorsEvaluator.BuildPreflightHeaders(policy, headers);
                    preflight.Add(Constants.RequestIdHeader, facts.RequestId);
                    if (target != null)
                    {
                        facts.EndpointId = target.Endpoint.Identifier;
                        HeaderRuleApplier.Apply(target.Endpoint.HeaderRules, HeaderRulePhaseEnum.Response, preflight, facts);
                    }
                    ctx.Response.StatusCode = 204;
                    ctx.Response.Headers = preflight;
                    await ctx.Response.Send().ConfigureAwait(false);

                    // An allowed preflight is counted only in CorsPreflights; a rejected one is recorded with source Cors.
                    if (!allowed) RecordAnalytics(ctx, facts, target?.Endpoint);

                    // E6: a preflight Switchboard answered is summarized with source Cors (allowed or not).
                    Action<GatewayRequestSummary> preflightCompleted = _Callbacks?.RequestCompleted;
                    if (preflightCompleted != null) ReportCompletion(preflightCompleted, ctx, facts, target?.Endpoint, Switchboard.Core.Models.Analytics.ResponseSourceEnum.Cors);
                    return;
                }
            }

            if (RouteMatcher.FindEndpoint(_Settings.Endpoints, "OPTIONS", path, facts) != null)
            {
                await DefaultRoute(ctx, listener).ConfigureAwait(false);
                return;
            }

            NameValueCollection response = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            response.Add("Allow", String.Join(", ", AllowedMethods(path, facts)));
            response.Add("Vary", "Origin");
            response.Add(Constants.RequestIdHeader, facts.RequestId);
            ctx.Response.StatusCode = 204;
            ctx.Response.Headers = response;
            await ctx.Response.Send().ConfigureAwait(false);

            // E6: an OPTIONS request no endpoint serves, answered with Allow, is summarized with source NoRoute.
            Action<GatewayRequestSummary> optionsCompleted = _Callbacks?.RequestCompleted;
            if (optionsCompleted != null) ReportCompletion(optionsCompleted, ctx, facts, null, Switchboard.Core.Models.Analytics.ResponseSourceEnum.NoRoute);
        }

        /// <summary>
        /// Permissive CORS preflight handler used on the management listener (management API, OpenAPI, Swagger), which
        /// browsers such as the dashboard call cross-origin. Never used on gateway listeners.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <returns>Task.</returns>
        public async Task PermissivePreflightRoute(HttpContextBase ctx)
        {
            NameValueCollection responseHeaders = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);

            string requested = ctx.Request.Headers?.Get("access-control-request-headers");
            string headers = String.IsNullOrWhiteSpace(requested) ? "" : ", " + requested;

            responseHeaders.Add("Access-Control-Allow-Methods", "OPTIONS, HEAD, GET, PUT, POST, DELETE, PATCH");
            responseHeaders.Add("Access-Control-Allow-Headers", "*, Content-Type, X-Requested-With, Authorization" + headers);
            responseHeaders.Add("Access-Control-Expose-Headers", "Content-Type, X-Requested-With" + headers);
            responseHeaders.Add("Access-Control-Allow-Origin", "*");
            responseHeaders.Add("Access-Control-Max-Age", "86400");
            responseHeaders.Add("Accept", "*/*");
            responseHeaders.Add("Accept-Language", "en-US, en");
            responseHeaders.Add("Accept-Charset", "ISO-8859-1, utf-8");
            responseHeaders.Add("Connection", "keep-alive");

            ctx.Response.StatusCode = 200;
            ctx.Response.Headers = responseHeaders;
            await ctx.Response.Send().ConfigureAwait(false);
        }

        /// <summary>
        /// Authenticate request.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <returns>Task.</returns>
        public async Task AuthenticateRequest(HttpContextBase ctx)
        {
        }

        /// <summary>
        /// Default request handler on a web server with no listener context: every endpoint is considered.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <returns>Task.</returns>
        public Task DefaultRoute(HttpContextBase ctx)
        {
            return DefaultRoute(ctx, null);
        }

        /// <summary>
        /// Default request handler for a gateway listener: matches the request against the endpoints that serve the
        /// listener, applies their policies, and proxies it.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <param name="listener">The listener that received the request; may be null (every endpoint is considered).</param>
        /// <returns>Task.</returns>
        public async Task DefaultRoute(HttpContextBase ctx, HttpListenerSettings listener)
        {
            Guid requestGuid = Guid.NewGuid();
            AuthContext authContext = null;
            RequestCaptureContext captureContext = null;
            RequestFacts facts = BuildFacts(ctx, requestGuid, listener);
            ApiEndpoint endpoint = null;
            facts.AnalyticsMarks.StartTicks = Stopwatch.GetTimestamp();
            facts.AnalyticsMarks.BytesOut = -1;
            facts.AnalyticsMarks.BytesIn = -1;
            facts.AnalyticsMarks.GrpcStatus = -1;

            // Bounded labels for the request-level metrics recorded in the finally block. The endpoint
            // identifier stays "none" until a matching endpoint is found.
            string telemetryEndpoint = "none";
            string telemetryMethod = ctx.Request.Method.ToString();
            string telemetryListener = SwitchboardTelemetry.ListenerLabel(facts.ListenerId);
            // SB-5: the request's state, so the hook buffer reservation of a decision body is released however it ends.
            ProxyAttemptState attemptState = null;

            // Start request capture if enabled
            if (RequestHistoryService != null)
            {
                captureContext = RequestHistoryService.BeginCapture(requestGuid);
                captureContext.HttpMethod = ctx.Request.Method.ToString();
                captureContext.RequestPath = ctx.Request.Url.RawWithoutQuery;
                captureContext.QueryString = ctx.Request.Query?.Querystring;
                captureContext.ClientIp = facts.ClientIp;
                captureContext.ListenerId = facts.ListenerId;
                captureContext.RequestBodySize = ctx.Request.ContentLength;

                // Capture request headers
                if (ctx.Request.Headers != null && ctx.Request.Headers.Count > 0)
                {
                    captureContext.RequestHeaders = new Dictionary<string, string>();
                    foreach (string key in ctx.Request.Headers.AllKeys)
                    {
                        if (!String.IsNullOrEmpty(key))
                        {
                            captureContext.RequestHeaders[key] = ctx.Request.Headers.Get(key) ?? "";
                        }
                    }
                }
            }

            try
            {
                // Read once, so a concurrent reassignment never yields a half-applied set.
                SwitchboardCallbacks callbacks = _Callbacks;

                MatchingApiEndpoint match = RouteMatcher.FindEndpoint(_Settings.Endpoints, ctx.Request.Method.ToString(), ctx.Request.Url.RawWithoutQuery, facts);
                if (match == null)
                {
                    // Q1: the application may answer requests that match no endpoint. Continue() falls through to the
                    // usual 400 (or the 404 naming the management port).
                    if (callbacks != null && callbacks.DecideUnmatchedRequests && callbacks.DecideRequest != null)
                    {
                        GatewayDecision unmatched = await RunDecisionHookAsync(ctx, facts, null, null, null, captureContext, callbacks, null).ConfigureAwait(false);
                        if (unmatched == null) return;
                    }

                    string noMatch = DiagnoseNoMatch(ctx.Request.Method.ToString(), ctx.Request.Url.RawWithoutQuery, facts);
                    SwitchboardTelemetry.RecordRouteNoMatch(noMatch);
                    _Logging.Warn(_Header + "no API endpoint found for " + ctx.Request.Method.ToString() + " " + ctx.Request.Url.RawWithoutQuery + " (" + noMatch + " mismatch)");
                    string noMatchPolicy = noMatch == TelemetryLabels.NoMatchReason.Host
                        ? TelemetryLabels.Policy.HostMismatch
                        : (noMatch == TelemetryLabels.NoMatchReason.Predicate ? TelemetryLabels.Policy.PredicateMismatch : TelemetryLabels.Policy.NoRoute);
                    string managementPort = ManagementPortFor(ctx.Request.Url.RawWithoutQuery);
                    if (managementPort != null)
                    {
                        // A v6 script calling the management API on a gateway port: say where it moved (UT-07).
                        await SendErrorAsync(ctx, facts, null, ApiErrorEnum.NotFound,
                            "The management API is served on port " + managementPort + ", not on this gateway port.",
                            captureContext, policy: noMatchPolicy).ConfigureAwait(false);
                        return;
                    }

                    await SendErrorAsync(ctx, facts, null, ApiErrorEnum.BadRequest, "No matching API endpoint found", captureContext, policy: noMatchPolicy).ConfigureAwait(false);
                    return;
                }

                endpoint = match.Endpoint;
                telemetryEndpoint = endpoint.Identifier;
                facts.EndpointId = endpoint.Identifier;
                facts.RouteParameters = match.Parameters;

                // Client-supplied forwarding headers from an untrusted peer are ignored for client resolution
                // and never forwarded as sent (see IsManagedForwardingHeader).
                if (!facts.PeerTrusted && HasForwardingHeaders(ctx.Request.Headers))
                    SwitchboardTelemetry.RecordUntrustedForwardedHeaders(endpoint.Identifier);

                if (captureContext != null)
                {
                    captureContext.EndpointIdentifier = endpoint.Identifier;
                    captureContext.Endpoint = endpoint;
                }

                // Peak concurrency (ANALYTICS.md, metric=concurrency): counted from the match to the end of the request.
                if (_Analytics != null)
                {
                    facts.AnalyticsMarks.InFlightCell = _Analytics.InFlight.Cell(facts.ListenerId, endpoint.Identifier);
                    facts.AnalyticsMarks.Concurrent = facts.AnalyticsMarks.InFlightCell.Open();
                }

                if (endpoint.LogRequestFull)
                    _Logging.Debug(_Header + "incoming request:" + Environment.NewLine + _Serializer.SerializeJson(DescribeRequestForLog(ctx, endpoint, RedactorFor(facts, endpoint)), true));

                #region IP-Filter

                if (endpoint.IpFilter.Enabled && !IsIpPermitted(endpoint.IpFilter, facts.ClientIp))
                {
                    _Logging.Warn(_Header + "client " + LogClientIp(facts, endpoint) + " rejected by IP filter on endpoint " + endpoint.Identifier);
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.Forbidden, "Your address is not permitted to access this endpoint", captureContext, policy: TelemetryLabels.Policy.IpFilter).ConfigureAwait(false);
                    return;
                }

                #endregion

                #region Maintenance

                if (endpoint.Maintenance.Enabled)
                {
                    await SendMaintenanceAsync(ctx, facts, endpoint, captureContext).ConfigureAwait(false);
                    return;
                }

                #endregion

                if (endpoint.BlockHttp10 && ctx.Request.ProtocolVersion.Equals("HTTP/1.0"))
                {
                    _Logging.Debug(_Header + "denying HTTP/1.0 request due to API endpoint configuration");
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.UnsupportedHttpVersion, null, captureContext, captureMessage: "HTTP/1.0 not supported", policy: TelemetryLabels.Policy.Http10Blocked).ConfigureAwait(false);
                    return;
                }

                #region Authentication

                if (match.AuthRequired)
                {
                    authContext = await AuthenticateAsync(ctx, facts, match, captureContext, callbacks).ConfigureAwait(false);
                    if (authContext == null) return;

                    if (!String.IsNullOrEmpty(authContext.Identity)) facts.Identity = authContext.Identity;
                    if (captureContext != null) captureContext.WasAuthenticated = true;
                }

                #endregion

                ProxyAttemptState state = new ProxyAttemptState();
                attemptState = state;

                #region Decision-Hook

                // E3: the application's decision hook, for endpoints that name a handler. Runs after authentication
                // and before rate limiting, so an identity it sets drives the limit, affinity, and pinning. E4: when the
                // endpoint opts in (Hooks.DecisionBodyLimitBytes), RunDecisionHookAsync reads the body first.
                string decisionHandler = endpoint.Hooks.DecisionHandler;
                if (decisionHandler != null)
                {
                    GatewayDecision decision = await RunDecisionHookAsync(ctx, facts, endpoint, decisionHandler, authContext, captureContext, callbacks, state).ConfigureAwait(false);
                    if (decision == null) return;
                    authContext = ApplyContinueDecision(decision, facts, authContext);
                }

                #endregion

                #region Rate-Limit

                if (endpoint.RateLimit.Enabled)
                {
                    string key = RequestKeyResolver.ResolveOrClientIp(facts, endpoint.RateLimit.KeySource, endpoint.RateLimit.KeyName) ?? "unknown";
                    RateLimitDecision decision = endpoint.RateLimit.Scope == RateLimitScopeEnum.Shared && SharedRateLimiter != null
                        ? await SharedRateLimiter.TryAcquireAsync(endpoint.Identifier, key, endpoint.RateLimit).ConfigureAwait(false)
                        : _RateLimiter.TryAcquire(endpoint.Identifier, key, endpoint.RateLimit);
                    if (endpoint.RateLimit.IncludeHeaders && decision.Enforced) state.RateLimit = decision;
                    if (decision.StoreFallback) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.RateLimitStoreFallbacks, facts, endpoint.Identifier);

                    if (!decision.Allowed)
                    {
                        _Logging.Warn(_Header + "rate limit exceeded on endpoint " + endpoint.Identifier + " for key " + RateLimitKeyForLog(endpoint.RateLimit.KeySource, key));
                        SwitchboardTelemetry.RecordRateLimited(endpoint.Identifier, endpoint.RateLimit.KeySource.ToString());
                        CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.RateLimited, facts, endpoint.Identifier);
                        NameValueCollection extra = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                        extra.Add("Retry-After", decision.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture));
                        if (endpoint.RateLimit.IncludeHeaders) AddRateLimitHeaders(extra, decision);
                        await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.SlowDown, "Rate limit exceeded; retry after " + decision.RetryAfterSeconds + " second(s)", captureContext, extraHeaders: extra, captureMessage: "Rate limit exceeded", policy: TelemetryLabels.Policy.RateLimit).ConfigureAwait(false);
                        return;
                    }
                }

                #endregion

                // The request-size limit is origin-independent, so enforce it before selecting an origin.
                if (endpoint.MaxRequestBodySize > 0
                    && (ctx.Request.ContentLength > endpoint.MaxRequestBodySize
                        || (state.HookRequestBody != null && state.HookRequestBody.Length > endpoint.MaxRequestBodySize)))
                {
                    _Logging.Warn(_Header + "request too large from " + LogClientIp(facts, endpoint) + ": " + ctx.Request.ContentLength + " bytes");
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.TooLarge, "Your request was too large", captureContext, captureMessage: "Request too large", policy: TelemetryLabels.Policy.BodyTooLarge).ConfigureAwait(false);
                    return;
                }

                #region Endpoint-Action

                // 7.4.0: an endpoint that answers by itself (Action Respond or Redirect), after its policies and before the
                // response cache and origin selection.
                if (endpoint.Action != EndpointActionEnum.Proxy)
                {
                    await SendEndpointActionAsync(ctx, facts, endpoint, state, captureContext).ConfigureAwait(false);
                    return;
                }

                #endregion

                #region Request-Decompression

                // A compressed body is decoded once, before an origin is chosen, so every attempt sends the same
                // decoded bytes. A streamed body (chunked, or a large declared length) is decoded as it is forwarded
                // (see ProxyRequest). A body buffered for the decision hook was decoded before the hook (E4).
                if (state.RequestCodings == null && endpoint.Compression.DecompressRequests && !await TryDecodeRequestBodyAsync(ctx, facts, endpoint, state, captureContext).ConfigureAwait(false))
                    return;

                #endregion

                #region Request-Body-Filter

                // SB-12: a body already in memory (or read into memory now, within the buffered limit) goes through the
                // decision's request body filter before the cache and origin selection, so a rejection never reaches an
                // origin and the filtered bytes can be retried. A streamed body is filtered as it is forwarded.
                if (facts.RequestBodyFilter != null && !await TryFilterBufferedBodyAsync(ctx, facts, endpoint, state, captureContext).ConfigureAwait(false))
                    return;

                #endregion

                #region Affinity-Cookie

                // cookieResult is the affinity outcome known before selection (miss or invalid_signature);
                // null with a decoded cookie, resolved to hit or stale once an origin is selected.
                string cookieOrigin = null;
                string cookieResult = null;
                AffinityCookieSettings cookieSettings = endpoint.Affinity.Cookie;
                if (cookieSettings.Enabled)
                {
                    if (!facts.Cookies.TryGetValue(cookieSettings.Name, out string cookieValue))
                        cookieResult = TelemetryLabels.AffinityResult.Miss;
                    else if (CookieCodec().TryDecode(cookieValue, endpoint.Identifier, out string decoded))
                        cookieOrigin = decoded;
                    else
                        cookieResult = TelemetryLabels.AffinityResult.InvalidSignature;
                }

                #endregion

                #region WebSocket

                if (UpgradeTunnel.IsWebSocketUpgrade(ctx.Request.Method.ToString(), ctx.Request.Headers))
                {
                    await ProxyWebSocketAsync(ctx, facts, match, authContext, captureContext, requestGuid, cookieOrigin, cookieResult, state).ConfigureAwait(false);
                    return;
                }

                #endregion

                #region Response-Cache

                if (endpoint.Cache.Enabled && ResponseCache != null)
                {
                    // Q4: a request whose decision asks for a response transform neither reads nor fills the cache. Nor
                    // does one whose decision rewrites what the origin is sent (path, query, headers, body), since the key
                    // is the client's URL and the answer may differ per caller, unless the decision names the partition
                    // to cache in (CacheVaryKey). A bypassed request never starts a stale-while-revalidate refresh.
                    GatewayDecision cacheDecision = facts.Decision;
                    if (facts.ResponseTransform != null || (cacheDecision != null && cacheDecision.CacheVaryKey == null && cacheDecision.RewritesRequest))
                        state.Cache = new CacheRequestState { Policy = endpoint.Cache, Bypass = true };
                    else if (await TryServeFromCacheAsync(ctx, facts, endpoint, authContext, captureContext, requestGuid, state, cacheDecision?.CacheVaryKey).ConfigureAwait(false))
                        return;
                }

                // Released when the request ends, after the leader's response has been stored, so waiters find it.
                using ResponseCacheService.FillTicket fillTicket = state.Cache?.Ticket;
                using IDisposable refreshLease = state.Cache?.RefreshLease;

                #endregion

                #region Learned-Affinity

                // The origin recorded for the request's learned key (Affinity.LearnFromResponseHeader). Never logged. The
                // lookup runs on the client's token (a host store is bounded by SharedStateStoreTimeoutMs on top), and a
                // store failure is handled by Affinity.LearnedOnStoreFailure (7.2.0).
                string learnedOrigin = null;
                Switchboard.Core.SharedState.LearnedLookup learnedLookup = Switchboard.Core.SharedState.LearnedLookup.None;
                if (LearnedAffinity != null && Switchboard.Core.SharedState.LearnedAffinityService.IsEnabled(endpoint))
                {
                    state.LearnedKey = Switchboard.Core.SharedState.LearnedAffinityService.ResolveRequestKey(endpoint, facts);
                    if (state.LearnedKey != null)
                    {
                        CancellationToken lookupToken = ClientToken(ctx);
                        try
                        {
                            learnedLookup = await LearnedAffinity.LookupForRequestAsync(endpoint, state.LearnedKey, lookupToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (lookupToken.IsCancellationRequested)
                        {
                            // The client went away during the lookup: nobody is left to answer.
                            facts.AnalyticsMarks.ClientAbortStatus = 499;
                            if (captureContext != null)
                            {
                                captureContext.StatusCode = 499;
                                captureContext.ErrorMessage = "Client disconnected";
                            }
                            AbortClientConnection(ctx);
                            return;
                        }

                        learnedOrigin = learnedLookup.Origin;
                        if (learnedLookup.Reject)
                        {
                            NameValueCollection retryAfter = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                            retryAfter.Add("Retry-After", "1");
                            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "The session routing store is unavailable; retry shortly", captureContext, retryAfter, captureMessage: "Learned affinity store unavailable", policy: TelemetryLabels.Policy.AffinityStoreUnavailable).ConfigureAwait(false);
                            return;
                        }
                    }
                }

                #endregion

                // Select an origin and proxy the request, retrying against other origins on failure when the
                // endpoint permits it and the method is idempotent. Never retry once bytes have been sent.
                HashSet<string> triedOrigins = new HashSet<string>(StringComparer.Ordinal);
                bool idempotent = IsIdempotentMethod(ctx.Request.Method);
                // Non-idempotent requests (POST, PATCH) get the same attempt count, but are retried only when the
                // failed attempt never reached the origin (state.RequestNotSent); see below.
                int maxAttempts = 1 + endpoint.MaxRetries;
                ProxyOutcome outcome = ProxyOutcome.Failed;
                RetryPolicy retryPolicy = endpoint.RetryPolicy;

                _RetryBudget.RecordRequest(endpoint.Identifier, retryPolicy);
                state.TryReserveRetry = () =>
                {
                    if (_RetryBudget.TryAcquireRetry(endpoint.Identifier, retryPolicy)) return true;
                    SwitchboardTelemetry.RecordRetryBudgetExhausted(endpoint.Identifier);
                    CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.RetryBudgetExhausted, facts, endpoint.Identifier);
                    return false;
                };

                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    if (attempt > 0)
                    {
                        if (!state.RetryReserved && !state.TryReserveRetry())
                        {
                            _Logging.Warn(_Header + "retry budget exhausted for endpoint " + endpoint.Identifier + "; not retrying request " + requestGuid.ToString());
                            break;
                        }

                        state.RetryReserved = false;
                        int delay = Math.Max(state.RetryAfterMs, retryPolicy.ComputeBackoffMs(attempt, SharedRandom()));
                        if (state.RetryAfterMs > 0)
                        {
                            SwitchboardTelemetry.RecordRetryAfterHonored(endpoint.Identifier);
                            CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.RetryAfterHonored, facts, endpoint.Identifier, facts.AnalyticsMarks.Origin);
                        }
                        SwitchboardTelemetry.RecordRetryDelay(endpoint.Identifier, delay / 1000.0);
                        state.RetryAfterMs = 0;
                        if (delay > 0) await Task.Delay(delay).ConfigureAwait(false);
                    }

                    OriginSelection selection = FindOriginServer(endpoint, facts, cookieOrigin, triedOrigins, learnedOrigin);
                    if (attempt == 0 && (selection.Origin == null || selection.Rejected) && retryPolicy.WaitForOriginMs > 0
                        && (state.Cache == null || !state.Cache.RefreshOnly))
                    {
                        // 7.4.0 hold-until-available: only the first selection waits, before anything reached an origin.
                        selection = await WaitForOriginAsync(ctx, endpoint, facts, cookieOrigin, triedOrigins, learnedOrigin, selection).ConfigureAwait(false);
                        if (selection == null)
                        {
                            facts.AnalyticsMarks.ClientAbortStatus = 499;
                            if (captureContext != null)
                            {
                                captureContext.StatusCode = 499;
                                captureContext.ErrorMessage = "Client disconnected while waiting for an available origin";
                            }
                            AbortClientConnection(ctx);
                            return;
                        }
                    }
                    if (attempt == 0 && state.LearnedKey != null && LearnedAffinity != null
                        && await LearnedAffinity.OnSelectedForRequestAsync(endpoint, state.LearnedKey, learnedLookup, selection, ctx.Request.Method == HttpMethod.DELETE).ConfigureAwait(false))
                        state.LearnedHitOrigin = learnedOrigin;
                    if (selection.Rejected)
                    {
                        _Logging.Warn(_Header + "pinning rule '" + (selection.MatchedRule?.Name ?? selection.MatchedRule?.Origin) + "' requires unavailable origin " + selection.MatchedRule?.Origin + " for endpoint " + endpoint.Identifier);
                        if (await TryServeStaleOnErrorAsync(ctx, facts, endpoint, captureContext, requestGuid, state, "pinned origin unavailable").ConfigureAwait(false)) return;
                        await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "The origin assigned to your request is unavailable", captureContext, captureMessage: "Pinned origin unavailable", policy: TelemetryLabels.Policy.PinnedUnavailable).ConfigureAwait(false);
                        return;
                    }

                    OriginServer origin = selection.Origin;
                    if (origin == null) break;
                    triedOrigins.Add(origin.Identifier);
                    facts.OriginId = origin.Identifier;

                    RecordSelectionTelemetry(endpoint, origin, selection, attempt, cookieSettings.Enabled, cookieResult);
                    if (attempt == 0) CountAffinity(facts, endpoint, origin, learnedOrigin, cookieOrigin);
                    if (attempt > 0) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.Retries, facts, endpoint.Identifier, OriginKey(origin));

                    // No new cookie names a draining origin (D23); a draining origin is only chosen for an existing pin.
                    state.AffinityCookie = null;
                    if (cookieSettings.Enabled && !origin.IsDraining && !String.Equals(cookieOrigin, origin.Identifier, StringComparison.Ordinal))
                        state.AffinityCookie = AffinityCookieCodec.BuildSetCookie(cookieSettings, CookieCodec().Encode(endpoint.Identifier, origin.Identifier), facts.Scheme == "https");

                    if (captureContext != null)
                    {
                        captureContext.OriginIdentifier = origin.Identifier;
                        captureContext.Origin = origin;
                    }

                    if (captureContext != null
                        && (state.HookRequestBody != null || !IsStreamedRequestBody(ctx))
                        && (_Settings.RequestHistory.CaptureRequestBody || endpoint.CaptureRequestBody || origin.CaptureRequestBody))
                    {
                        CaptureBufferedRequestBody(captureContext, state.DecodedRequestBody ?? state.HookRequestBody ?? ctx.Request.DataAsBytes);
                    }

                    int totalRequests =
                        Volatile.Read(ref origin.ActiveRequests) +
                        Volatile.Read(ref origin.PendingRequests);

                    if (totalRequests > origin.RateLimitRequestsThreshold)
                    {
                        _Logging.Warn(_Header + "too many active requests for origin " + origin.Identifier + ", sending 429 response to request from " + LogClientIp(facts, endpoint));
                        await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.SlowDown, null, captureContext, captureMessage: "Rate limit exceeded", policy: TelemetryLabels.Policy.OriginCapacity).ConfigureAwait(false);
                        return;
                    }

                    Interlocked.Increment(ref origin.PendingRequests);
                    if (!OriginSelector.MayStart(origin, selection.Reason, endpoint.Affinity.DrainTimeoutMs, DateTime.UtcNow))
                    {
                        // A drain started after the selection: give the count back and select again, as the same attempt.
                        Interlocked.Decrement(ref origin.PendingRequests);
                        triedOrigins.Remove(origin.Identifier);
                        if (attempt == 0) facts.OriginId = null;
                        else state.RetryReserved = true;
                        attempt--;
                        continue;
                    }

                    bool lastAttempt = (attempt == maxAttempts - 1);
                    state.TimeoutPhase = null;
                    state.RequestNotSent = false;
                    outcome = await ProxyRequest(
                        requestGuid,
                        ctx,
                        match,
                        origin,
                        authContext,
                        facts,
                        state,
                        captureContext,
                        // A non-idempotent request's response is always relayed, never held back for a retry.
                        lastAttempt || !idempotent,
                        attempt,
                        selection.MatchedRule).ConfigureAwait(false);

                    if (outcome == ProxyOutcome.Completed) break;

                    if (state.Cache != null && state.Cache.RefreshOnly && outcome != ProxyOutcome.Failed)
                    {
                        // The client already has its (stale) answer; a refresh that failed is simply dropped.
                        _Logging.Debug(_Header + "background cache refresh for endpoint " + endpoint.Identifier + " ended with " + outcome + " for request " + requestGuid.ToString());
                        return;
                    }

                    if (state.RequestBody?.Filter != null && state.RequestBody.Filter.Failed)
                    {
                        // SB-12: the request body filter rejected or failed while the body streamed. The upstream request
                        // was aborted, so the origin never got the end of the body. Never retried, never failed over, and
                        // not counted against the origin.
                        await SendRequestBodyFilterFailureAsync(ctx, facts, endpoint, state.RequestBody.Filter, captureContext).ConfigureAwait(false);
                        return;
                    }

                    // 7.6.1: the request ends here with an error of the gateway's own, and an HTTP/1.1 client may still be
                    // sending: read the rest first, as after a refusal, so the client sees the error rather than a reset.
                    if (outcome != ProxyOutcome.ClientDisconnected && !ctx.Response.ResponseStarted && NeedsLinger(ctx, state.RequestBody))
                        await DiscardStoppedBodyAsync(ctx, state.RequestBody).ConfigureAwait(false);

                    if (state.RequestBody != null && state.RequestBody.Malformed)
                    {
                        // A streamed compressed body turned out not to be valid for its Content-Encoding. Never retried.
                        _Logging.Warn(_Header + "streamed request body from " + LogClientIp(facts, endpoint) + " could not be decoded for endpoint " + endpoint.Identifier);
                        if (!ctx.Response.ResponseStarted && !ctx.Response.ResponseSent)
                        {
                            ctx.Response.ChunkedTransfer = false;
                            ctx.Response.ServerSentEvents = false;
                            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadRequest, "The request body could not be decoded", captureContext, captureMessage: "Request body could not be decoded", policy: TelemetryLabels.Policy.BadContentEncoding).ConfigureAwait(false);
                        }
                        else
                        {
                            if (captureContext != null) captureContext.ErrorMessage = "Request body could not be decoded";
                            facts.AnalyticsMarks.Policy = TelemetryLabels.Policy.BadContentEncoding;
                            AbortClientConnection(ctx);
                        }
                        return;
                    }

                    if (state.RequestBody != null && state.RequestBody.LimitExceeded)
                    {
                        // A streamed body has no declared length to check up front; it was stopped when the bytes
                        // read (decoded bytes, for a decompressed body) passed the limit, before any of the excess
                        // reached the origin. Never retried.
                        _Logging.Warn(_Header + "streamed request body from " + LogClientIp(facts, endpoint) + " passed the limit for endpoint " + endpoint.Identifier);
                        if (!ctx.Response.ResponseStarted && !ctx.Response.ResponseSent)
                        {
                            ctx.Response.ChunkedTransfer = false;
                            ctx.Response.ServerSentEvents = false;
                            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.TooLarge, "Your request was too large", captureContext, captureMessage: "Request too large", policy: TelemetryLabels.Policy.BodyTooLarge).ConfigureAwait(false);
                        }
                        else
                        {
                            if (captureContext != null) captureContext.ErrorMessage = "Request too large";
                            facts.AnalyticsMarks.Policy = TelemetryLabels.Policy.BodyTooLarge;
                            AbortClientConnection(ctx);
                        }
                        return;
                    }

                    if (outcome == ProxyOutcome.ClientDisconnected)
                    {
                        // Nobody is left to answer, and no other origin is tried.
                        facts.AnalyticsMarks.ClientAbortStatus = ctx.Response.ResponseStarted ? ctx.Response.StatusCode : 499;
                        if (captureContext != null)
                        {
                            captureContext.StatusCode = facts.AnalyticsMarks.ClientAbortStatus;
                            captureContext.ErrorMessage = "Client disconnected";
                        }
                        AbortClientConnection(ctx);
                        return;
                    }

                    if (outcome == ProxyOutcome.FailedResponseStarted && !ctx.Response.ResponseStarted && !ctx.Response.ResponseSent)
                    {
                        // The relay failed before any byte reached the client (the origin's body failed before
                        // its first read completed), so a proper error can still be sent instead of letting the web
                        // server fall back to a bare 500.
                        _Logging.Warn(_Header + "streaming response from " + origin.Identifier + " failed before any bytes were sent to the client for request " + requestGuid.ToString());
                        ctx.Response.ChunkedTransfer = false;
                        ctx.Response.ServerSentEvents = false;
                        if (await TryServeStaleOnErrorAsync(ctx, facts, endpoint, captureContext, requestGuid, state, "response failed before relay").ConfigureAwait(false)) return;
                        if (state.TimeoutPhase != null)
                            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "Origin " + state.TimeoutPhase.Replace('_', ' ') + " timeout", captureContext, captureMessage: "Origin " + state.TimeoutPhase + " timeout", policy: TelemetryLabels.Policy.Timeout).ConfigureAwait(false);
                        else
                            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadGateway, "The origin response failed before it could be relayed", captureContext, captureMessage: "Origin response failed before relay", policy: TelemetryLabels.Policy.RelayFailed).ConfigureAwait(false);
                        return;
                    }

                    if (outcome == ProxyOutcome.FailedResponseStarted)
                    {
                        _Logging.Warn(_Header + "streaming response from " + origin.Identifier + " failed after bytes were sent; cannot retry request " + requestGuid.ToString());
                        facts.AnalyticsMarks.Policy = state.TimeoutPhase != null ? TelemetryLabels.Policy.Timeout : TelemetryLabels.Policy.RelayFailed;
                        if (captureContext != null)
                        {
                            captureContext.StatusCode = ctx.Response.StatusCode;
                            captureContext.ErrorMessage = state.TimeoutPhase != null
                                ? "Origin response idle timeout after response started"
                                : "Origin response failed after response started";
                        }

                        // Abort the client connection rather than letting the web server finish the body
                        // normally, so the client can tell the response was truncated.
                        AbortClientConnection(ctx);
                        return;
                    }

                    if (state.RequestBody != null && state.RequestBody.Started)
                    {
                        // Part of a streamed body already went to the failed origin and is no longer available, so
                        // another origin would get a truncated body.
                        _Logging.Warn(_Header + "attempt " + (attempt + 1) + " to origin " + origin.Identifier + " failed for endpoint " + endpoint.Identifier + " after the streamed request body was sent; not retried");
                        break;
                    }

                    if (!idempotent && !state.RequestNotSent)
                    {
                        _Logging.Warn(_Header + "attempt " + (attempt + 1) + " to origin " + origin.Identifier + " failed for endpoint " + endpoint.Identifier + "; " + ctx.Request.Method + " may have reached the origin, so it is not retried");
                        break;
                    }

                    if (!lastAttempt)
                    {
                        SwitchboardTelemetry.RecordFailover(endpoint.Identifier, origin.Identifier);
                        CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.Failovers, facts, endpoint.Identifier, OriginKey(origin));
                    }
                    _Logging.Warn(_Header + "attempt " + (attempt + 1) + " to origin " + origin.Identifier + " failed for endpoint " + endpoint.Identifier + (lastAttempt ? "; no further origins to try" : "; retrying against another origin"));
                }

                if (outcome != ProxyOutcome.Completed)
                {
                    if (state.Cache != null && state.Cache.RefreshOnly)
                    {
                        _Logging.Debug(_Header + "background cache refresh for endpoint " + endpoint.Identifier + " found no origin response for request " + requestGuid.ToString());
                        return;
                    }

                    if (await TryServeStaleOnErrorAsync(ctx, facts, endpoint, captureContext, requestGuid, state, state.TimeoutPhase != null ? state.TimeoutPhase + " timeout" : (state.StaleOnErrorStatus > 0 ? "HTTP " + state.StaleOnErrorStatus : "no origin response")).ConfigureAwait(false))
                        return;

                    if (state.TimeoutPhase != null)
                    {
                        _Logging.Warn(_Header + "origin " + state.TimeoutPhase + " timeout for API endpoint " + endpoint.Identifier + " after " + triedOrigins.Count + " origin attempt(s)");
                        await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "Origin " + state.TimeoutPhase.Replace('_', ' ') + " timeout", captureContext, captureMessage: "Origin " + state.TimeoutPhase + " timeout", policy: TelemetryLabels.Policy.Timeout).ConfigureAwait(false);
                        return;
                    }

                    _Logging.Warn(_Header + "no successful response for API endpoint " + endpoint.Identifier + " after " + triedOrigins.Count + " origin attempt(s)");
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadGateway, "No origin servers are available to service your request", captureContext, captureMessage: "No response from origin", policy: TelemetryLabels.Policy.NoOrigin).ConfigureAwait(false);
                    return;
                }

                // 7.4.0: a response rule's Forward matched the final response; send the request once to its origin.
                if (state.PendingForward != null)
                {
                    await ForwardForResponseRuleAsync(requestGuid, ctx, match, authContext, facts, state, captureContext).ConfigureAwait(false);
                    if (captureContext != null && captureContext.StatusCode == 0) captureContext.StatusCode = ctx.Response.StatusCode;
                    return;
                }

                // A DELETE carrying a learned key ends the session it names (MCP DELETE): forget it once proxied.
                if (state.LearnedKey != null && LearnedAffinity != null && ctx.Request.Method == HttpMethod.DELETE)
                    await LearnedAffinity.ForgetAsync(endpoint.Identifier, state.LearnedKey).ConfigureAwait(false);

                if (captureContext != null)
                {
                    captureContext.StatusCode = ctx.Response.StatusCode;
                    captureContext.ResponseBodySize = ctx.Response.ContentLength;
                }
            }
            catch (Exception e)
            {
                _Logging.Warn(_Header + "exception:" + Environment.NewLine + e.ToString());
                RecordGatewayResponse(ctx, facts, endpoint, 500, TelemetryLabels.Policy.Exception);

                if (!ctx.Response.ResponseSent)
                {
                    try
                    {
                        ctx.Response.StatusCode = 500;
                        await ctx.Response.Send().ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // The connection may already be gone.
                    }
                }

                if (captureContext != null)
                {
                    captureContext.StatusCode = 500;
                    captureContext.ErrorMessage = e.Message;
                }
            }
            finally
            {
                // SB-5: the body read for the decision hook is no longer needed once the request is answered.
                attemptState?.DecisionBodyLease?.Dispose();
                // SB-12: whatever a request body filter still holds.
                facts.RequestBodyFilter?.Run?.ReleaseLeases();

                // Record the request-level metrics from the final response, regardless of outcome.
                SwitchboardTelemetry.RecordRequest(telemetryEndpoint, telemetryMethod, ctx.Response.StatusCode, telemetryListener);
                SwitchboardTelemetry.RecordBodySizes(telemetryEndpoint, ctx.Request.ContentLength, ctx.Response.ContentLength, telemetryListener);
                RecordAnalytics(ctx, facts, endpoint);

                // E6: one summary per request for the application's completion callback, queued off the request path.
                // Nothing is built or queued while no callback is assigned.
                Action<GatewayRequestSummary> completed = _Callbacks?.RequestCompleted;
                if (completed != null) ReportCompletion(completed, ctx, facts, endpoint, null);

                // End request capture
                if (captureContext != null && RequestHistoryService != null)
                {
                    // The endpoint's History policy decides whether the record is kept, else the History default of
                    // the listener the request arrived on; a kept record is queued for the background writer, so the
                    // database write never runs on the request path.
                    if (captureContext.StatusCode == 0) captureContext.StatusCode = ctx.Response.StatusCode;
                    RequestHistoryService.Submit(captureContext, listener?.History);
                }

                // 7.6.1: last, so nothing above waits for it.
                await FinishRequestBodyAsync(ctx, attemptState).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Clear cached credential lookups used by built-in API key authentication, so credential changes take effect
        /// immediately. Thread-safe.
        /// </summary>
        public void ClearCredentialCache()
        {
            _CachedCredentials?.Clear();
        }

        /// <summary>
        /// Build the request facts for a request: resolved client address (honoring trusted proxies),
        /// client-facing scheme, host, and port, headers, and query parameters.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <param name="requestGuid">Request identifier.</param>
        /// <returns>Request facts.</returns>
        /// <exception cref="ArgumentNullException">Thrown when ctx is null.</exception>
        public RequestFacts BuildFacts(HttpContextBase ctx, Guid requestGuid)
        {
            return BuildFacts(ctx, requestGuid, null);
        }

        /// <summary>
        /// Build the request facts for a request received on a listener, as <see cref="BuildFacts(HttpContextBase, Guid)"/>,
        /// with <see cref="RequestFacts.ListenerId"/> set to the listener's identifier.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <param name="requestGuid">Request identifier.</param>
        /// <param name="listener">The listener that received the request; may be null.</param>
        /// <returns>Request facts.</returns>
        /// <exception cref="ArgumentNullException">Thrown when ctx is null.</exception>
        public RequestFacts BuildFacts(HttpContextBase ctx, Guid requestGuid, HttpListenerSettings listener)
        {
            ArgumentNullException.ThrowIfNull(ctx);

            string localScheme = ctx.Request.Url?.Scheme;
            if (String.IsNullOrEmpty(localScheme)) localScheme = listener != null && listener.Ssl.Enable ? "https" : "http";

            ResolvedClient client = ClientAddressResolver.Resolve(
                ctx.Request.Source?.IpAddress,
                localScheme,
                ctx.Request.Headers,
                _Settings.Forwarding,
                GetIpMatcher(_Settings.Forwarding.TrustedProxies));

            RequestFacts facts = new RequestFacts
            {
                Method = ctx.Request.Method.ToString(),
                Path = ctx.Request.Url?.RawWithoutQuery,
                Headers = ctx.Request.Headers,
                Query = ctx.Request.Query?.Elements,
                PeerIp = String.IsNullOrEmpty(ctx.Request.Source?.IpAddress) ? null : IpAddressMatcher.StripZoneAndBrackets(ctx.Request.Source.IpAddress),
                ClientIp = client.ClientIp,
                PeerTrusted = client.PeerTrusted,
                Scheme = client.Scheme,
                TrustedForwardedFor = client.TrustedForwardedFor,
                RequestId = requestGuid.ToString(),
                ListenerId = listener?.Id,
                ListenerAlias = _ListenerAliases.AliasFor(listener?.Id),
                ListenerHistory = listener?.History
            };

            string host = client.Host;
            if (String.IsNullOrEmpty(host)) host = ctx.Request.Url?.Host;
            if (String.IsNullOrEmpty(host)) host = ctx.Request.Destination?.Hostname;
            facts.Host = host;

            facts.Port = client.Port ?? ParsePort(client.Host) ?? ctx.Request.Url?.Port ?? ctx.Request.Destination?.Port;
            return facts;
        }

        /// <summary>
        /// Resolve the effective CORS policy for an endpoint: its own policy, or the global default.
        /// </summary>
        /// <param name="endpoint">Endpoint; may be null (global default).</param>
        /// <returns>Policy; may be null when no global default is configured.</returns>
        public CorsPolicy EffectiveCors(ApiEndpoint endpoint)
        {
            return endpoint?.Cors ?? _Settings?.Cors;
        }

        #endregion

        #region Private-Methods

        private async Task SendErrorAsync(
            HttpContextBase ctx,
            RequestFacts facts,
            ApiEndpoint endpoint,
            ApiErrorEnum error,
            string description,
            RequestCaptureContext captureContext,
            NameValueCollection extraHeaders = null,
            string captureMessage = null,
            int statusOverride = 0,
            string policy = null)
        {
            // Nothing more can be sent once a response went out (a background cache refresh after a stale answer).
            if (ctx.Response.ResponseSent) return;

            SwitchboardApiErrorResponse err = new SwitchboardApiErrorResponse(error, null, description);
            RenderedResponse rendered = ErrorResponseRenderer.Render(err, statusOverride, _Settings.ErrorResponses, facts, e => _Serializer.SerializeJson(e, true));
            RecordGatewayResponse(ctx, facts, endpoint, rendered.StatusCode, policy ?? "unknown");

            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            headers.Add(Constants.RequestIdHeader, facts.RequestId);
            if (extraHeaders != null) headers.Add(extraHeaders);
            ApplyResponseDecorations(headers, facts, endpoint, null);

            if (IsGrpcRequest(ctx))
            {
                // gRPC clients ignore the HTTP status and read grpc-status, so the error is a Trailers-Only
                // response: 200, application/grpc, and grpc-status/grpc-message in the headers, no body.
                // A body over the size limit is what gRPC servers report as RESOURCE_EXHAUSTED; the specification's
                // HTTP mapping (UNKNOWN for 413) is for statuses from non-gRPC intermediaries that lack that context.
                int grpcStatus = error == ApiErrorEnum.TooLarge ? GrpcProtocol.StatusResourceExhausted : GrpcProtocol.FromHttpStatus(rendered.StatusCode);
                headers.Set("grpc-status", grpcStatus.ToString(CultureInfo.InvariantCulture));
                headers.Set("grpc-message", GrpcProtocol.EncodeMessage(description ?? err.Message));
                if (facts != null) facts.AnalyticsMarks.GrpcStatus = grpcStatus;
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = GrpcProtocol.ContentType;
                ctx.Response.Headers = headers;
                await ctx.Response.Send().ConfigureAwait(false);
            }
            else
            {
                ctx.Response.StatusCode = rendered.StatusCode;
                ctx.Response.ContentType = rendered.ContentType;
                ctx.Response.Headers = headers;
                await ctx.Response.Send(rendered.Body).ConfigureAwait(false);
            }

            if (captureContext != null)
            {
                captureContext.StatusCode = rendered.StatusCode;
                captureContext.ErrorMessage = captureMessage ?? description ?? err.Message;
            }
        }

        private async Task SendMaintenanceAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, RequestCaptureContext captureContext)
        {
            MaintenancePolicy m = endpoint.Maintenance;
            NameValueCollection extra = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            if (m.RetryAfterSeconds > 0) extra.Add("Retry-After", m.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture));

            _Logging.Info(_Header + "endpoint " + endpoint.Identifier + " in maintenance, answering " + ctx.Request.Method.ToString() + " " + RedactorFor(facts, endpoint).RedactPath(ctx.Request.Url.RawWithoutQuery) + " from " + LogClientIp(facts, endpoint) + " with " + m.StatusCode + " for request " + facts.RequestId);
            SwitchboardTelemetry.RecordMaintenanceResponse(endpoint.Identifier, m.StatusCode);

            if (m.Body == null)
            {
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "Endpoint '" + endpoint.Identifier + "' is under maintenance", captureContext, extra, "Endpoint in maintenance", m.StatusCode, TelemetryLabels.Policy.Maintenance).ConfigureAwait(false);
                return;
            }

            RecordGatewayResponse(ctx, facts, endpoint, m.StatusCode, TelemetryLabels.Policy.Maintenance);
            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            headers.Add(Constants.RequestIdHeader, facts.RequestId);
            headers.Add(extra);
            ApplyResponseDecorations(headers, facts, endpoint, null);

            ctx.Response.StatusCode = m.StatusCode;
            ctx.Response.ContentType = m.ContentType;
            ctx.Response.Headers = headers;
            await ctx.Response.Send(HeaderTemplate.Expand(m.Body, facts, null, false)).ConfigureAwait(false);

            if (captureContext != null)
            {
                captureContext.StatusCode = m.StatusCode;
                captureContext.ErrorMessage = "Endpoint in maintenance";
            }
        }

        private async Task<AuthContext> AuthenticateAsync(HttpContextBase ctx, RequestFacts facts, MatchingApiEndpoint match, RequestCaptureContext captureContext, SwitchboardCallbacks callbacks)
        {
            ApiEndpoint endpoint = match.Endpoint;
            EndpointAuthenticationPolicy policy = endpoint.Authentication;

            if (policy.AnyBuiltInEnabled)
            {
                // Built-in methods in order: API key, JWT, Basic (7.4.0), forward authentication (7.4.0). The first success
                // authenticates; forward authentication is a network call, so it comes last and runs only when the others
                // did not succeed. Endpoints without the 7.4.0 methods behave exactly as before.
                AuthenticationOutcome success = null;
                List<string> reasons = new List<string>();
                string challenge = null;
                string basicChallenge = null;
                bool expired = false;
                string apiKeyCode = null;
                string jwtCode = null;
                string basicCode = null;
                ForwardAuthResult forward = null;

                if (policy.ApiKey.Enabled)
                {
                    Func<string, CancellationToken, Task<Credential>> lookup = null;
                    if (_CachedCredentials != null) lookup = _CachedCredentials.LookupAsync;
                    AuthenticationOutcome apiKey = await ApiKeyAuthenticator.AuthenticateAsync(facts, policy.ApiKey, endpoint.Identifier, lookup, ctx.Token).ConfigureAwait(false);
                    if (apiKey.Success) success = apiKey;
                    else
                    {
                        reasons.Add(apiKey.FailureReason);
                        apiKeyCode = apiKey.FailureCode;
                    }
                }

                if (success == null && policy.Jwt.Enabled)
                {
                    AuthenticationOutcome jwt = await _Jwt.AuthenticateAsync(facts, policy.Jwt, ctx.Token).ConfigureAwait(false);
                    if (jwt.Success)
                    {
                        success = jwt;
                    }
                    else
                    {
                        reasons.Add(jwt.FailureReason);
                        challenge = jwt.Challenge;
                        expired = jwt.Expired;
                        jwtCode = jwt.FailureCode;
                    }
                }

                if (success == null && policy.Basic.Enabled)
                {
                    AuthenticationOutcome basic = _Basic.Authenticate(facts, policy.Basic);
                    if (basic.Success)
                    {
                        success = basic;
                        facts.StripAuthorization = policy.Basic.StripFromRequest;
                    }
                    else
                    {
                        reasons.Add(basic.FailureReason);
                        basicChallenge = basic.Challenge;
                        basicCode = basic.FailureCode;
                    }
                }

                if (success == null && policy.ForwardAuth.Enabled)
                {
                    forward = await RunForwardAuthAsync(ctx, facts, endpoint, policy.ForwardAuth).ConfigureAwait(false);
                    if (forward.Outcome == ForwardAuthOutcomeEnum.Allowed)
                    {
                        success = AuthenticationOutcome.Succeed(forward.Identity, "ForwardAuth");
                        facts.ForwardAuthHeaders = forward.CopyHeaders;
                    }
                    else
                    {
                        reasons.Add(ForwardAuthFailureReason(forward));
                    }
                }

                if (success == null)
                {
                    string methods = AuthSchemeLabel(policy);
                    string reason = String.Join(" ", reasons.Where(r => !String.IsNullOrEmpty(r)));
                    _Logging.Warn(_Header + "built-in authentication failed for " + ctx.Request.Method.ToString() + " " + ctx.Request.Url.RawWithoutQuery + " on endpoint " + endpoint.Identifier + ": " + reason);
                    if (policy.ApiKey.Enabled) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.AuthFailuresApiKey, facts, endpoint.Identifier);
                    if (policy.Jwt.Enabled) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.AuthFailuresJwt, facts, endpoint.Identifier);
                    if (policy.Basic.Enabled) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.AuthFailuresBasic, facts, endpoint.Identifier);
                    if (policy.ForwardAuth.Enabled) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.AuthFailuresForwardAuth, facts, endpoint.Identifier);

                    if (forward != null)
                    {
                        // The forward authentication service was asked last, so its answer is the response: a denial is
                        // relayed as the service sent it (a login redirect, a 401 with its challenge), and a service that
                        // cannot be reached fails closed.
                        SwitchboardTelemetry.RecordAuthFailure(endpoint.Identifier, methods, ForwardAuthFailureCode(forward));
                        if (forward.Outcome == ForwardAuthOutcomeEnum.Denied)
                            await SendForwardAuthDenialAsync(ctx, facts, endpoint, forward, captureContext).ConfigureAwait(false);
                        else if (forward.Outcome == ForwardAuthOutcomeEnum.TimedOut)
                            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "The authentication service did not answer in time", captureContext, captureMessage: "Forward authentication timed out", policy: TelemetryLabels.Policy.Auth).ConfigureAwait(false);
                        else
                            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "The authentication service is unavailable", captureContext, captureMessage: "Forward authentication service unavailable", policy: TelemetryLabels.Policy.Auth).ConfigureAwait(false);
                        return null;
                    }

                    SwitchboardTelemetry.RecordAuthFailure(endpoint.Identifier, methods, CombineAuthFailureCodes(apiKeyCode, jwtCode, basicCode));
                    NameValueCollection extra = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                    if (!String.IsNullOrEmpty(challenge)) extra.Add("WWW-Authenticate", challenge);
                    if (!String.IsNullOrEmpty(basicChallenge)) extra.Add("WWW-Authenticate", basicChallenge);
                    await SendErrorAsync(ctx, facts, endpoint, expired ? ApiErrorEnum.TokenExpired : ApiErrorEnum.AuthenticationFailed, reason, captureContext, extra, policy: TelemetryLabels.Policy.Auth).ConfigureAwait(false);
                    return null;
                }

                AuthContext builtIn = new AuthContext
                {
                    Identity = success.Identity,
                    Method = success.Method,
                    Claims = success.Claims
                };

                // The request's snapshot of the callbacks (read once in the request handler), not the field again.
                SwitchboardCallbacks builtInCallbacks = callbacks;
                Func<HttpContextBase, Task<AuthContext>> afterBuiltIn = builtInCallbacks?.AuthenticateAndAuthorize;
                if (!policy.InvokeCallback || afterBuiltIn == null) return builtIn;

                AuthContext fromCallback = await afterBuiltIn(ctx).ConfigureAwait(false);
                if (!CallbackSucceeded(fromCallback) || IsLegacyForbidden(builtInCallbacks, fromCallback))
                {
                    await SendCallbackFailureAsync(ctx, facts, endpoint, fromCallback, captureContext, IsLegacyForbidden(builtInCallbacks, fromCallback)).ConfigureAwait(false);
                    return null;
                }

                fromCallback.Identity ??= builtIn.Identity;
                fromCallback.Method ??= builtIn.Method;
                fromCallback.Claims ??= builtIn.Claims;
                return fromCallback;
            }

            Func<HttpContextBase, Task<AuthContext>> authenticate = callbacks?.AuthenticateAndAuthorize;
            if (authenticate == null)
            {
                _Logging.Warn(_Header + "API endpoint " + ctx.Request.Method.ToString() + " " + ctx.Request.Url.RawWithoutQuery + " requires auth but no auth callback set");
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.AuthenticationFailed, null, captureContext, captureMessage: "Authentication required but no callback set", policy: TelemetryLabels.Policy.Auth).ConfigureAwait(false);
                return null;
            }

            AuthContext authContext = await authenticate(ctx).ConfigureAwait(false);
            bool forbidden = IsLegacyForbidden(callbacks, authContext);
            if (!CallbackSucceeded(authContext) || forbidden)
            {
                await SendCallbackFailureAsync(ctx, facts, endpoint, authContext, captureContext, forbidden).ConfigureAwait(false);
                return null;
            }

            return authContext;
        }

        // Both results must be Success: a caller who is not authenticated, or not authorized, never reaches the origin.
        private static bool CallbackSucceeded(AuthContext authContext)
        {
            if (authContext == null) return false;
            return authContext.Authentication.Result == SwitchboardAuthenticationResultEnum.Success
                && authContext.Authorization.Result == SwitchboardAuthorizationResultEnum.Success;
        }

        private async Task SendCallbackFailureAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, AuthContext authContext, RequestCaptureContext captureContext, bool forbidden = false)
        {
            CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.AuthFailuresCallback, facts, endpoint?.Identifier);
            _Logging.Warn(
                _Header +
                "auth failure reported for " + ctx.Request.Method.ToString() + " " + ctx.Request.Url.RawWithoutQuery + " " +
                (authContext == null
                    ? "(callback returned no context)"
                    : "(" + authContext.Authentication.Result + "/" + authContext.Authorization.Result + ")" + ": " + authContext.FailureMessage));

            // LegacyDenialStatus DistinguishForbidden: an authenticated caller who is not authorized gets 403.
            await SendErrorAsync(ctx, facts, endpoint, forbidden ? ApiErrorEnum.Forbidden : ApiErrorEnum.AuthenticationFailed, authContext?.FailureMessage, captureContext, policy: TelemetryLabels.Policy.Auth).ConfigureAwait(false);
        }

        // Combine the per-scheme failure codes into one bounded reason. "missing" from one scheme says little
        // when the other scheme saw a credential, so the more specific code wins; JWT is preferred because it
        // determines the response (challenge, TokenExpired).
        private static string CombineAuthFailureCodes(string apiKeyCode, string jwtCode, string basicCode = null)
        {
            if (jwtCode != null && jwtCode != TelemetryLabels.AuthReason.Missing) return jwtCode;
            if (basicCode != null && basicCode != TelemetryLabels.AuthReason.Missing) return basicCode;
            if (apiKeyCode != null && apiKeyCode != TelemetryLabels.AuthReason.Missing) return apiKeyCode;
            return jwtCode ?? basicCode ?? apiKeyCode ?? TelemetryLabels.AuthReason.Invalid;
        }

        // The scheme label of switchboard_auth_failures_total: the enabled built-in methods in evaluation order, joined
        // with '+' (ApiKey, Jwt, and ApiKey+Jwt as before 7.4.0).
        private static string AuthSchemeLabel(EndpointAuthenticationPolicy policy)
        {
            List<string> parts = new List<string>(4);
            if (policy.ApiKey.Enabled) parts.Add("ApiKey");
            if (policy.Jwt.Enabled) parts.Add("Jwt");
            if (policy.Basic.Enabled) parts.Add("Basic");
            if (policy.ForwardAuth.Enabled) parts.Add("ForwardAuth");
            return String.Join("+", parts);
        }

        // 7.4.0: one forward authentication check, with its telemetry and analytics. The subrequest runs under the
        // client's token, so a client that goes away cancels it.
        private async Task<ForwardAuthResult> RunForwardAuthAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ForwardAuthSettings settings)
        {
            ForwardAuthResult result = await _ForwardAuth.AuthenticateAsync(facts, ctx.Request.Url?.RawWithQuery, settings, endpoint.Identifier, ctx.Token).ConfigureAwait(false);
            if (result.FromCache)
            {
                SwitchboardTelemetry.RecordForwardAuth(endpoint.Identifier, TelemetryLabels.ForwardAuthOutcome.Cached, null);
                return result;
            }

            CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.ForwardAuthSubrequests, facts, endpoint.Identifier);
            string outcome = result.Outcome switch
            {
                ForwardAuthOutcomeEnum.Allowed => TelemetryLabels.ForwardAuthOutcome.Allowed,
                ForwardAuthOutcomeEnum.Denied => TelemetryLabels.ForwardAuthOutcome.Denied,
                ForwardAuthOutcomeEnum.TimedOut => TelemetryLabels.ForwardAuthOutcome.Timeout,
                _ => TelemetryLabels.ForwardAuthOutcome.Unavailable
            };
            SwitchboardTelemetry.RecordForwardAuth(endpoint.Identifier, outcome, result.Duration.TotalSeconds);
            if (result.Outcome == ForwardAuthOutcomeEnum.Unavailable || result.Outcome == ForwardAuthOutcomeEnum.TimedOut)
                _Logging.Warn(_Header + "forward authentication for endpoint " + endpoint.Identifier + " request " + facts.RequestId + " failed: " + outcome + (result.Error != null ? " (" + result.Error + ")" : ""));
            return result;
        }

        private static string ForwardAuthFailureReason(ForwardAuthResult result)
        {
            switch (result.Outcome)
            {
                case ForwardAuthOutcomeEnum.Denied:
                    return "Forward authentication denied the request (" + result.StatusCode.ToString(CultureInfo.InvariantCulture) + ").";
                case ForwardAuthOutcomeEnum.TimedOut:
                    return "Forward authentication timed out.";
                default:
                    return "Forward authentication service unavailable.";
            }
        }

        private static string ForwardAuthFailureCode(ForwardAuthResult result)
        {
            switch (result.Outcome)
            {
                case ForwardAuthOutcomeEnum.Denied:
                    return TelemetryLabels.AuthReason.Denied;
                case ForwardAuthOutcomeEnum.TimedOut:
                    return TelemetryLabels.AuthReason.Timeout;
                default:
                    return TelemetryLabels.AuthReason.Unavailable;
            }
        }

        // 7.4.0: relay a forward authentication denial: the service's status, body (bounded), and its Content-Type,
        // Location, WWW-Authenticate, Set-Cookie, and Retry-After headers, with the request ID, CORS, and response
        // header rules like any response Switchboard produces. gRPC clients get a Trailers-Only error instead.
        private async Task SendForwardAuthDenialAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ForwardAuthResult result, RequestCaptureContext captureContext)
        {
            if (ctx.Response.ResponseSent) return;

            string message = "Forward authentication denied (" + result.StatusCode.ToString(CultureInfo.InvariantCulture) + ")";
            if (IsGrpcRequest(ctx) || result.StatusCode < 300 || result.StatusCode > 599)
            {
                await SendErrorAsync(ctx, facts, endpoint, result.StatusCode == 403 ? ApiErrorEnum.Forbidden : ApiErrorEnum.AuthenticationFailed, "The authentication service denied the request", captureContext, captureMessage: message, statusOverride: result.StatusCode >= 400 && result.StatusCode <= 599 ? result.StatusCode : 0, policy: TelemetryLabels.Policy.Auth).ConfigureAwait(false);
                return;
            }

            RecordGatewayResponse(ctx, facts, endpoint, result.StatusCode, TelemetryLabels.Policy.Auth);

            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            headers.Add(Constants.RequestIdHeader, facts.RequestId);
            foreach (string name in result.RelayHeaders.AllKeys)
            {
                if (name == null || name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                string[] values = result.RelayHeaders.GetValues(name);
                if (values == null) continue;
                foreach (string value in values) headers.Add(name, value);
            }
            ApplyResponseDecorations(headers, facts, endpoint, null);

            ctx.Response.StatusCode = result.StatusCode;
            string contentType = result.RelayHeaders.GetValues("Content-Type")?.FirstOrDefault();
            if (!String.IsNullOrEmpty(contentType)) ctx.Response.ContentType = contentType;
            ctx.Response.Headers = headers;
            await ctx.Response.Send(result.Body).ConfigureAwait(false);

            if (captureContext != null)
            {
                captureContext.StatusCode = result.StatusCode;
                captureContext.ErrorMessage = message;
            }
        }

        // Record a response the gateway produced itself: the rejection counter (status, endpoint, policy), a
        // short span so the rejection is visible in tracing, and, for a WebSocket upgrade denied by policy, the
        // WebSocket connection outcome. Tunnel failures (timeout, no origin) are recorded by the tunnel path.
        private void RecordGatewayResponse(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, int statusCode, string policy)
        {
            string endpointId = endpoint?.Identifier ?? "none";
            SwitchboardTelemetry.RecordRejection(statusCode, endpointId, policy);
            if (facts != null)
            {
                facts.AnalyticsMarks.Source = Switchboard.Core.Analytics.AnalyticsClassifier.SourceFromPolicy(policy);
                facts.AnalyticsMarks.Policy = policy;
            }

            if (policy != TelemetryLabels.Policy.Timeout
                && policy != TelemetryLabels.Policy.NoOrigin
                && policy != TelemetryLabels.Policy.UpgradeUnsupported
                && policy != TelemetryLabels.Policy.Exception
                && policy != TelemetryLabels.Policy.CorsPreflightRejected
                && UpgradeTunnel.IsWebSocketUpgrade(ctx.Request.Method.ToString(), ctx.Request.Headers))
            {
                SwitchboardTelemetry.RecordWebSocketConnection(endpointId, "none", TelemetryLabels.WebSocketResult.PolicyDenied);
            }

            using (Activity activity = StartGatewayActivity(ctx, "reject " + endpointId, facts?.ListenerId))
            {
                if (activity != null)
                {
                    activity.SetTag("switchboard.endpoint", endpointId);
                    activity.SetTag("switchboard.rejection.policy", policy);
                    activity.SetTag("switchboard.rejected", true);
                    activity.SetTag("http.request.method", ctx.Request.Method.ToString());
                    activity.SetTag("http.response.status_code", statusCode);
                    activity.SetTag("url.path", RedactorFor(facts, endpoint).RedactPath(ctx.Request.Url?.RawWithoutQuery));
                    if (!String.IsNullOrEmpty(facts?.RequestId)) activity.SetTag("switchboard.request_id", facts.RequestId);
                    if (statusCode >= 500) activity.SetStatus(ActivityStatusCode.Error, policy);
                }
            }
        }

        private void ApplyResponseDecorations(NameValueCollection headers, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state)
        {
            CorsPolicy cors = EffectiveCors(endpoint);
            string requestOrigin = facts?.Headers?.Get("origin");
            if (!CorsEvaluator.ApplyToResponse(cors, requestOrigin, headers)
                && cors != null
                && cors.Enabled
                && !String.IsNullOrEmpty(requestOrigin))
            {
                SwitchboardTelemetry.RecordCorsRejection(endpoint?.Identifier ?? "none");
                if (facts != null) facts.AnalyticsMarks.CorsRejected = true;
            }

            if (state?.RateLimit != null) AddRateLimitHeaders(headers, state.RateLimit);
            if (!String.IsNullOrEmpty(state?.AffinityCookie))
            {
                headers.Add("Set-Cookie", state.AffinityCookie);
                if (endpoint != null)
                {
                    SwitchboardTelemetry.RecordAffinityCookie(endpoint.Identifier, TelemetryLabels.AffinityResult.Issued);
                    CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.AffinityCookiePins, facts, endpoint.Identifier, facts?.AnalyticsMarks.Origin ?? facts?.OriginId);
                }
            }

            if (endpoint != null)
                HeaderRuleApplier.Apply(endpoint.HeaderRules, HeaderRulePhaseEnum.Response, headers, facts);
        }

        private static void AddRateLimitHeaders(NameValueCollection headers, RateLimitDecision decision)
        {
            headers.Set("RateLimit-Limit", decision.Limit.ToString(CultureInfo.InvariantCulture));
            headers.Set("RateLimit-Remaining", decision.Remaining.ToString(CultureInfo.InvariantCulture));
            headers.Set("RateLimit-Reset", decision.ResetSeconds.ToString(CultureInfo.InvariantCulture));
        }

        private bool IsIpPermitted(IpFilterPolicy filter, string clientIp)
        {
            IpAddressMatcher matcher = GetIpMatcher(filter.Cidrs);
            bool listed = matcher.Contains(clientIp);
            return filter.Mode == IpFilterModeEnum.Allow ? listed : !listed;
        }

        private IpAddressMatcher GetIpMatcher(List<string> entries)
        {
            string key = entries == null ? "" : String.Join("\n", entries);
            if (_IpMatchers.TryGetValue(key, out IpAddressMatcher existing)) return existing;
            if (_IpMatchers.Count > 1000) _IpMatchers.Clear();
            IpAddressMatcher created = new IpAddressMatcher(entries);
            _IpMatchers[key] = created;
            return created;
        }

        private AffinityCookieCodec CookieCodec()
        {
            string secret = _Settings.AffinityCookieSecret;
            lock (_CookieLock)
            {
                if (_CookieCodec == null || !String.Equals(_CookieSecret, secret, StringComparison.Ordinal))
                {
                    _CookieCodec = new AffinityCookieCodec(secret);
                    _CookieSecret = secret;
                }
                return _CookieCodec;
            }
        }

        private Random SharedRandom()
        {
            lock (_RandomLock)
            {
                return new Random(_Random.Next());
            }
        }

        private static int? ParsePort(string host)
        {
            if (String.IsNullOrEmpty(host)) return null;
            int close = host.LastIndexOf(']');
            int colon = host.LastIndexOf(':');
            if (colon <= close || colon == host.Length - 1) return null;
            if (close < 0 && host.IndexOf(':') != colon) return null;
            return Int32.TryParse(host.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port > 0 && port <= 65535 ? port : null;
        }

        private List<string> AllowedMethods(string path, RequestFacts facts)
        {
            string[] candidates = new[] { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE" };
            List<string> allowed = candidates.Where(m => RouteMatcher.FindEndpoint(_Settings.Endpoints, m, path, facts) != null).ToList();
            allowed.Add("OPTIONS");
            return allowed;
        }

        private static int? ParseRetryAfterMs(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            string v = value.Trim();
            if (Int32.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds))
                return (int)Math.Min((long)seconds * 1000, Int32.MaxValue);
            if (DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset when))
                return (int)Math.Max(0, Math.Min((when - DateTimeOffset.UtcNow).TotalMilliseconds, Int32.MaxValue));
            return null;
        }

        private static bool HasTimeoutCause(Exception e)
        {
            for (Exception current = e; current != null; current = current.InnerException)
            {
                if (current is TimeoutException) return true;
            }
            return false;
        }

        private NameValueCollection BuildOutgoingHeaders(
            HttpContextBase ctx,
            ApiEndpoint endpoint,
            RequestFacts facts,
            AuthContext authResult,
            Guid requestGuid)
        {
            NameValueCollection outgoing = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            ForwardingSettings fwd = _Settings.Forwarding;

            if (fwd.SendXForwardedFor && !String.IsNullOrEmpty(facts.PeerIp))
                outgoing.Set(Constants.ForwardedForHeader, String.IsNullOrEmpty(facts.TrustedForwardedFor) ? facts.PeerIp : facts.TrustedForwardedFor + ", " + facts.PeerIp);
            if (fwd.SendXForwardedProto)
                outgoing.Set("x-forwarded-proto", facts.Scheme);
            if (fwd.SendXForwardedHost && !String.IsNullOrEmpty(facts.Host))
                outgoing.Set("x-forwarded-host", ForwardedHostValue(facts));
            if (fwd.SendXForwardedPort && facts.Port.HasValue)
                outgoing.Set("x-forwarded-port", facts.Port.Value.ToString(CultureInfo.InvariantCulture));

            outgoing.Set(Constants.RequestIdHeader, requestGuid.ToString());

            // Propagate the active trace context downstream so the origin can continue the trace.
            if (_Settings.Telemetry.Traces.PropagateToOrigin)
            {
                Activity current = Activity.Current;
                if (current != null && current.Id != null)
                {
                    outgoing.Set("traceparent", current.Id);
                    if (!String.IsNullOrEmpty(current.TraceStateString))
                        outgoing.Set("tracestate", current.TraceStateString);
                }
            }

            if (endpoint.IncludeAuthContextHeader)
            {
                // The origin trusts this header, so a client-supplied copy is never forwarded (the copy loop below
                // skips it); it is only set from the gateway's own authentication result.
                if (authResult != null)
                    outgoing.Set(AuthContextHeaderName(endpoint), authResult.ToBase64String());
            }

            ApiKeyAuthSettings apiKey = endpoint.Authentication.ApiKey;
            bool stripApiKey = apiKey.Enabled && apiKey.StripFromRequest;

            // 7.4.0: headers the forward authentication service vouches for are never taken from the client, on every
            // request to the endpoint (whichever method authenticated it); the service's values are set below.
            ForwardAuthSettings forwardAuth = endpoint.Authentication.ForwardAuth;
            HashSet<string> forwardAuthOwned = forwardAuth.Enabled ? ForwardAuthenticator.ProtectedRequestHeaders(forwardAuth) : null;
            bool stripAuthorization = facts != null && facts.StripAuthorization;

            if (ctx.Request.Headers != null)
            {
                foreach (string key in ctx.Request.Headers.AllKeys)
                {
                    if (!ShouldForwardRequestHeader(key, endpoint)) continue;
                    if (outgoing.GetValues(key) != null) continue;
                    if (IsManagedForwardingHeader(key, fwd, facts)) continue;
                    if (stripApiKey && key.Equals(apiKey.HeaderName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (endpoint.IncludeAuthContextHeader && key.Equals(AuthContextHeaderName(endpoint), StringComparison.OrdinalIgnoreCase)) continue;
                    if (forwardAuthOwned != null && forwardAuthOwned.Contains(key.Trim())) continue;
                    if (stripAuthorization && key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) continue;
                    outgoing.Add(key, ctx.Request.Headers.Get(key));
                }
            }

            // Forward validated JWT claims, replacing any client-supplied header of the same name.
            JwtAuthSettings jwt = endpoint.Authentication.Jwt;
            if (jwt.Enabled && jwt.ForwardClaims.Count > 0)
            {
                foreach (KeyValuePair<string, string> mapping in jwt.ForwardClaims)
                {
                    if (String.IsNullOrWhiteSpace(mapping.Value) || HeaderRuleApplier.IsProtected(mapping.Value)) continue;
                    outgoing.Remove(mapping.Value);
                    if (authResult?.Claims != null && authResult.Claims.TryGetValue(mapping.Key, out string claimValue))
                        outgoing.Set(mapping.Value, claimValue.Replace("\r", "").Replace("\n", ""));
                }
            }

            // 7.4.0: headers copied from the forward authentication service's 2xx answer (ResponseHeaders).
            NameValueCollection forwardAuthHeaders = facts?.ForwardAuthHeaders;
            if (forwardAuthHeaders != null)
            {
                foreach (string name in forwardAuthHeaders.AllKeys)
                {
                    if (name == null || !ShouldForwardRequestHeader(name, endpoint)) continue;
                    outgoing.Remove(name);
                    string[] values = forwardAuthHeaders.GetValues(name);
                    if (values == null) continue;
                    foreach (string value in values) outgoing.Add(name, value);
                }
            }

            // The client's Host is never copied above, so a Host in the result comes from a request rule that sets
            // it; OriginHostOverride takes it out and sends it as the Host header (it wins over PreserveHost).
            HeaderRuleApplier.Apply(endpoint.HeaderRules, HeaderRulePhaseEnum.Request, outgoing, facts, name => !IsHostHeader(name) && !ShouldForwardRequestHeader(name, endpoint));

            // A decision hook's header changes come after the rules; blocked headers still win.
            GatewayDecision decision = facts?.Decision;
            if (decision != null) ApplyDecisionHeaders(decision, outgoing, endpoint);
            return outgoing;
        }

        private static bool IsHostHeader(string name)
        {
            return name != null && name.Trim().Equals("host", StringComparison.OrdinalIgnoreCase);
        }

        // The Host header to send to the origin instead of the origin's own name, or null for the default. In order:
        // a request header rule that sets Host (taken out of the outgoing headers), then the client's Host when the
        // endpoint has PreserveHost.
        private static string OriginHostOverride(HttpContextBase ctx, ApiEndpoint endpoint, NameValueCollection outgoing)
        {
            string[] ruleValues = outgoing.GetValues("Host");
            outgoing.Remove("Host");
            if (ruleValues != null)
            {
                for (int i = ruleValues.Length - 1; i >= 0; i--)
                {
                    string value = CleanHostValue(ruleValues[i]);
                    if (value != null) return value;
                }
            }

            return endpoint.PreserveHost ? ClientHostHeader(ctx) : null;
        }

        // The client's Host header as received (HTTP/2 and HTTP/3 carry it as :authority), or null when the request
        // has none.
        private static string ClientHostHeader(HttpContextBase ctx)
        {
            string host = CleanHostValue(ctx.Request.Headers?.Get("Host"));
            if (host == null) host = CleanHostValue(ctx.Request.Headers?.Get(":authority"));

            // Watson carries an HTTP/2 or HTTP/3 :authority in the request URL rather than as a header. The URL as
            // built keeps the authority as sent (with or without a port); Url.Port alone would add a default port.
            string full = ctx.Request.Url?.Full;
            if (host == null && !String.IsNullOrEmpty(full))
            {
                int start = full.IndexOf("://", StringComparison.Ordinal);
                if (start >= 0)
                {
                    start += 3;
                    int end = full.IndexOfAny(new char[] { '/', '?', '#' }, start);
                    host = CleanHostValue(end < 0 ? full.Substring(start) : full.Substring(start, end - start));
                }
            }

            if (host == null && !String.IsNullOrEmpty(ctx.Request.Url?.Host))
            {
                string name = ctx.Request.Url.Host.Contains(':') && !ctx.Request.Url.Host.StartsWith("[", StringComparison.Ordinal)
                    ? "[" + ctx.Request.Url.Host + "]"
                    : ctx.Request.Url.Host;
                host = ctx.Request.Url.Port is int urlPort && urlPort > 0 ? name + ":" + urlPort.ToString(CultureInfo.InvariantCulture) : name;
            }

            return host;
        }

        private static string CleanHostValue(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            value = value.Replace("\r", "").Replace("\n", "").Trim();
            return value.Length > 0 ? value : null;
        }

        private static string ForwardedHostValue(RequestFacts facts)
        {
            string host = facts.Host.Contains(':') && !facts.Host.StartsWith("[", StringComparison.Ordinal) ? "[" + facts.Host + "]" : facts.Host;
            if (!facts.Port.HasValue) return host;
            bool defaultPort = (facts.Scheme == "https" && facts.Port.Value == 443) || (facts.Scheme == "http" && facts.Port.Value == 80);
            return defaultPort ? host : host + ":" + facts.Port.Value.ToString(CultureInfo.InvariantCulture);
        }

        private static string AuthContextHeaderName(ApiEndpoint endpoint)
        {
            return String.IsNullOrWhiteSpace(endpoint.AuthContextHeader)
                ? Constants.AuthContextHeader
                : endpoint.AuthContextHeader.Trim();
        }

        private static bool IsManagedForwardingHeader(string key, ForwardingSettings fwd, RequestFacts facts)
        {
            // A header Switchboard sets itself replaces the client's. When Switchboard does not set it, the client's
            // value passes through only from a trusted proxy; an untrusted client could otherwise spoof it.
            switch (key.ToLowerInvariant())
            {
                case "x-forwarded-for":
                    return fwd.SendXForwardedFor || !facts.PeerTrusted;
                case "x-forwarded-proto":
                    return fwd.SendXForwardedProto || !facts.PeerTrusted;
                case "x-forwarded-host":
                    return fwd.SendXForwardedHost || !facts.PeerTrusted;
                case "x-forwarded-port":
                    return fwd.SendXForwardedPort || !facts.PeerTrusted;
                case "forwarded":
                    // An RFC 7239 header from an untrusted client could spoof the origin's view of the client.
                    return !facts.PeerTrusted;
                default:
                    return false;
            }
        }

        private static Dictionary<string, object> DescribeRequestForLog(HttpContextBase ctx, ApiEndpoint endpoint, HistoryRedactor redactor)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (ctx.Request.Headers != null)
            {
                foreach (string key in ctx.Request.Headers.AllKeys)
                {
                    if (!String.IsNullOrEmpty(key)) headers[key] = ctx.Request.Headers.Get(key) ?? "";
                }
            }

            return new Dictionary<string, object>
            {
                { "Method", ctx.Request.Method.ToString() },
                { "Url", redactor.RedactUrl(ctx.Request.Url?.RawWithQuery, endpoint) },
                { "Source", (redactor.HasRules ? redactor.RedactClientIp(ctx.Request.Source?.IpAddress) ?? SecretRedactor.Redacted : ctx.Request.Source?.IpAddress) + ":" + ctx.Request.Source?.Port },
                { "ProtocolVersion", ctx.Request.ProtocolVersion },
                { "ContentLength", ctx.Request.ContentLength },
                { "ChunkedTransfer", ctx.Request.ChunkedTransfer },
                { "Headers", redactor.RedactHeaders(headers, RedactionTargetEnum.RequestHeader, endpoint) }
            };
        }

        // Redaction (v7.4.0): the rules request history applies (global, then the request's effective History policy),
        // used for the values the gateway writes to log lines, spans, and analytics, so they match the stored record.
        // Cached on the facts per endpoint; HistoryRedactor.None (built-in credential redaction only) without rules.
        private HistoryRedactor RedactorFor(RequestFacts facts, ApiEndpoint endpoint)
        {
            RequestHistoryRedactionSettings settings = _Settings.RequestHistory.Redaction;
            if (facts != null && facts.Redactor != null && ReferenceEquals(facts.RedactorEndpoint, endpoint)) return facts.Redactor;
            HistoryPolicy policy = HistoryPolicyResolver.Resolve(endpoint?.History, facts?.ListenerHistory);
            HistoryRedactor redactor = HistoryRedactor.AnyRules(settings, policy)
                ? HistoryRedactor.Create(settings, policy, _Settings.Management?.SecretEncryptionKey)
                : HistoryRedactor.None;
            if (facts != null)
            {
                facts.Redactor = redactor;
                facts.RedactorEndpoint = endpoint;
            }
            return redactor;
        }

        // The client address as log lines show it: after the ClientIp redaction rules ([redacted] when a rule deletes it).
        private string LogClientIp(RequestFacts facts, ApiEndpoint endpoint)
        {
            HistoryRedactor redactor = RedactorFor(facts, endpoint);
            if (!redactor.HasRules) return facts.ClientIp;
            return redactor.RedactClientIp(facts.ClientIp) ?? SecretRedactor.Redacted;
        }

        // The client address for analytics (client breakdown, slow requests): after the ClientIp redaction rules; null
        // when a rule deletes it.
        private string AnalyticsClientIp(RequestFacts facts, ApiEndpoint endpoint)
        {
            HistoryRedactor redactor = RedactorFor(facts, endpoint);
            return redactor.HasRules ? redactor.RedactClientIp(facts.ClientIp) : facts.ClientIp;
        }

        private static string RateLimitKeyForLog(RequestKeySourceEnum source, string key)
        {
            // Client addresses and the global key are not secrets; any other source can carry an API key, a
            // session cookie, or a user identity, so only a fingerprint is logged.
            if (source == RequestKeySourceEnum.ClientIp || source == RequestKeySourceEnum.Global) return key;
            return SecretRedactor.Fingerprint(key);
        }

        // The outbound URI. .NET canonicalizes a URI as it parses it: '.' and '..' segments (percent-encoded ones too) are
        // resolved. An endpoint with PreservePathDotSegments (SB-6, 7.2.0) skips that, so the path and query go out exactly
        // as built; every other endpoint keeps the 7.1.0 behavior.
        private static Uri OriginUri(string url, ApiEndpoint endpoint)
        {
            if (endpoint != null && endpoint.PreservePathDotSegments)
                return new Uri(url, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
            return new Uri(url);
        }

        private string BuildOriginPathAndQuery(HttpContextBase ctx, ApiEndpoint endpoint, RequestFacts facts)
        {
            string url = UrlTools.RewriteUrl(
                ctx.Request.Method.ToString(),
                ctx.Request.Url.RawWithoutQuery,
                endpoint);

            // A decision hook's rewrites replace the result of the static RewriteUrls, on every attempt.
            GatewayDecision decision = facts?.Decision;
            if (decision?.RewritePath != null) url = decision.RewritePath;

            string query = OriginQuery(ctx, endpoint, facts);
            if (!String.IsNullOrEmpty(query)) url += "?" + query;
            return url;
        }

        // The query string sent to an origin: the decision's RewriteQuery or the client's, without a stripped API key.
        private static string OriginQuery(HttpContextBase ctx, ApiEndpoint endpoint, RequestFacts facts)
        {
            string query = facts?.Decision?.RewriteQuery ?? ctx.Request.Query?.Querystring;
            ApiKeyAuthSettings apiKey = endpoint.Authentication.ApiKey;
            if (apiKey.Enabled && apiKey.StripFromRequest && !String.IsNullOrWhiteSpace(apiKey.QueryParameter))
                query = QueryStringTools.Remove(query, apiKey.QueryParameter.Trim());
            return query;
        }

        private static Stream GetRawConnectionStream(HttpContextBase ctx)
        {
            Stream data = ctx?.Request?.Data;
            if (data == null) return null;
            if (_InnerStreamProperty != null && _InnerStreamProperty.DeclaringType != null && _InnerStreamProperty.DeclaringType.IsInstanceOfType(data))
                data = _InnerStreamProperty.GetValue(data) as Stream;
            if (data == null || !data.CanRead || !data.CanWrite) return null;
            return data;
        }

        private void AbortClientConnection(HttpContextBase ctx)
        {
            Stream raw = ctx.Request.Protocol == HttpProtocol.Http1 ? GetRawConnectionStream(ctx) : null;
            if (raw == null) return;

            try
            {
                raw.Dispose();
            }
            catch (IOException)
            {
                // Already closed.
            }
            catch (ObjectDisposedException)
            {
                // Already closed.
            }

            ctx.Response.ResponseSent = true;
            ctx.RouteType = WatsonWebserver.Core.Routing.RouteTypeEnum.WebSocket;
        }

        private async Task ProxyWebSocketAsync(
            HttpContextBase ctx,
            RequestFacts facts,
            MatchingApiEndpoint match,
            AuthContext authContext,
            RequestCaptureContext captureContext,
            Guid requestGuid,
            string cookieOrigin,
            string cookieResult,
            ProxyAttemptState state)
        {
            ApiEndpoint endpoint = match.Endpoint;
            string endpointId = endpoint.Identifier;

            Stream clientStream = ctx.Request.Protocol == HttpProtocol.Http1 ? GetRawConnectionStream(ctx) : null;
            if (clientStream == null)
            {
                SwitchboardTelemetry.RecordWebSocketConnection(endpointId, "none", TelemetryLabels.WebSocketResult.Error);
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadRequest, "WebSocket upgrade is supported only over HTTP/1.1", captureContext, captureMessage: "WebSocket upgrade not supported on this connection", policy: TelemetryLabels.Policy.UpgradeUnsupported).ConfigureAwait(false);
                return;
            }

            // E7: an endpoint with a WebSocket interceptor relays messages through it; a key with no factory answers 503.
            string interceptorKey = endpoint.Hooks.WebSocketInterceptor;
            IWebSocketInterceptorFactory interceptorFactory = null;
            if (interceptorKey != null)
            {
                interceptorFactory = await ResolveWebSocketInterceptorAsync(ctx, facts, endpoint, interceptorKey, captureContext).ConfigureAwait(false);
                if (interceptorFactory == null) return;
            }

            if (captureContext != null) captureContext.ResponseBody = "[websocket upgrade]";

            HashSet<string> triedOrigins = new HashSet<string>(StringComparer.Ordinal);
            int maxAttempts = 1 + endpoint.MaxRetries;
            string timeoutPhase = null;
            string lastOrigin = "none";

            // Bytes are recorded as they are relayed rather than once at close, so long-lived tunnels show
            // throughput while they run. One delegate per tunnel; each call records one counter measurement.
            Action<bool, long> onBytes = (clientToOrigin, n) =>
            {
                if (clientToOrigin) SwitchboardTelemetry.RecordWebSocketBytes(endpointId, n, 0);
                else SwitchboardTelemetry.RecordWebSocketBytes(endpointId, 0, n);
            };

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                OriginSelection selection = FindOriginServer(endpoint, facts, cookieOrigin, triedOrigins);
                if (attempt == 0 && (selection.Origin == null || selection.Rejected) && endpoint.RetryPolicy.WaitForOriginMs > 0)
                {
                    // 7.4.0 hold-until-available, as for other requests.
                    selection = await WaitForOriginAsync(ctx, endpoint, facts, cookieOrigin, triedOrigins, null, selection).ConfigureAwait(false);
                    if (selection == null)
                    {
                        facts.AnalyticsMarks.ClientAbortStatus = 499;
                        if (captureContext != null)
                        {
                            captureContext.StatusCode = 499;
                            captureContext.ErrorMessage = "Client disconnected while waiting for an available origin";
                        }
                        AbortClientConnection(ctx);
                        return;
                    }
                }
                if (selection.Rejected)
                {
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "The origin assigned to your request is unavailable", captureContext, captureMessage: "Pinned origin unavailable", policy: TelemetryLabels.Policy.PinnedUnavailable).ConfigureAwait(false);
                    return;
                }

                OriginServer origin = selection.Origin;
                if (origin == null) break;
                triedOrigins.Add(origin.Identifier);
                facts.OriginId = origin.Identifier;
                lastOrigin = origin.Identifier;
                RecordSelectionTelemetry(endpoint, origin, selection, attempt, endpoint.Affinity.Cookie.Enabled, cookieResult);
                if (attempt == 0) CountAffinity(facts, endpoint, origin, null, cookieOrigin);
                if (attempt > 0) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.Retries, facts, endpoint.Identifier, OriginKey(origin));

                if (captureContext != null)
                {
                    captureContext.OriginIdentifier = origin.Identifier;
                    captureContext.Origin = origin;
                }

                NameValueCollection headers = BuildOutgoingHeaders(ctx, endpoint, facts, authContext, requestGuid);
                // The tunnel makes its own TLS connection with the origin's server name, so only Host changes here.
                string hostOverride = OriginHostOverride(ctx, endpoint, headers);
                headers.Remove("Host");
                headers.Remove("Upgrade");
                headers.Remove("Connection");
                headers.Remove("Content-Length");
                // Q3: an intercepted connection offers no extensions, so no compressed frames arrive.
                if (interceptorFactory != null) headers.Remove("Sec-WebSocket-Extensions");
                NameValueCollection head = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                head.Add("Host", hostOverride ?? OriginTls.HostHeader(origin) ?? origin.Hostname + ":" + origin.Port.ToString(CultureInfo.InvariantCulture));
                head.Add("Upgrade", "websocket");
                head.Add("Connection", "Upgrade");
                head.Add(headers);

                // The prefix and path are joined by parsing them as a URI, which resolves dot segments unless the endpoint
                // preserves them (SB-6).
                string pathAndQuery = origin.UrlPrefix.Length > 0
                    ? OriginUri(origin.UrlPrefix + BuildOriginPathAndQuery(ctx, endpoint, facts), endpoint).PathAndQuery
                    : BuildOriginPathAndQuery(ctx, endpoint, facts);
                facts.OriginTarget = pathAndQuery;

                NameValueCollection extra = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                extra.Add(Constants.OriginServerHeader, origin.Identifier);
                extra.Add(Constants.RequestIdHeader, requestGuid.ToString());
                bool issuesCookie = endpoint.Affinity.Cookie.Enabled && !origin.IsDraining && !String.Equals(cookieOrigin, origin.Identifier, StringComparison.Ordinal);
                if (issuesCookie)
                    extra.Add("Set-Cookie", AffinityCookieCodec.BuildSetCookie(endpoint.Affinity.Cookie, CookieCodec().Encode(endpoint.Identifier, origin.Identifier), facts.Scheme == "https"));
                HeaderRuleApplier.Apply(endpoint.HeaderRules, HeaderRulePhaseEnum.Response, extra, facts);

                int connectTimeout = endpoint.Timeouts.ConnectTimeoutMs > 0 ? endpoint.Timeouts.ConnectTimeoutMs : (endpoint.TimeoutMs > 0 ? endpoint.TimeoutMs : 10000);
                int handshakeTimeout = endpoint.Timeouts.EffectiveResponseHeadersTimeoutMs(endpoint.TimeoutMs);

                TunnelOptions options = new TunnelOptions
                {
                    Hostname = origin.Hostname,
                    ConnectAddress = origin.Address,
                    Port = origin.Port,
                    Ssl = origin.Ssl,
                    Tls = origin.Connection?.Tls,
                    RequestHead = UpgradeTunnel.BuildRequestHead("GET", pathAndQuery, head),
                    ConnectTimeoutMs = connectTimeout,
                    HandshakeTimeoutMs = handshakeTimeout > 0 ? handshakeTimeout : 30000,
                    IdleTimeoutMs = endpoint.Timeouts.IdleTimeoutMs,
                    AdditionalResponseHeaders = extra,
                    OnBytesRelayed = onBytes
                };
                if (interceptorFactory != null)
                    options.MessageRelay = BuildWebSocketMessageRelay(ctx, facts, endpoint, interceptorKey, interceptorFactory, origin, requestGuid, onBytes);

                // The connection outcome is recorded as soon as the origin's response head is relayed, so an
                // upgraded tunnel is counted (and shown as active) while it runs, not when it closes.
                string originId = origin.Identifier;
                long upgradedAt = 0;
                Switchboard.Core.Analytics.AnalyticsOpenCell tunnelCell = null;
                // 7.2.0 (SB-7): an upgraded WebSocket is tracked with its origin, so an origin drain with CloseWebSockets
                // (or a shutdown with CloseWebSocketsAtDrainTimeout) can close it; cancelling this source closes a tunnel.
                using CancellationTokenSource tunnelCts = new CancellationTokenSource();
                OpenWebSocket trackedWebSocket = null;
                bool intercepted = interceptorFactory != null;
                options.OnResponseStarted = status =>
                {
                    long headersAt = Stopwatch.GetTimestamp();
                    facts.AnalyticsMarks.OriginHeadersTicks = headersAt;
                    facts.AnalyticsMarks.FirstByteTicks = headersAt;
                    if (status == 101)
                    {
                        upgradedAt = Stopwatch.GetTimestamp();
                        facts.AnalyticsMarks.UpgradedTicks = upgradedAt;
                        SwitchboardTelemetry.RecordWebSocketConnection(endpointId, originId, TelemetryLabels.WebSocketResult.Upgraded);
                        SwitchboardTelemetry.RecordWebSocketActive(endpointId, originId, 1);
                        tunnelCell = _Analytics?.WebSocketTunnels.Cell(facts.ListenerId, endpointId);
                        tunnelCell?.Open();
                        Interlocked.Increment(ref _WebSocketTunnelsOpen);
                        trackedWebSocket = TrackWebSocket(requestGuid.ToString(), origin, endpoint, tunnelCts, intercepted);
                    }
                    else
                    {
                        SwitchboardTelemetry.RecordWebSocketConnection(endpointId, originId, TelemetryLabels.WebSocketResult.RejectedByOrigin);
                    }
                };

                if (origin.LogRequest)
                    _Logging.Debug(_Header + "origin " + origin.Identifier + " request: GET " + RedactorFor(facts, endpoint).RedactUrl(pathAndQuery, endpoint) + " (websocket upgrade) endpoint " + endpointId + " request " + requestGuid.ToString() + " client " + LogClientIp(facts, endpoint) + " attempt " + (attempt + 1));

                Interlocked.Increment(ref origin.ActiveRequests);
                TunnelResult result;
                Stopwatch sw = Stopwatch.StartNew();
                facts.AnalyticsMarks.OriginSentTicks = Stopwatch.GetTimestamp();
                facts.AnalyticsMarks.OriginHeadersTicks = 0;
                try
                {
                    _Logging.Debug(_Header + "tunneling websocket request " + requestGuid.ToString() + " to origin " + origin.Identifier);
                    result = await UpgradeTunnel.RunAsync(clientStream, options, tunnelCts.Token).ConfigureAwait(false);
                }
                finally
                {
                    UntrackWebSocket(trackedWebSocket);
                    Interlocked.Decrement(ref origin.ActiveRequests);
                    if (upgradedAt != 0)
                    {
                        SwitchboardTelemetry.RecordWebSocketActive(endpointId, originId, -1);
                        tunnelCell?.Close();
                        Interlocked.Decrement(ref _WebSocketTunnelsOpen);
                        SwitchboardTelemetry.RecordWebSocketTunnelDuration(endpointId, Stopwatch.GetElapsedTime(upgradedAt).TotalSeconds);
                    }
                }

                if (origin.LogResponse)
                {
                    if (result.ResponseStarted)
                        _Logging.Debug(_Header + "origin " + origin.Identifier + " response: status " + result.StatusCode + " (" + sw.ElapsedMilliseconds + "ms, " + result.BytesFromOrigin + " bytes down, " + result.BytesFromClient + " bytes up" + (result.Upgraded ? ", tunnel closed" : "") + ") endpoint " + endpointId + " request " + requestGuid.ToString());
                    else
                        _Logging.Debug(_Header + "origin " + origin.Identifier + " response: none (" + result.FailedPhase + " failed after " + sw.ElapsedMilliseconds + "ms: " + result.Error + ") endpoint " + endpointId + " request " + requestGuid.ToString());
                }

                if (result.ResponseStarted)
                {
                    // The tunnel wrote the response directly to the connection; tell the server not to write
                    // another and to close the connection when this handler returns.
                    ctx.Response.StatusCode = result.StatusCode;
                    ctx.Response.ResponseSent = true;
                    ctx.RouteType = WatsonWebserver.Core.Routing.RouteTypeEnum.WebSocket;
                    facts.AnalyticsMarks.Source = Switchboard.Core.Models.Analytics.ResponseSourceEnum.Origin;
                    facts.AnalyticsMarks.Origin = origin.Parent?.Identifier ?? origin.Identifier;
                    facts.AnalyticsMarks.OriginProtocol = Switchboard.Core.Models.Analytics.ClientHttpVersionEnum.Http11;
                    if (result.Upgraded) facts.AnalyticsMarks.Special = Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.WebSocket;
                    facts.AnalyticsMarks.BytesOut = result.BytesFromOrigin;
                    facts.AnalyticsMarks.BytesIn = result.BytesFromClient;
                    // A long-lived tunnel's duration says nothing about origin latency, so only non-upgrade
                    // responses feed passive health and latency tracking.
                    if (result.Upgraded) SwitchboardTelemetry.RecordOriginRequest(origin.Identifier, result.StatusCode);
                    else RecordProxyOutcome(origin, endpoint.Identifier, facts?.ListenerId, result.StatusCode, true, sw.Elapsed.TotalMilliseconds);
                    if (issuesCookie)
                    {
                        SwitchboardTelemetry.RecordAffinityCookie(endpointId, TelemetryLabels.AffinityResult.Issued);
                        CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.AffinityCookiePins, facts, endpointId, OriginKey(origin));
                    }

                    if (captureContext != null)
                    {
                        captureContext.StatusCode = result.StatusCode;
                        if (result.IdleClosed) captureContext.ErrorMessage = "WebSocket closed after idle timeout";
                        else if (interceptorFactory != null && result.Error != null) captureContext.ErrorMessage = result.Error;
                    }

                    _Logging.Debug(_Header + "websocket request " + requestGuid.ToString() + " ended (" + result.StatusCode + ", " + result.BytesFromClient + " bytes up, " + result.BytesFromOrigin + " bytes down)");
                    return;
                }

                RecordProxyOutcome(origin, endpoint.Identifier, facts?.ListenerId, 0, false, sw.Elapsed.TotalMilliseconds);
                if (result.TimedOut)
                {
                    timeoutPhase = result.FailedPhase == "connect" ? "connect" : "response_headers";
                    SwitchboardTelemetry.RecordTimeout(endpoint.Identifier, timeoutPhase);
                    CountAnalytics(TimeoutCounter(timeoutPhase), facts, endpoint.Identifier, OriginKey(origin));
                }
                else
                {
                    timeoutPhase = null;
                }

                _Logging.Warn(_Header + "websocket " + result.FailedPhase + " to origin " + origin.Identifier + " failed: " + result.Error);
                if (attempt < maxAttempts - 1)
                {
                    SwitchboardTelemetry.RecordFailover(endpoint.Identifier, origin.Identifier);
                    CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.Failovers, facts, endpoint.Identifier, OriginKey(origin));
                }
            }

            SwitchboardTelemetry.RecordWebSocketConnection(endpointId, lastOrigin, TelemetryLabels.WebSocketResult.Error);

            if (timeoutPhase != null)
            {
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "Origin " + timeoutPhase.Replace('_', ' ') + " timeout", captureContext, captureMessage: "Origin " + timeoutPhase + " timeout", policy: TelemetryLabels.Policy.Timeout).ConfigureAwait(false);
                return;
            }

            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadGateway, "No origin servers are available to service your request", captureContext, captureMessage: "No response from origin", policy: TelemetryLabels.Policy.NoOrigin).ConfigureAwait(false);
        }


        private void CaptureBufferedRequestBody(RequestCaptureContext captureContext, byte[] data)
        {
            if (captureContext == null) throw new ArgumentNullException(nameof(captureContext));
            if (data == null || data.Length < 1) return;

            try
            {
                captureContext.RequestBody = Encoding.UTF8.GetString(data);
            }
            catch
            {
                // Binary data that can't be converted to UTF-8
                captureContext.RequestBody = "[binary data: " + data.Length + " bytes]";
            }
        }

        private bool ShouldForwardRequestHeader(string key, ApiEndpoint endpoint)
        {
            if (String.IsNullOrEmpty(key)) return false;

            string lower = key.ToLowerInvariant();

            switch (lower)
            {
                case "connection":
                case "content-length":
                case "host":
                case "keep-alive":
                case "proxy-connection":
                case "te":
                case "trailer":
                case "transfer-encoding":
                case "upgrade":
                    return false;
            }

            if (endpoint != null)
            {
                if (endpoint.BlockedHeaders != null
                    && endpoint.BlockedHeaders.Any(h => !String.IsNullOrEmpty(h) && h.Equals(lower, StringComparison.OrdinalIgnoreCase)))
                    return false;

                if (endpoint.UseGlobalBlockedHeaders
                    && _Settings.BlockedHeaders != null
                    && _Settings.BlockedHeaders.Any(h => !String.IsNullOrEmpty(h) && h.Equals(lower, StringComparison.OrdinalIgnoreCase)))
                    return false;
            }

            return true;
        }

        private bool TryExtractChunkedPayload(byte[] data, out byte[] payload)
        {
            payload = null;
            if (data == null || data.Length < 1) return false;

            byte[] current = data;
            bool extracted = false;

            while (TryFlattenChunkedBody(current, out byte[] next))
            {
                current = next;
                extracted = true;
            }

            if (!extracted) return false;

            payload = current ?? Array.Empty<byte>();
            return true;
        }

        private bool TryFlattenChunkedBody(byte[] data, out byte[] payload)
        {
            payload = null;
            if (data == null || data.Length < 1) return false;

            int offset = 0;
            List<byte> flattened = new List<byte>();

            while (offset < data.Length)
            {
                if (!TryReadAsciiLine(data, ref offset, out string lengthLine)) return false;
                if (String.IsNullOrWhiteSpace(lengthLine)) continue;

                string[] lengthParts = lengthLine.Split(';');
                string lengthText = lengthParts[0].Trim();

                if (!Int32.TryParse(lengthText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int chunkLength)
                    || chunkLength < 0)
                {
                    return false;
                }

                if (chunkLength == 0)
                {
                    payload = flattened.ToArray();
                    return true;
                }

                if (offset + chunkLength > data.Length) return false;

                for (int i = 0; i < chunkLength; i++)
                {
                    flattened.Add(data[offset + i]);
                }

                offset += chunkLength;

                if (!ConsumeLineEnding(data, ref offset)) return false;
            }

            return false;
        }

        private bool TryReadAsciiLine(byte[] data, ref int offset, out string line)
        {
            line = null;
            if (data == null || offset < 0 || offset >= data.Length) return false;

            int start = offset;

            while (offset < data.Length)
            {
                if (data[offset] == 0x0A)
                {
                    int length = offset - start;
                    if (length > 0 && data[offset - 1] == 0x0D) length--;
                    line = Encoding.ASCII.GetString(data, start, length);
                    offset++;
                    return true;
                }

                offset++;
            }

            return false;
        }

        private bool ConsumeLineEnding(byte[] data, ref int offset)
        {
            if (data == null || offset < 0 || offset >= data.Length) return false;

            if (data[offset] == 0x0D)
            {
                if (offset + 1 >= data.Length || data[offset + 1] != 0x0A) return false;
                offset += 2;
                return true;
            }

            if (data[offset] == 0x0A)
            {
                offset++;
                return true;
            }

            return false;
        }

        private async Task GetRootRoute(HttpContextBase ctx, HttpListenerSettings listener)
        {
            // A configured API endpoint for GET / takes precedence over the built-in homepage, so the
            // root path can be proxied like any other route; the homepage is only a fallback.
            if (FindApiEndpoint(ctx, listener) != null)
            {
                await DefaultRoute(ctx, listener).ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = Constants.HtmlContentType;
            await ctx.Response.Send(Constants.HtmlHomepage).ConfigureAwait(false);
        }

        private async Task HeadRootRoute(HttpContextBase ctx, HttpListenerSettings listener)
        {
            // A configured API endpoint for HEAD / takes precedence over the built-in homepage.
            if (FindApiEndpoint(ctx, listener) != null)
            {
                await DefaultRoute(ctx, listener).ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = Constants.TextContentType;
            await ctx.Response.Send().ConfigureAwait(false);
        }

        private async Task GetFaviconRoute(HttpContextBase ctx)
        {
            // The icon is beside the assemblies; the working directory is wherever the process was started (7.5.0).
            string path = File.Exists(Constants.FaviconFilename) ? Constants.FaviconFilename : Path.Combine(AppContext.BaseDirectory, Constants.FaviconFilename);
            if (!File.Exists(path))
            {
                ctx.Response.StatusCode = 404;
                await ctx.Response.Send().ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = Constants.FaviconContentType;
            await ctx.Response.Send(await File.ReadAllBytesAsync(path, ctx.Token).ConfigureAwait(false), ctx.Token).ConfigureAwait(false);
        }

        private async Task HeadFaviconRoute(HttpContextBase ctx)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = Constants.FaviconContentType;
            await ctx.Response.Send();
        }

        private MatchingApiEndpoint FindApiEndpoint(HttpContextBase ctx, HttpListenerSettings listener)
        {
            // Routes without a catch-all win in configuration order; catch-all routes ({*name}) are a
            // fallback, most specific first. Host and condition tiers apply first. See RouteMatcher.
            RequestFacts facts = BuildFacts(ctx, Guid.Empty, listener);
            return RouteMatcher.FindEndpoint(_Settings.Endpoints, ctx.Request.Method.ToString(), ctx.Request.Url.RawWithoutQuery, facts);
        }

        private OriginSelection FindOriginServer(ApiEndpoint endpoint, RequestFacts facts, string cookieOrigin, ISet<string> exclude, string learnedOrigin = null)
        {
            if (endpoint == null) return new OriginSelection();

            lock (endpoint.Lock)
            {
                return OriginSelector.SelectOrigin(endpoint, _Settings.Origins, facts, cookieOrigin, learnedOrigin, exclude, _Random, DateTime.UtcNow);
            }
        }

        // 7.4.0 hold-until-available (RetryPolicy.WaitForOriginMs): run origin selection again every WaitForOriginPollMs until
        // it finds an origin or the wait (capped by the endpoint's TimeoutMs) runs out. Returns the selection with an origin,
        // else the last one (no origin, or a Reject pinning rule's origin still unavailable) for the usual 502 or 503; null
        // when the client went away while waiting.
        private async Task<OriginSelection> WaitForOriginAsync(HttpContextBase ctx, ApiEndpoint endpoint, RequestFacts facts, string cookieOrigin, ISet<string> exclude, string learnedOrigin, OriginSelection selection)
        {
            RetryPolicy policy = endpoint.RetryPolicy;
            int waitMs = policy.WaitForOriginMs;
            if (endpoint.TimeoutMs > 0) waitMs = Math.Min(waitMs, endpoint.TimeoutMs);
            if (waitMs <= 0) return selection;

            CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.OriginWaits, facts, endpoint.Identifier);
            CancellationToken clientToken = ClientToken(ctx);
            long started = Stopwatch.GetTimestamp();
            string outcome = TelemetryLabels.OriginWaitOutcome.Timeout;

            while (true)
            {
                double remaining = waitMs - Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (remaining <= 0) break;
                int delay = (int)Math.Min(policy.WaitForOriginPollMs, Math.Ceiling(remaining));
                try
                {
                    await Task.Delay(delay, clientToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    SwitchboardTelemetry.RecordOriginWait(endpoint.Identifier, TelemetryLabels.OriginWaitOutcome.ClientDisconnected, Stopwatch.GetElapsedTime(started).TotalSeconds);
                    _Logging.Debug(_Header + "client went away while request " + facts.RequestId + " waited for an available origin on endpoint " + endpoint.Identifier);
                    return null;
                }

                selection = FindOriginServer(endpoint, facts, cookieOrigin, exclude, learnedOrigin);
                if (selection.Origin != null)
                {
                    outcome = TelemetryLabels.OriginWaitOutcome.Available;
                    break;
                }
            }

            double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
            SwitchboardTelemetry.RecordOriginWait(endpoint.Identifier, outcome, seconds);
            if (outcome == TelemetryLabels.OriginWaitOutcome.Timeout)
            {
                CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.OriginWaitTimeouts, facts, endpoint.Identifier);
                _Logging.Warn(_Header + "no origin became available within " + waitMs + "ms for endpoint " + endpoint.Identifier);
            }
            else
            {
                _Logging.Debug(_Header + "origin " + selection.Origin.Identifier + " became available after " + (int)(seconds * 1000) + "ms for endpoint " + endpoint.Identifier);
            }
            return selection;
        }

        // Idempotent methods may be safely retried against another origin after a failed attempt.
        /// <summary>
        /// Whether a failed send never delivered the request to the origin: the TCP connection, DNS lookup, or TLS
        /// handshake failed, or the connect timeout fired. Only then is a non-idempotent request safe to retry.
        /// </summary>
        // The web server's per-request token: cancelled when the client disconnects or resets its stream.
        private static CancellationToken ClientToken(HttpContextBase ctx)
        {
            try
            {
                return ctx.Token;
            }
            catch (ObjectDisposedException)
            {
                return new CancellationToken(true);
            }
        }

        private static bool IsClientGone(HttpContextBase ctx, CancellationToken clientToken)
        {
            return clientToken.IsCancellationRequested || ctx.RequestAborted;
        }

        private void LogClientDisconnected(OriginServer origin, ApiEndpoint ep, Guid requestGuid, string phase)
        {
            _Logging.Info(
                _Header
                + "client disconnected while " + phase + "; cancelled the request to origin " + origin.Identifier
                + " for endpoint " + ep.Identifier
                + " for request " + requestGuid.ToString());
        }

        private static bool IsNotSentFailure(Exception error, CancellationTokenSource headersCts)
        {
            if (error is HttpRequestException hre)
            {
                return hre.HttpRequestError == HttpRequestError.ConnectionError
                    || hre.HttpRequestError == HttpRequestError.NameResolutionError
                    || hre.HttpRequestError == HttpRequestError.SecureConnectionError;
            }
            // The handler's ConnectTimeout surfaces as a cancellation caused by a TimeoutException; the
            // response-headers timer (headersCts) means the request may already have been sent.
            if (error is OperationCanceledException && !headersCts.IsCancellationRequested) return HasTimeoutCause(error);
            return false;
        }

        /// <summary>
        /// Copy an origin response's headers and content headers, keeping each raw value as the origin sent it (so
        /// <c>Server: BaseHTTP Python/3.15</c> stays one header). Content-Type, Content-Length, and Transfer-Encoding
        /// are left out: the gateway sets them for the relayed body.
        /// </summary>
        private static NameValueCollection CollectResponseHeaders(HttpResponseMessage resp)
        {
            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            foreach (KeyValuePair<string, HeaderStringValues> header in resp.Headers.NonValidated)
            {
                if (header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string value in header.Value) headers.Add(header.Key, value);
            }
            if (resp.Content != null)
            {
                foreach (KeyValuePair<string, HeaderStringValues> header in resp.Content.Headers.NonValidated)
                {
                    if (header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                    if (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (string value in header.Value) headers.Add(header.Key, value);
                }
            }
            return headers;
        }

        private static string JoinRaw(HttpHeadersNonValidated headers, string name)
        {
            return headers.TryGetValues(name, out HeaderStringValues values) ? String.Join(", ", values) : null;
        }

        /// <summary>
        /// Look the request up in the response cache. Answers it from a fresh entry (or with 504 for
        /// <c>only-if-cached</c>) and returns true; otherwise sets <see cref="ProxyAttemptState.Cache"/> for the trip to
        /// the origin and returns false. With coalescing, a request that finds another request already fetching the
        /// same URL waits for it and then looks again. A decision's <see cref="GatewayDecision.CacheVaryKey"/>
        /// (<paramref name="varyKey"/>) keeps the request to that key's own entries.
        /// </summary>
        private async Task<bool> TryServeFromCacheAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, AuthContext authContext, RequestCaptureContext captureContext, Guid requestGuid, ProxyAttemptState state, string varyKey)
        {
            HttpMethod method = ctx.Request.Method;
            if (method != HttpMethod.GET && method != HttpMethod.HEAD) return false;

            CachePolicy policy = endpoint.Cache;
            RequestCacheIntent intent = HttpCacheRules.ReadRequest(ctx.Request.Headers);
            bool hadAuthorization = !String.IsNullOrEmpty(ctx.Request.Headers?.Get("authorization"));
            bool authenticated = authContext != null || hadAuthorization;

            if (intent.NoStore || (authenticated && !policy.CacheAuthenticated) || IsGrpcRequest(ctx))
            {
                state.Cache = new CacheRequestState { Policy = policy, Bypass = true };
                return false;
            }

            string baseKey = HttpCacheRules.BaseKey(endpoint.Identifier, ctx.Request.Url.RawWithQuery, facts.Scheme, facts.Host, varyKey);
            CachedResponse entry = await ResponseCache.LookupAsync(baseKey, ctx.Request.Headers).ConfigureAwait(false);
            if (Servable(entry, intent))
            {
                await ServeCachedAsync(ctx, facts, endpoint, captureContext, requestGuid, state, entry).ConfigureAwait(false);
                return true;
            }

            DateTime now = DateTime.UtcNow;
            if (entry != null
                && !intent.NoCache
                && (!intent.MaxAgeSeconds.HasValue || entry.AgeSeconds(now) <= intent.MaxAgeSeconds.Value)
                && HttpCacheRules.WithinStaleWindow(entry, HttpCacheRules.StaleWhileRevalidateSeconds(entry, policy), now))
            {
                // stale-while-revalidate: answer at once from the stale entry; one GET per entry then refreshes it.
                IDisposable lease = method == HttpMethod.GET ? ResponseCache.TryBeginRefresh(baseKey) : null;
                await ServeCachedAsync(ctx, facts, endpoint, captureContext, requestGuid, state, entry, stale: true).ConfigureAwait(false);
                if (lease == null) return true;
                state.Cache = new CacheRequestState
                {
                    Policy = policy,
                    BaseKey = baseKey,
                    CanStore = true,
                    Stale = entry.HasValidator ? entry : null,
                    RequestHadAuthorization = authenticated,
                    RefreshOnly = true,
                    RefreshLease = lease
                };
                return false;
            }

            CachedResponse fallback = entry != null && HttpCacheRules.WithinStaleWindow(entry, HttpCacheRules.StaleIfErrorSeconds(entry, policy), now) ? entry : null;

            if (intent.OnlyIfCached)
            {
                ResponseCache.CountResult(endpoint.Identifier, TelemetryLabels.CacheResult.Unavailable);
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "The response is not in the cache (only-if-cached)", captureContext, captureMessage: "Not in cache (only-if-cached)", policy: TelemetryLabels.Policy.NotCached).ConfigureAwait(false);
                return true;
            }

            ResponseCacheService.FillTicket ticket = null;
            if (method == HttpMethod.GET && policy.CoalesceMisses && !intent.NoCache)
            {
                int waitMs = endpoint.Timeouts.EffectiveResponseHeadersTimeoutMs(endpoint.TimeoutMs);
                ticket = await ResponseCache.JoinFillAsync(baseKey, waitMs > 0 ? waitMs : 30000, ctx.Token).ConfigureAwait(false);
                if (!ticket.IsLeader)
                {
                    ticket.Dispose();
                    ticket = null;
                    entry = await ResponseCache.LookupAsync(baseKey, ctx.Request.Headers).ConfigureAwait(false);
                    if (Servable(entry, intent))
                    {
                        await ServeCachedAsync(ctx, facts, endpoint, captureContext, requestGuid, state, entry).ConfigureAwait(false);
                        return true;
                    }
                }
            }

            state.Cache = new CacheRequestState
            {
                Policy = policy,
                BaseKey = baseKey,
                CanStore = method == HttpMethod.GET,
                Stale = method == HttpMethod.GET && entry != null && entry.HasValidator ? entry : null,
                RequestHadAuthorization = authenticated,
                Ticket = ticket,
                Fallback = fallback
            };
            return false;
        }

        private static bool Servable(CachedResponse entry, RequestCacheIntent intent)
        {
            if (entry == null || intent.NoCache) return false;
            DateTime now = DateTime.UtcNow;
            if (!entry.IsFresh(now)) return false;
            if (intent.MaxAgeSeconds.HasValue && entry.AgeSeconds(now) > intent.MaxAgeSeconds.Value) return false;
            return true;
        }

        /// <summary>
        /// Answer a request from a cache entry (fresh, or stale under stale-while-revalidate or stale-if-error, which
        /// is marked <c>X-Cache: STALE</c>): 304 when the client's conditional headers match it, otherwise the stored
        /// response with its current <c>Age</c>, compressed on the way out like an origin response.
        /// </summary>
        private async Task ServeCachedAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, RequestCaptureContext captureContext, Guid requestGuid, ProxyAttemptState state, CachedResponse entry, bool stale = false)
        {
            string hit = stale ? TelemetryLabels.CacheResult.Stale : TelemetryLabels.CacheResult.Hit;
            NameValueCollection headers = entry.ToHeaderCollection();
            headers.Set("Age", ((long)entry.AgeSeconds(DateTime.UtcNow)).ToString(CultureInfo.InvariantCulture));
            if (!String.IsNullOrEmpty(entry.OriginIdentifier)) headers.Set(Constants.OriginServerHeader, entry.OriginIdentifier);
            headers.Set(Constants.RequestIdHeader, requestGuid.ToString());
            headers.Set(Constants.CacheStatusHeader, hit.ToUpperInvariant());
            ApplyResponseDecorations(headers, facts, endpoint, state);

            bool isHead = ctx.Request.Method == HttpMethod.HEAD;
            bool notModified = entry.StatusCode >= 200 && entry.StatusCode < 300
                && HttpCacheRules.NotModified(ctx.Request.Headers, entry.ETag, entry.LastModified);
            int statusCode = notModified ? 304 : entry.StatusCode;
            byte[] body = notModified ? Array.Empty<byte>() : entry.Body;

            CompressionDecision compression = ResponseCompressor.Decide(
                endpoint.Compression,
                ctx.Request.Method.ToString(),
                statusCode,
                entry.ContentType,
                headers,
                facts?.Headers?.Get("accept-encoding") ?? ctx.Request.Headers?.Get("Accept-Encoding"),
                false,
                false,
                body.Length);
            if (compression.AddVary) ResponseCompressor.AddVary(headers);
            if (compression.Encoding.HasValue)
            {
                ResponseCompressor.ApplyEncodingHeaders(headers, compression.Encoding.Value);
                byte[] compressed = ResponseCompressor.Compress(body, compression.Encoding.Value, endpoint.Compression.Level);
                SwitchboardTelemetry.RecordCompression(endpoint.Identifier, ResponseCompressor.Token(compression.Encoding.Value), body.Length, compressed.Length);
                CountCompression(facts, endpoint.Identifier, body.Length, compressed.Length);
                body = compressed;
            }
            else if (compression.SkipReason != null)
            {
                SwitchboardTelemetry.RecordCompressionSkipped(endpoint.Identifier, compression.SkipReason);
            }

            if (captureContext != null)
            {
                captureContext.OriginIdentifier = entry.OriginIdentifier;
                captureContext.StatusCode = statusCode;
                captureContext.ResponseBodySize = entry.Body.Length;
                captureContext.ResponseHeaders = new Dictionary<string, string>();
                foreach (string key in headers.AllKeys)
                {
                    if (!String.IsNullOrEmpty(key)) captureContext.ResponseHeaders[key] = headers.Get(key) ?? "";
                }
                if (entry.ContentType != null && !notModified) captureContext.ResponseHeaders["Content-Type"] = entry.ContentType;
                if (!notModified && entry.Body.Length > 0)
                {
                    try
                    {
                        captureContext.ResponseBody = Encoding.UTF8.GetString(entry.Body);
                    }
                    catch
                    {
                        captureContext.ResponseBody = "[binary data: " + entry.Body.Length + " bytes]";
                    }
                }
            }

            ResponseCache.CountResult(endpoint.Identifier, hit);
            CountCacheResult(facts, endpoint.Identifier, hit);
            if (!isHead)
            {
                SwitchboardTelemetry.RecordCacheBytesServed(endpoint.Identifier, body.Length);
                CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.CacheBytesServed, facts, endpoint.Identifier, null, body.Length);
            }

            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = notModified ? null : entry.ContentType;
            ctx.Response.Headers = headers;
            ctx.Response.ServerSentEvents = false;
            ctx.Response.ChunkedTransfer = false;
            if (facts != null)
            {
                facts.AnalyticsMarks.Source = Switchboard.Core.Models.Analytics.ResponseSourceEnum.Cache;
                facts.AnalyticsMarks.Origin = null;
                facts.AnalyticsMarks.OriginProtocol = null;
                facts.AnalyticsMarks.OriginSentTicks = 0;
                facts.AnalyticsMarks.OriginHeadersTicks = 0;
                facts.AnalyticsMarks.BytesOut = body.Length;
                facts.AnalyticsMarks.FirstByteTicks = Stopwatch.GetTimestamp();
            }
            await ctx.Response.Send(body).ConfigureAwait(false);
        }

        /// <summary>
        /// stale-if-error: answer with the stale entry kept for the request instead of an error, when there is one and
        /// nothing has been sent to the client yet.
        /// </summary>
        /// <returns>True when the client was answered.</returns>
        private async Task<bool> TryServeStaleOnErrorAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, RequestCaptureContext captureContext, Guid requestGuid, ProxyAttemptState state, string reason)
        {
            CachedResponse fallback = state.Cache?.Fallback;
            if (fallback == null || state.Cache.RefreshOnly || ctx.Response.ResponseStarted || ctx.Response.ResponseSent) return false;
            _Logging.Warn(_Header + "origin failed for endpoint " + endpoint.Identifier + " (" + reason + "); serving a stale cached response (stale-if-error) to request " + requestGuid.ToString());
            ctx.Response.ChunkedTransfer = false;
            ctx.Response.ServerSentEvents = false;
            await ServeCachedAsync(ctx, facts, endpoint, captureContext, requestGuid, state, fallback, stale: true).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// Prepare the origin request of a cacheable GET: drop the client's own conditional headers, so the origin
        /// returns a full response that can be stored (the gateway answers the client's conditions itself), and
        /// revalidate a stale entry with its validators.
        /// </summary>
        private static void ApplyCacheConditionals(NameValueCollection outgoing, CacheRequestState cache)
        {
            cache.RequestTimeUtc = DateTime.UtcNow;
            if (!cache.CanStore) return;
            outgoing.Remove("If-None-Match");
            outgoing.Remove("If-Modified-Since");
            if (cache.Stale == null) return;
            if (cache.Stale.ETag != null) outgoing.Set("If-None-Match", cache.Stale.ETag);
            else if (cache.Stale.LastModified != null) outgoing.Set("If-Modified-Since", cache.Stale.LastModified);
        }

        /// <summary>
        /// Store an origin response to a cacheable GET when the HTTP caching rules allow it.
        /// </summary>
        private async Task StoreResponseAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, OriginServer origin, CacheRequestState cache, int statusCode, string contentType, NameValueCollection originHeaders, byte[] body, bool streamed, DateTime responseTime)
        {
            if (streamed)
            {
                SwitchboardTelemetry.RecordCacheNotStored(endpoint.Identifier, "streaming");
                CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.CacheNotStored, facts, endpoint.Identifier);
                return;
            }

            NameValueCollection endToEnd = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            endToEnd.Add(originHeaders);
            HeaderRuleApplier.StripHopByHop(endToEnd);

            StoreDecision decision = HttpCacheRules.DecideStore(cache.Policy, statusCode, endToEnd, body.Length, cache.RequestHadAuthorization, responseTime);
            if (!decision.Storable)
            {
                SwitchboardTelemetry.RecordCacheNotStored(endpoint.Identifier, decision.Reason);
                CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.CacheNotStored, facts, endpoint.Identifier);
                return;
            }

            CachedResponse entry = HttpCacheRules.BuildEntry(statusCode, contentType, endToEnd, body, origin.Identifier, cache.RequestTimeUtc, responseTime, decision.FreshnessSeconds);
            if (await ResponseCache.StoreAsync(cache.BaseKey, cache.Policy, ctx.Request.Headers, entry, responseTime).ConfigureAwait(false))
            {
                SwitchboardTelemetry.RecordCacheStore(endpoint.Identifier);
                CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.CacheStores, facts, endpoint.Identifier);
            }
            else
            {
                SwitchboardTelemetry.RecordCacheNotStored(endpoint.Identifier, "store_failed");
                CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.CacheNotStored, facts, endpoint.Identifier);
            }
        }

        /// <summary>
        /// After a successful unsafe request (POST, PUT, PATCH, DELETE, and other methods than GET, HEAD, OPTIONS, and
        /// TRACE), delete the cached responses for its URL on every caching endpoint (RFC 9111 section 4.4).
        /// </summary>
        private async Task InvalidateAfterUnsafeRequestAsync(HttpContextBase ctx, RequestFacts facts, int statusCode)
        {
            if (ResponseCache == null) return;
            HttpMethod method = ctx.Request.Method;
            if (method == HttpMethod.GET || method == HttpMethod.HEAD || method == HttpMethod.OPTIONS || method == HttpMethod.TRACE) return;
            if (statusCode < 200 || statusCode >= 400) return;

            foreach (ApiEndpoint e in _Settings.Endpoints)
            {
                if (e == null || !e.Cache.Enabled) continue;
                try
                {
                    int purged = await ResponseCache.PurgeAsync(HttpCacheRules.UrlPrefix(e.Identifier, ctx.Request.Url.RawWithQuery), "invalidation").ConfigureAwait(false);
                    if (purged > 0) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.CacheKeysPurged, facts, e.Identifier, null, purged);
                }
                catch (ResponseCacheStoreException ex)
                {
                    // The request itself succeeded; the stale entries expire on their own.
                    _Logging.Warn(_Header + "cache invalidation for endpoint " + e.Identifier + " failed: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// A gRPC call: HTTP/2 (or 3) with a gRPC content type. gRPC over HTTP/1.1 does not exist, so an HTTP/1.1
        /// request with that content type keeps ordinary HTTP error responses.
        /// </summary>
        private static bool IsGrpcRequest(HttpContextBase ctx)
        {
            if (ctx?.Request == null) return false;
            if (ctx.Request.Protocol != HttpProtocol.Http2 && ctx.Request.Protocol != HttpProtocol.Http3) return false;
            return GrpcProtocol.IsGrpcContentType(ctx.Request.ContentType);
        }

        // 7.2.2 SB-10: true when a body-less request has a content header to forward: the client's Content-Type, or
        // any other content-* header in the outgoing set except Content-Length (the transport's) and a
        // Content-Encoding the gateway decoded.
        private static bool HasForwardableContentHeader(HttpContextBase ctx, NameValueCollection outgoing, ProxyAttemptState state)
        {
            if (!String.IsNullOrEmpty(ctx.Request.ContentType)) return true;
            foreach (string key in outgoing.AllKeys)
            {
                if (String.IsNullOrEmpty(key) || !key.StartsWith("content-", StringComparison.OrdinalIgnoreCase)) continue;
                if (key.Equals("content-length", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("content-type", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (state.RequestCodings != null && key.Equals("content-encoding", StringComparison.OrdinalIgnoreCase)) continue;
                if (!String.IsNullOrEmpty(outgoing.Get(key))) return true;
            }
            return false;
        }

        /// <summary>
        /// A request whose body is relayed as it arrives rather than buffered: HTTP/1.1 chunked bodies Watson did not
        /// buffer, and gRPC calls. Such a body can be read only once, so it is not captured or logged.
        /// </summary>
        /// <summary>
        /// True when the request body is relayed to the origin as it arrives instead of being held in memory: gRPC
        /// calls, chunked uploads, and bodies that declare a Content-Length over
        /// <see cref="Constants.BufferedBodyLimit"/>. A body something already read in full (an authentication callback,
        /// for example) is sent from memory as before.
        /// </summary>
        private static bool IsStreamedRequestBody(HttpContextBase ctx)
        {
            if (IsGrpcRequest(ctx)) return true;
            if (IsRequestBodyBuffered(ctx.Request)) return false;
            return ctx.Request.ChunkedTransfer || ctx.Request.ContentLength > Constants.BufferedBodyLimit;
        }

        private static readonly ConcurrentDictionary<Type, FieldInfo> _BufferedBodyFields = new ConcurrentDictionary<Type, FieldInfo>();

        /// <summary>
        /// Whether the web server already read the request body into memory (its <c>DataAsBytes</c> was used).
        /// Reading <c>DataAsBytes</c> to find out would read the body, so the request's cached copy is inspected instead.
        /// </summary>
        private static bool IsRequestBodyBuffered(HttpRequestBase request)
        {
            if (request == null) return false;
            FieldInfo field = _BufferedBodyFields.GetOrAdd(request.GetType(), t =>
            {
                for (Type current = t; current != null; current = current.BaseType)
                {
                    FieldInfo f = current.GetField("_DataAsBytes", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (f != null && f.FieldType == typeof(byte[])) return f;
                }
                return null;
            });
            return field != null && field.GetValue(request) != null;
        }

        /// <summary>
        /// A chunk reader that yields <paramref name="prefix"/> first (when not empty) and then the chunks of
        /// <paramref name="rest"/> (plan item SB-5: a body without a length the decision hook read in part).
        /// </summary>
        private static Func<CancellationToken, Task<(byte[] Data, bool IsFinal)>> PrefixedChunkReader(byte[] prefix, Func<CancellationToken, Task<(byte[] Data, bool IsFinal)>> rest)
        {
            bool prefixSent = prefix == null || prefix.Length == 0;
            return async token =>
            {
                if (!prefixSent)
                {
                    prefixSent = true;
                    return (prefix, false);
                }
                return await rest(token).ConfigureAwait(false);
            };
        }

        /// <summary>
        /// Reads a body of declared length from the request stream, in pieces of up to 64 KiB, each read limited by the
        /// idle timeout when one is set. A client that stops before the declared length fails the upload.
        /// </summary>
        private static Func<CancellationToken, Task<(byte[] Data, bool IsFinal)>> DeclaredLengthReader(Stream body, long length, int idleTimeoutMs)
        {
            long remaining = length;
            byte[] buffer = new byte[65536];
            return async token =>
            {
                if (remaining <= 0 || body == null) return (Array.Empty<byte>(), true);
                using CancellationTokenSource idle = idleTimeoutMs > 0 ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
                idle?.CancelAfter(idleTimeoutMs);
                int want = (int)Math.Min(buffer.Length, remaining);
                int read = await body.ReadAsync(buffer.AsMemory(0, want), idle?.Token ?? token).ConfigureAwait(false);
                if (read <= 0)
                    throw new IOException("The client closed its request body after " + (length - remaining) + " of " + length + " bytes.");
                remaining -= read;
                byte[] data = new byte[read];
                Buffer.BlockCopy(buffer, 0, data, 0, read);
                return (data, remaining <= 0);
            };
        }

        private static void TryCancelAfter(CancellationTokenSource cts, int milliseconds)
        {
            try
            {
                cts.CancelAfter(milliseconds);
            }
            catch (ObjectDisposedException)
            {
                // The attempt already ended.
            }
        }

        /// <summary>
        /// Limits each read of a chunk reader by the idle timeout, when one is set.
        /// </summary>
        private static Func<CancellationToken, Task<(byte[] Data, bool IsFinal)>> WithIdleTimeout(Func<CancellationToken, Task<(byte[] Data, bool IsFinal)>> reader, int idleTimeoutMs)
        {
            if (idleTimeoutMs <= 0) return reader;
            return async token =>
            {
                using CancellationTokenSource idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                idle.CancelAfter(idleTimeoutMs);
                return await reader(idle.Token).ConfigureAwait(false);
            };
        }

        /// <summary>
        /// Apply <c>Compression.DecompressRequests</c> to a request whose <c>Content-Encoding</c> names codings Switchboard
        /// decodes: sets <see cref="ProxyAttemptState.RequestCodings"/> and, for a buffered body, decodes it once into
        /// <see cref="ProxyAttemptState.DecodedRequestBody"/> (a streamed body is decoded as it is forwarded). Returns false
        /// when the request has been answered: 413 when the decoded body passes the limit, 400 when it cannot be decoded.
        /// Never reads a streamed body.
        /// </summary>
        private async Task<bool> TryDecodeRequestBodyAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state, RequestCaptureContext captureContext)
        {
            if (!endpoint.Compression.DecompressRequests
                || IsGrpcRequest(ctx)
                || !RequestDecompressor.TryParse(ctx.Request.Headers?.Get("Content-Encoding"), out List<CompressionEncodingEnum> requestCodings))
                return true;

            state.RequestCodings = requestCodings;
            string requestEncoding = String.Join(", ", requestCodings.Select(ResponseCompressor.Token));
            // SB-5: a body without a length the decision hook read in full is decoded as a buffered one.
            if (state.HookRequestBody != null || !IsStreamedRequestBody(ctx))
            {
                byte[] compressedBody = state.HookRequestBody ?? ctx.Request.DataAsBytes ?? Array.Empty<byte>();
                try
                {
                    state.DecodedRequestBody = RequestDecompressor.Decompress(compressedBody, requestCodings, DecompressedBodyLimit(endpoint));
                }
                catch (RequestBodyTooLargeException tooLarge)
                {
                    _Logging.Warn(_Header + "decompressed request body from " + LogClientIp(facts, endpoint) + " passed the limit of " + tooLarge.MaxBytes + " bytes for endpoint " + endpoint.Identifier);
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.TooLarge, "Your request was too large", captureContext, captureMessage: "Request too large", policy: TelemetryLabels.Policy.BodyTooLarge).ConfigureAwait(false);
                    return false;
                }
                catch (InvalidDataException)
                {
                    _Logging.Warn(_Header + "request body from " + LogClientIp(facts, endpoint) + " could not be decoded as " + requestEncoding + " for endpoint " + endpoint.Identifier);
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadRequest, "The request body could not be decoded as " + requestEncoding, captureContext, captureMessage: "Request body could not be decoded", policy: TelemetryLabels.Policy.BadContentEncoding).ConfigureAwait(false);
                    return false;
                }
                _Logging.Debug(_Header + "decoded " + requestEncoding + " request body: " + compressedBody.Length + " to " + state.DecodedRequestBody.Length + " bytes");
            }
            SwitchboardTelemetry.RecordRequestDecompressed(endpoint.Identifier, requestEncoding);
            CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.RequestsDecompressed, facts, endpoint.Identifier);
            return true;
        }

        /// <summary>
        /// The largest decoded request body an endpoint accepts with <c>Compression.DecompressRequests</c>: the
        /// smaller of <c>MaxRequestBodySize</c> and <c>Compression.MaxDecompressedRequestBytes</c> that is set, or 0
        /// for no limit.
        /// </summary>
        private static long DecompressedBodyLimit(ApiEndpoint endpoint)
        {
            long bodyLimit = endpoint.MaxRequestBodySize;
            long decodeLimit = endpoint.Compression.MaxDecompressedRequestBytes;
            if (bodyLimit <= 0) return decodeLimit;
            if (decodeLimit <= 0) return bodyLimit;
            return Math.Min(bodyLimit, decodeLimit);
        }

        /// <summary>
        /// The web server dispatches HTTP/2 and HTTP/3 requests as soon as their headers arrive
        /// (<c>StreamRequestBodies</c>), with the body possibly still arriving. gRPC calls stay streamed, which client
        /// and bidirectional streaming need; every other body is read in full here, before any policy, so request
        /// matching, capture, retries, and the management API see a buffered body with its real length, as on HTTP/1.1.
        /// A body that declares a Content-Length over <see cref="Constants.BufferedBodyLimit"/> is not read: the
        /// gateway streams it to the origin (see <see cref="IsStreamedRequestBody"/>).
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <returns>Task.</returns>
        public static Task BufferRequestBodyAsync(HttpContextBase ctx)
        {
            return BufferRequestBodyAsync(ctx, true);
        }

        /// <summary>
        /// As <see cref="BufferRequestBodyAsync(HttpContextBase)"/>, optionally reading a large declared body too.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <param name="streamLargeBodies">False to read every non-gRPC body in full whatever its size (management
        /// API and other infrastructure routes, which read the body themselves).</param>
        /// <returns>Task.</returns>
        public static async Task BufferRequestBodyAsync(HttpContextBase ctx, bool streamLargeBodies)
        {
            if (ctx?.Request == null) return;
            if (ctx.Request.Protocol != HttpProtocol.Http2 && ctx.Request.Protocol != HttpProtocol.Http3) return;
            if (IsGrpcRequest(ctx)) return;
            if (streamLargeBodies
                && Int64.TryParse(ctx.Request.Headers?.Get("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out long declared)
                && declared > Constants.BufferedBodyLimit)
            {
                // Left on the connection, to be relayed to the origin as it arrives; the web server holds the stream to
                // the declared length.
                ctx.Request.ContentLength = declared;
                return;
            }
            byte[] body = await ctx.Request.ReadBodyAsync(ctx.Token).ConfigureAwait(false);
            ctx.Request.ContentLength = body?.Length ?? 0;
        }

        /// <summary>
        /// Write the request's analytics record (ANALYTICS.md, What is recorded) from what was noted while it ran. With
        /// analytics off this is one volatile read; with it on, it allocates nothing once the series exists.
        /// </summary>
        // Count a named analytics counter of a request (ANALYTICS.md, Counters) with the request's listener.
        private void CountAnalytics(string name, RequestFacts facts, string endpoint, string origin = null, long delta = 1)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder recorder = _Analytics;
            if (recorder == null || !recorder.Enabled || delta == 0) return;
            recorder.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(name, facts?.ListenerId, endpoint, null, origin), delta);
        }

        private void CountCompression(RequestFacts facts, string endpoint, long bytesIn, long bytesOut)
        {
            CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.ResponsesCompressed, facts, endpoint);
            if (bytesIn > bytesOut) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.CompressionBytesSaved, facts, endpoint, null, bytesIn - bytesOut);
        }

        private void CountCacheResult(RequestFacts facts, string endpoint, string result)
        {
            string name = result switch
            {
                TelemetryLabels.CacheResult.Hit => Switchboard.Core.Analytics.AnalyticsCounterNames.CacheHits,
                TelemetryLabels.CacheResult.Miss => Switchboard.Core.Analytics.AnalyticsCounterNames.CacheMisses,
                TelemetryLabels.CacheResult.Stale => Switchboard.Core.Analytics.AnalyticsCounterNames.CacheStaleHits,
                TelemetryLabels.CacheResult.Revalidated => Switchboard.Core.Analytics.AnalyticsCounterNames.CacheRevalidations,
                _ => null
            };
            if (name != null) CountAnalytics(name, facts, endpoint);
        }

        // The analytics counter of a timeout phase: connect, response_headers (first byte), or idle.
        private static string TimeoutCounter(string phase)
        {
            return phase switch
            {
                "connect" => Switchboard.Core.Analytics.AnalyticsCounterNames.TimeoutsConnect,
                "idle" => Switchboard.Core.Analytics.AnalyticsCounterNames.TimeoutsIdle,
                "total" => Switchboard.Core.Analytics.AnalyticsCounterNames.TimeoutsTotal,
                _ => Switchboard.Core.Analytics.AnalyticsCounterNames.TimeoutsFirstByte
            };
        }

        // Whether a response headers timeout was the endpoint's overall TimeoutMs (TimeoutsTotal) rather than
        // Timeouts.ResponseHeadersTimeoutMs (TimeoutsFirstByte): TimeoutMs is set and is the smaller of the two.
        internal static bool IsEndpointTimeout(ApiEndpoint endpoint)
        {
            if (endpoint == null || endpoint.TimeoutMs <= 0) return false;
            int headers = endpoint.Timeouts.ResponseHeadersTimeoutMs;
            return headers <= 0 || endpoint.TimeoutMs <= headers;
        }

        // Affinity counters of a request's first selection (ANALYTICS.md, Counters). A request carrying a pin (a learned
        // entry, else a verified affinity cookie) that went to the pinned origin is a hit; one that went elsewhere is a
        // miss, counted against the pinned origin, and also a pin moved by a drain when that origin is draining (its
        // Affinity.DrainTimeoutMs has passed, or it would have been kept). Requests without a pin count nothing.
        private void CountAffinity(RequestFacts facts, ApiEndpoint endpoint, OriginServer selected, string learnedOrigin, string cookieOrigin)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder recorder = _Analytics;
            if (recorder == null || !recorder.Enabled) return;
            string pinned = !String.IsNullOrEmpty(learnedOrigin) ? learnedOrigin : cookieOrigin;
            if (String.IsNullOrEmpty(pinned)) return;
            if (selected != null
                && (String.Equals(selected.Identifier, learnedOrigin, StringComparison.Ordinal) || String.Equals(selected.Identifier, cookieOrigin, StringComparison.Ordinal)))
            {
                CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.AffinityHits, facts, endpoint.Identifier, OriginKey(selected));
                return;
            }

            OriginServer pinnedOrigin = FindRuntimeOrigin(pinned);
            string key = pinnedOrigin != null ? OriginKey(pinnedOrigin) : pinned;
            CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.AffinityMisses, facts, endpoint.Identifier, key);
            if (pinnedOrigin != null && pinnedOrigin.IsDraining)
                CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.AffinityPinsMovedByDrain, facts, endpoint.Identifier, key);
        }

        // The runtime origin (or DNS instance) with an identifier, or null. Only on the affinity miss path.
        private OriginServer FindRuntimeOrigin(string identifier)
        {
            List<OriginServer> origins = _Settings.Origins;
            if (origins == null || String.IsNullOrEmpty(identifier)) return null;
            try
            {
                foreach (OriginServer origin in origins)
                {
                    if (origin == null) continue;
                    if (String.Equals(origin.Identifier, identifier, StringComparison.Ordinal)) return origin;
                    foreach (OriginServer instance in origin.Instances)
                        if (instance != null && String.Equals(instance.Identifier, identifier, StringComparison.Ordinal)) return instance;
                }
            }
            catch (InvalidOperationException)
            {
                // The list changed under a reload; the miss is still counted against the identifier.
            }
            return null;
        }

        // An origin's analytics identifier: a DNS instance rolls up to its origin.
        private static string OriginKey(OriginServer origin)
        {
            return origin == null ? null : (origin.Parent?.Identifier ?? origin.Identifier);
        }

        private void RecordAnalytics(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint)
        {
            if (facts != null && facts.AnalyticsMarks.SseCell != null)
            {
                facts.AnalyticsMarks.SseCell.Close();
                facts.AnalyticsMarks.SseCell = null;
            }
            if (facts != null && facts.AnalyticsMarks.InFlightCell != null)
            {
                facts.AnalyticsMarks.InFlightCell.Close();
                facts.AnalyticsMarks.InFlightCell = null;
            }
            Switchboard.Core.Analytics.AnalyticsRecorder recorder = _Analytics;
            if (recorder == null || !recorder.Enabled || facts == null) return;
            try
            {
                if (recorder.PathFilter.IsExcluded(ctx.Request.Url?.RawWithoutQuery)) return;

                long end = Stopwatch.GetTimestamp();
                Switchboard.Core.Analytics.AnalyticsRequestMarks m = facts.AnalyticsMarks;
                long totalUs = Switchboard.Core.Analytics.AnalyticsRecorder.TicksToMicroseconds(end - m.StartTicks);
                long ttfbUs = Switchboard.Core.Analytics.AnalyticsRecorder.TicksToMicroseconds((m.FirstByteTicks != 0 ? m.FirstByteTicks : end) - m.StartTicks);
                long originUs = m.OriginSentTicks != 0 && m.OriginHeadersTicks >= m.OriginSentTicks
                    ? Switchboard.Core.Analytics.AnalyticsRecorder.TicksToMicroseconds(m.OriginHeadersTicks - m.OriginSentTicks)
                    : -1;

                Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum? special = m.Special;
                if (special == null && Switchboard.Core.Analytics.AnalyticsClassifier.IsGrpc(ctx.Request.ContentType))
                    special = Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.Grpc;
                bool upgraded = special == Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.WebSocket;
                long overheadUs = originUs >= 0 && !upgraded ? Math.Max(0, ttfbUs - originUs) : -1;

                Switchboard.Core.Models.Analytics.ClientHttpVersionEnum client = Switchboard.Core.Analytics.AnalyticsClassifier.ClientVersion(ctx.Request.ProtocolVersion);
                int status = ctx.Response.StatusCode;
                Switchboard.Core.Models.Analytics.ResponseSourceEnum noted = m.Source
                    ?? (m.Origin != null ? Switchboard.Core.Models.Analytics.ResponseSourceEnum.Origin : Switchboard.Core.Models.Analytics.ResponseSourceEnum.NoOrigin);
                bool fromOrigin = noted == Switchboard.Core.Models.Analytics.ResponseSourceEnum.Origin;
                // A response sent without CORS headers to a disallowed Origin is a CORS rejection, unless Switchboard
                // refused the request for another reason first (that source is kept).
                Switchboard.Core.Models.Analytics.ResponseSourceEnum source = ResolveResponseSource(m);

                Switchboard.Core.Analytics.AnalyticsSeriesKey key = new Switchboard.Core.Analytics.AnalyticsSeriesKey(
                    facts.ListenerId,
                    Switchboard.Core.Analytics.AnalyticsClassifier.Protocol(client, special),
                    client,
                    endpoint?.Identifier ?? Switchboard.Core.Analytics.AnalyticsSeriesKey.None,
                    null,
                    m.Origin ?? Switchboard.Core.Analytics.AnalyticsSeriesKey.None,
                    fromOrigin ? m.OriginProtocol : null,
                    Switchboard.Core.Analytics.AnalyticsClassifier.StatusClass(status),
                    status,
                    source,
                    null);

                long bytesIn = m.BytesIn >= 0 ? m.BytesIn : Math.Max(0, ctx.Request.ContentLength);
                long bytesOut = m.BytesOut >= 0 ? m.BytesOut : Math.Max(0, ctx.Response.ContentLength);
                recorder.Record(key, totalUs, ttfbUs, originUs, overheadUs, bytesIn, bytesOut, m.Concurrent);

                string endpointId = endpoint?.Identifier ?? Switchboard.Core.Analytics.AnalyticsSeriesKey.None;
                Switchboard.Core.Models.Analytics.StatusClassEnum statusClass = key.StatusClass;
                if (m.GrpcStatus >= 0)
                {
                    recorder.AddDimension(new Switchboard.Core.Analytics.AnalyticsCounterKey(
                        Switchboard.Core.Analytics.AnalyticsDimensionKinds.GrpcStatus, facts.ListenerId, endpointId, null, null, GrpcStatusName(m.GrpcStatus)),
                        Switchboard.Core.Analytics.AnalyticsClassifier.GrpcStatusClass(m.GrpcStatus));
                }
                if (status >= 100 && status < _StatusCodeValues.Length)
                {
                    recorder.AddDimension(new Switchboard.Core.Analytics.AnalyticsCounterKey(
                        Switchboard.Core.Analytics.AnalyticsDimensionKinds.StatusCode, facts.ListenerId, endpointId, null, null, _StatusCodeValues[status]), statusClass);
                }
                recorder.AddSketch(Switchboard.Core.Analytics.AnalyticsDimensionKinds.Host, facts.ListenerId, endpointId, facts.Host, statusClass);
                if (recorder.CaptureClients)
                {
                    recorder.AddSketch(Switchboard.Core.Analytics.AnalyticsDimensionKinds.ClientIp, facts.ListenerId, endpointId, AnalyticsClientIp(facts, endpoint), statusClass);
                    recorder.AddSketch(Switchboard.Core.Analytics.AnalyticsDimensionKinds.UserAgent, facts.ListenerId, endpointId, Switchboard.Core.Analytics.AnalyticsClassifier.UserAgentProduct(ctx.Request.Useragent), statusClass);
                    recorder.AddSketch(Switchboard.Core.Analytics.AnalyticsDimensionKinds.Credential, facts.ListenerId, endpointId, facts.Identity, statusClass);
                }

                long largeBody = recorder.LargeBodyThresholdBytes;
                if (bytesIn >= largeBody) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.LargeRequestBodies, facts, endpointId);
                if (bytesOut >= largeBody) CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.LargeResponseBodies, facts, endpointId);

                double totalMs = totalUs / 1000.0;
                if (recorder.IsSlow(totalMs))
                {
                    Switchboard.Core.Models.Analytics.SlowRequest slow = new Switchboard.Core.Models.Analytics.SlowRequest
                    {
                        InstanceId = _AnalyticsInstanceId ?? "",
                        CreatedUtc = DateTime.UtcNow.AddTicks(-(long)(totalUs * 10)),
                        ListenerId = facts.ListenerId ?? "",
                        Protocol = key.Protocol,
                        ClientHttpVersion = client,
                        EndpointIdentifier = endpoint?.Identifier,
                        OriginIdentifier = m.Origin,
                        OriginProtocol = fromOrigin ? m.OriginProtocol : null,
                        HttpMethod = ctx.Request.Method.ToString(),
                        Path = RedactorFor(facts, endpoint).RedactPath(ctx.Request.Url?.RawWithoutQuery),
                        StatusCode = status,
                        StatusClass = key.StatusClass,
                        Source = source,
                        GrpcStatus = m.GrpcStatus >= 0 ? GrpcStatusName(m.GrpcStatus) : null,
                        TtfbMs = ttfbUs / 1000.0,
                        OriginMs = originUs >= 0 ? originUs / 1000.0 : null,
                        TotalMs = totalMs,
                        BytesIn = bytesIn,
                        BytesOut = bytesOut,
                        ClientIp = AnalyticsClientIp(facts, endpoint),
                        RequestId = Guid.TryParse(facts.RequestId, out Guid requestId) ? requestId : null
                    };
                    recorder.AddSlowRequest(slow, DateTime.UtcNow);
                }
            }
            catch (Exception e)
            {
                // Analytics never fails a request.
                _Logging.Debug(_Header + "analytics record skipped: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Note an origin's response headers for the analytics record, and record the origin pool wait (the
        /// <c>MaxParallelRequests</c> wait plus the handler's connection queue time) and whether the request opened a
        /// new origin connection.
        /// </summary>
        private void NoteOriginResponse(RequestFacts facts, OriginServer origin, HttpResponseMessage resp, long sentTicks, long poolWaitTicks)
        {
            facts.AnalyticsMarks.OriginSentTicks = sentTicks;
            facts.AnalyticsMarks.OriginHeadersTicks = Stopwatch.GetTimestamp();
            string originId = origin.Parent?.Identifier ?? origin.Identifier;
            Switchboard.Core.Models.Analytics.ClientHttpVersionEnum version = Switchboard.Core.Analytics.AnalyticsClassifier.OriginVersion(resp.Version);
            facts.AnalyticsMarks.Origin = originId;
            facts.AnalyticsMarks.OriginProtocol = version;
            facts.AnalyticsMarks.Source = Switchboard.Core.Models.Analytics.ResponseSourceEnum.Origin;
            facts.AnalyticsMarks.Special = IsEventStream(resp.Content?.Headers.ContentType?.MediaType)
                ? Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.Sse
                : (Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum?)null;
            if (facts.AnalyticsMarks.Special == Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.Sse && facts.AnalyticsMarks.SseCell == null && _Analytics != null)
            {
                facts.AnalyticsMarks.SseCell = _Analytics.SseStreams.Cell(facts.ListenerId, facts.EndpointId);
                facts.AnalyticsMarks.SseCell.Open();
            }

            Switchboard.Core.Analytics.AnalyticsRecorder recorder = _Analytics;
            if (recorder == null || !recorder.Enabled) return;
            string versionName = version == Switchboard.Core.Models.Analytics.ClientHttpVersionEnum.Http3
                ? nameof(Switchboard.Core.Models.Analytics.ClientHttpVersionEnum.Http3)
                : version == Switchboard.Core.Models.Analytics.ClientHttpVersionEnum.Http2
                    ? nameof(Switchboard.Core.Models.Analytics.ClientHttpVersionEnum.Http2)
                    : nameof(Switchboard.Core.Models.Analytics.ClientHttpVersionEnum.Http11);
            recorder.RecordSetup(
                new Switchboard.Core.Analytics.AnalyticsSetupKey(Switchboard.Core.Models.Analytics.LatencyKindEnum.OriginPoolWait, null, null, originId, versionName, null, null),
                Switchboard.Core.Analytics.AnalyticsRecorder.TicksToMicroseconds(poolWaitTicks) + facts.AnalyticsMarks.OriginQueueMicros);
            if (version == Switchboard.Core.Models.Analytics.ClientHttpVersionEnum.Http3)
            {
                // QUIC connections open without a ConnectCallback, so their setup cannot be measured.
                recorder.RecordSetupUnmeasured(new Switchboard.Core.Analytics.AnalyticsSetupKey(Switchboard.Core.Models.Analytics.LatencyKindEnum.OriginConnect, null, null, originId, null, null, null));
                return;
            }
            bool opened = _HttpClients.Observer(origin).ClaimNew();
            recorder.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(
                opened ? Switchboard.Core.Analytics.AnalyticsCounterNames.OriginConnectionsNew : Switchboard.Core.Analytics.AnalyticsCounterNames.OriginConnectionsReused,
                null,
                null,
                null,
                originId));
        }

        /// <summary>
        /// The grpc-status of an origin response, from its trailers or, for a Trailers-Only response, its headers.
        /// </summary>
        /// <returns>Status, or -1 when there is none.</returns>
        private static int ReadGrpcStatus(HttpResponseMessage resp)
        {
            if (resp == null) return -1;
            IEnumerable<string> values;
            if ((resp.TrailingHeaders != null && resp.TrailingHeaders.TryGetValues("grpc-status", out values))
                || resp.Headers.TryGetValues("grpc-status", out values))
            {
                foreach (string value in values)
                {
                    if (Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int status)) return status;
                }
            }
            return -1;
        }

        private static string[] BuildStatusCodeValues()
        {
            string[] values = new string[600];
            for (int i = 100; i < values.Length; i++) values[i] = i.ToString(CultureInfo.InvariantCulture);
            return values;
        }

        // The gRPC status names (ANALYTICS.md, groupBy=grpcStatus), indexed by code.
        private static string[] BuildGrpcStatusValues()
        {
            return new string[]
            {
                "OK", "CANCELLED", "UNKNOWN", "INVALID_ARGUMENT", "DEADLINE_EXCEEDED", "NOT_FOUND", "ALREADY_EXISTS",
                "PERMISSION_DENIED", "RESOURCE_EXHAUSTED", "FAILED_PRECONDITION", "ABORTED", "OUT_OF_RANGE", "UNIMPLEMENTED",
                "INTERNAL", "UNAVAILABLE", "DATA_LOSS", "UNAUTHENTICATED"
            };
        }

        /// <summary>
        /// The name of a gRPC status code (<c>OK</c> ... <c>UNAUTHENTICATED</c>), or the number as text for a code past
        /// the known ones.
        /// </summary>
        /// <param name="code">Status code, 0 or more.</param>
        /// <returns>Name.</returns>
        internal static string GrpcStatusName(int code)
        {
            return code >= 0 && code < _GrpcStatusValues.Length ? _GrpcStatusValues[code] : code.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Copy an origin's response trailers (gRPC's grpc-status and grpc-message among them) to the client
        /// response. The web server sends them after the body when the client protocol allows trailers (HTTP/2,
        /// HTTP/3). Only valid once the origin body has been read to the end.
        /// </summary>
        private static void RelayTrailers(HttpResponseMessage resp, HttpContextBase ctx)
        {
            if (resp?.TrailingHeaders == null) return;
            foreach (KeyValuePair<string, HeaderStringValues> trailer in resp.TrailingHeaders.NonValidated)
            {
                foreach (string value in trailer.Value) ctx.Response.Trailers.Add(trailer.Key, value);
            }
        }

        private static bool IsEventStream(string contentType)
        {
            if (String.IsNullOrEmpty(contentType)) return false;
            int semi = contentType.IndexOf(';');
            string media = (semi < 0 ? contentType : contentType.Substring(0, semi)).Trim();
            return media.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsIdempotentMethod(WatsonWebserver.Core.HttpMethod method)
        {
            switch (method)
            {
                case WatsonWebserver.Core.HttpMethod.GET:
                case WatsonWebserver.Core.HttpMethod.HEAD:
                case WatsonWebserver.Core.HttpMethod.OPTIONS:
                case WatsonWebserver.Core.HttpMethod.PUT:
                case WatsonWebserver.Core.HttpMethod.DELETE:
                case WatsonWebserver.Core.HttpMethod.TRACE:
                    return true;
                default:
                    return false;
            }
        }

        // Record a proxied-request outcome onto the origin for passive health checking and latency-aware
        // load balancing. A null response or a 5xx status is a failure; enough consecutive failures ejects
        // the origin from routing for its ejection window. Successful latencies feed the EWMA.
        private void RecordHttp3Downgrade(OriginServer origin)
        {
            SwitchboardTelemetry.RecordOriginHttp3Downgrade(origin.Identifier);
            _Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.Http3Downgrades, null, null, null, OriginKey(origin)));
            long now = DateTime.UtcNow.Ticks;
            long last = _Http3DowngradeWarningTicks.GetOrAdd(origin.Identifier, 0);
            if (now - last < TimeSpan.TicksPerHour) return;
            if (!_Http3DowngradeWarningTicks.TryUpdate(origin.Identifier, now, last)) return;
            _Logging.Warn(_Header + "origin " + origin.Identifier + " uses HTTP/3, but requests whose Host names another server than "
                + OriginTls.ServerName(origin) + " (PreserveHost or a Host header rule) are sent over HTTP/2"
                + (origin.Connection.ProtocolFallback ? " or HTTP/1.1" : "")
                + ", so that TLS keeps the origin's own name (.NET takes the QUIC server name from the Host header);"
                + " counted in switchboard_origin_http3_downgrades_total, warned at most once an hour per origin");
        }

        /// <summary>
        /// Count a request the origin answered with a lower HTTP version than was asked for (the version policy let
        /// ALPN or the handler fall back, for example HTTP/2 to HTTP/1.1 or HTTP/3 to HTTP/2).
        /// </summary>
        private void CountProtocolFallback(OriginServer origin, Version requested, Version negotiated)
        {
            if (!IsProtocolFallback(requested, negotiated)) return;
            _Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.ProtocolFallbacks, null, null, null, OriginKey(origin)));
        }

        /// <summary>
        /// Whether a response's HTTP version is lower than the version requested (a protocol fallback). HTTP/1.0 and
        /// HTTP/1.1 count as the same version.
        /// </summary>
        /// <param name="requested">Version asked for; null is never a fallback.</param>
        /// <param name="negotiated">Version of the response; null is never a fallback.</param>
        /// <returns>True when the major version is lower.</returns>
        internal static bool IsProtocolFallback(Version requested, Version negotiated)
        {
            if (requested == null || negotiated == null) return false;
            return negotiated.Major < requested.Major;
        }

        private void RecordProxyOutcome(OriginServer origin, string endpointId, string listenerId, int statusCode, bool hadResponse, double latencyMs, string protocol = "1.1")
        {
            bool failure = !hadResponse || statusCode >= 500;
            bool ejectedNow = false;
            bool backedOff = false;
            int ejectionMs = 0;
            DateTime now = DateTime.UtcNow;

            if (!failure)
            {
                lock (origin.Lock)
                {
                    if (!origin.HasLatencySample)
                    {
                        origin.EwmaLatencyMs = latencyMs;
                        origin.HasLatencySample = true;
                    }
                    else
                    {
                        origin.EwmaLatencyMs = (_EwmaSmoothingFactor * latencyMs) + ((1.0 - _EwmaSmoothingFactor) * origin.EwmaLatencyMs);
                    }
                }
            }

            // Passive ejection belongs to the state owner: the HealthFrom source, or the origin itself. A follower's
            // failures count against its source, and ejecting the source takes every follower out of rotation.
            OriginServer owner = origin.StateOwner;
            // An origin ejected again within EjectionBackoffWindowMs of returning is ejected for longer (PassiveEjection).
            lock (owner.Lock)
            {
                ejectedNow = PassiveEjection.RecordOutcome(owner, failure, now, out ejectionMs, out backedOff);
            }

            if (ejectedNow)
            {
                _Logging.Warn(_Header + "origin " + owner.Identifier + " ejected from routing for " + ejectionMs + "ms after " + owner.MaxFailures + " consecutive failures"
                    + (backedOff ? " (backoff: ejected again within " + owner.EjectionBackoffWindowMs + "ms of returning)" : "")
                    + (ReferenceEquals(owner, origin) ? "" : " (last failure on follower " + origin.Identifier + ")"));
            }

            // Emit telemetry outside the origin lock. When there was no response (null), the origin request
            // still counts, tagged with code 0.
            SwitchboardTelemetry.RecordOriginRequest(origin.Identifier, statusCode, hadResponse ? protocol : "unknown");
            SwitchboardTelemetry.RecordDuration(endpointId, origin.Identifier, latencyMs / 1000.0, SwitchboardTelemetry.ListenerLabel(listenerId));
            if (ejectedNow)
            {
                SwitchboardTelemetry.RecordEjection(owner.Identifier);
                _Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.Ejections, null, null, null, OriginKey(owner)));
            }
            if (backedOff)
            {
                SwitchboardTelemetry.RecordEjectionBackoff(owner.Identifier);
                _Analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.BackoffDoublings, null, null, null, OriginKey(owner)));
            }
        }

        // Start a gateway span, continuing the client's trace when an inbound W3C traceparent is present.
        // Returns null when no tracing provider is listening, in which case the caller records nothing.
        private static Activity StartGatewayActivity(HttpContextBase ctx, string name, string listenerId)
        {
            if (!SwitchboardTelemetry.ActivitySource.HasListeners()) return null;
            Activity activity = StartGatewayActivity(ctx, name);
            if (activity != null && !String.IsNullOrEmpty(listenerId)) activity.SetTag(SwitchboardTelemetry.ListenerIdAttribute, listenerId);
            return activity;
        }

        private static Activity StartGatewayActivity(HttpContextBase ctx, string name)
        {
            if (!SwitchboardTelemetry.ActivitySource.HasListeners()) return null;

            ActivityContext parentContext = default;
            string traceparent = ctx?.Request?.Headers?.Get("traceparent");
            if (!String.IsNullOrEmpty(traceparent))
            {
                string tracestate = ctx.Request.Headers.Get("tracestate");
                if (ActivityContext.TryParse(traceparent, tracestate, out ActivityContext parsed))
                    parentContext = parsed;
            }

            return SwitchboardTelemetry.ActivitySource.StartActivity(name, ActivityKind.Server, parentContext);
        }

        // Start the per-proxy-attempt span with the routing and policy context that explains the attempt.
        private static Activity StartProxyActivity(
            HttpContextBase ctx,
            string listenerId,
            ApiEndpoint endpoint,
            string originId,
            string method,
            AuthContext authResult,
            int attempt,
            PinningRule pinningRule)
        {
            Activity activity = StartGatewayActivity(ctx, "proxy " + endpoint.Identifier, listenerId);

            if (activity != null)
            {
                activity.SetTag("switchboard.endpoint", endpoint.Identifier);
                activity.SetTag("switchboard.origin", originId);
                SwitchboardTelemetry.TagOriginLabels(activity, originId);
                activity.SetTag("http.request.method", method);
                activity.SetTag("http.route", endpoint.Identifier);
                activity.SetTag("switchboard.attempt", attempt + 1);
                activity.SetTag("switchboard.retry_count", attempt);
                if (!String.IsNullOrEmpty(authResult?.Method)) activity.SetTag("switchboard.auth.scheme", authResult.Method);
                if (pinningRule != null) activity.SetTag("switchboard.pinning.rule", pinningRule.Name ?? pinningRule.Origin);
                if (endpoint.RateLimit.Enabled) activity.SetTag("switchboard.ratelimit.key_source", endpoint.RateLimit.KeySource.ToString());
            }

            return activity;
        }

        // Record per-selection telemetry: the load-balancer selection, pinning, sticky (rendezvous) selection,
        // retries, and (on the first attempt) the affinity-cookie outcome.
        private static void RecordSelectionTelemetry(ApiEndpoint endpoint, OriginServer origin, OriginSelection selection, int attempt, bool cookieEnabled, string cookieResult)
        {
            SwitchboardTelemetry.RecordSelection(endpoint.Identifier, origin.Identifier);
            if (selection.Reason == SelectionReasonEnum.Pinned) SwitchboardTelemetry.RecordPinned(endpoint.Identifier, origin.Identifier);
            else if (selection.Reason == SelectionReasonEnum.Sticky) SwitchboardTelemetry.RecordRendezvousSelection(endpoint.Identifier);
            if (attempt > 0) SwitchboardTelemetry.RecordRetry(endpoint.Identifier);

            if (cookieEnabled && attempt == 0)
            {
                string result = cookieResult
                    ?? (selection.Reason == SelectionReasonEnum.Cookie ? TelemetryLabels.AffinityResult.Hit : TelemetryLabels.AffinityResult.Stale);
                SwitchboardTelemetry.RecordAffinityCookie(endpoint.Identifier, result);
            }
        }

        // The management port as text when an unmatched path is one the management listener serves (its base path, the
        // OpenAPI document, Swagger UI) and the management API is on; null otherwise.
        private string ManagementPortFor(string path)
        {
            ManagementSettings management = _Settings.Management;
            if (management == null || !management.Enable || String.IsNullOrEmpty(path)) return null;

            string basePath = management.BasePath;
            bool managementPath = path.StartsWith(basePath, StringComparison.OrdinalIgnoreCase)
                || String.Equals(path, basePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                || String.Equals(path, "/openapi.json", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase);
            return managementPath ? management.Port.ToString(CultureInfo.InvariantCulture) : null;
        }

        // Work out why no endpoint matched, for the bounded no-match reason. Runs only on the miss path.
        // FindEndpoint already tried every host/condition tier, so a path-matching endpoint whose host matches
        // must have been excluded by its match conditions.
        private string DiagnoseNoMatch(string method, string path, RequestFacts facts)
        {
            bool pathMatched = false;
            bool hostMatched = false;
            List<ApiEndpoint> endpoints = _Settings.Endpoints;
            if (endpoints != null)
            {
                ApiEndpoint[] single = new ApiEndpoint[1];
                foreach (ApiEndpoint ep in endpoints)
                {
                    if (ep == null) continue;
                    if (!ep.ServesListener(facts?.ListenerId)) continue;
                    single[0] = ep;
                    if (RouteMatcher.FindEndpoint(single, method, path) == null) continue;
                    pathMatched = true;
                    if (HostMatcher.Score(ep.Hosts, facts?.Host) != HostMatcher.NoMatch) hostMatched = true;
                }
            }

            if (!pathMatched) return TelemetryLabels.NoMatchReason.Path;
            return hostMatched ? TelemetryLabels.NoMatchReason.Predicate : TelemetryLabels.NoMatchReason.Host;
        }

        private static bool HasForwardingHeaders(NameValueCollection headers)
        {
            if (headers == null || headers.Count == 0) return false;
            return headers.Get("x-forwarded-for") != null
                || headers.Get("x-forwarded-proto") != null
                || headers.Get("x-forwarded-host") != null
                || headers.Get("x-forwarded-port") != null
                || headers.Get("forwarded") != null;
        }

        private System.Net.Http.HttpMethod ConvertHttpMethod(WatsonWebserver.Core.HttpMethod method)
        {
            switch (method)
            {
                case HttpMethod.CONNECT:
                    return System.Net.Http.HttpMethod.Connect;
                case HttpMethod.DELETE:
                    return System.Net.Http.HttpMethod.Delete;
                case HttpMethod.GET:
                    return System.Net.Http.HttpMethod.Get;
                case HttpMethod.HEAD:
                    return System.Net.Http.HttpMethod.Head;
                case HttpMethod.OPTIONS:
                    return System.Net.Http.HttpMethod.Options;
                case HttpMethod.PATCH:
                    return System.Net.Http.HttpMethod.Patch;
                case HttpMethod.POST:
                    return System.Net.Http.HttpMethod.Post;
                case HttpMethod.PUT:
                    return System.Net.Http.HttpMethod.Put;
                case HttpMethod.TRACE:
                    return System.Net.Http.HttpMethod.Trace;
                default:
                    throw new ArgumentException("Unknown HTTP method " + method.ToString());
            }
        }

        private async Task<ProxyOutcome> ProxyRequest(
            Guid requestGuid,
            HttpContextBase ctx,
            MatchingApiEndpoint endpoint,
            OriginServer origin,
            AuthContext authResult,
            RequestFacts facts,
            ProxyAttemptState state,
            RequestCaptureContext captureContext = null,
            bool isLastAttempt = true,
            int attempt = 0,
            PinningRule pinningRule = null)
        {
            _Logging.Debug(_Header + "proxying request to " + origin.Identifier + " for endpoint " + endpoint.Endpoint.Identifier + " for request " + requestGuid.ToString());

            ApiEndpoint ep = endpoint.Endpoint;
            HttpResponseMessage resp = null;
            // SB-5: the hook buffer reservation of a response body read for a Buffered transform, released with the attempt.
            HookBufferLease responseLease = null;
            bool responseStarted = false;
            bool enteredSemaphore = false;
            bool streamed = false;
            long relayedBytes = -1;
            string url = null;
            // The client's token is cancelled by the web server when the client disconnects (HTTP/1.1, checked every
            // 50 ms) or resets its stream (HTTP/2, HTTP/3). Every wait on the origin is linked to it, so a client that
            // goes away cancels the origin request instead of leaving it running to the end.
            // A background refresh (stale-while-revalidate) runs after the client was answered, so the client leaving
            // does not cancel it.
            bool refreshOnly = state.Cache != null && state.Cache.RefreshOnly;
            CancellationToken clientToken = refreshOnly ? CancellationToken.None : ClientToken(ctx);
            // E5: the response transform the decision asked for; a cache refresh never runs one (and a request with one
            // bypasses the cache, so it never refreshes).
            ResponseTransformPlan transformPlan = refreshOnly ? null : facts?.ResponseTransform;
            bool clientDisconnected = false;
            object timerLock = new object();
            bool headersArrived = false;
            CancellationTokenSource headersCts = CancellationTokenSource.CreateLinkedTokenSource(clientToken);
            CancellationTokenSource idleCts = ep.Timeouts.IdleTimeoutMs > 0 ? CancellationTokenSource.CreateLinkedTokenSource(clientToken) : null;

            using (Activity activity = StartProxyActivity(ctx, facts?.ListenerId, ep, origin.Identifier, ctx.Request.Method.ToString(), authResult, attempt, pinningRule))
            using (Timestamp ts = new Timestamp())
            {
                try
                {
                    #region Rewrite-URL

                    // 7.4.0: a response rule's forward may send its own path (Forward.Path).
                    url = origin.UrlPrefix + (state.Forwarded && state.ForwardPathAndQuery != null ? state.ForwardPathAndQuery : BuildOriginPathAndQuery(ctx, ep, facts));
                    if (facts != null && !refreshOnly)
                    {
                        // Noted for the completion summary (E6): references and a struct, nothing allocated.
                        facts.OriginTarget = url;
                        if (activity != null) facts.AnalyticsMarks.TraceId = activity.TraceId;
                    }

                    if (origin.LogRequest)
                    {
                        _Logging.Debug(
                            _Header
                            + "origin " + origin.Identifier + " request: " + ctx.Request.Method.ToString() + " " + RedactorFor(facts, ep).RedactUrl(url, ep)
                            + " endpoint " + ep.Identifier
                            + " request " + requestGuid.ToString()
                            + " client " + LogClientIp(facts, ep)
                            + " attempt " + (attempt + 1)
                            + (IsStreamedRequestBody(ctx) ? " (streamed body)" : " (" + Math.Max(0, ctx.Request.ContentLength) + " bytes)"));
                    }

                    #endregion

                    #region Enter-Semaphore

                    long poolWaitStart = Stopwatch.GetTimestamp();
                    await origin.Semaphore.WaitAsync(clientToken).ConfigureAwait(false);
                    long poolWaitTicks = Stopwatch.GetTimestamp() - poolWaitStart;
                    enteredSemaphore = true;
                    Interlocked.Increment(ref origin.ActiveRequests);
                    Interlocked.Decrement(ref origin.PendingRequests);

                    #endregion

                    #region Build-Request-and-Send

                    HttpClient client = _HttpClients.Get(origin, ep.Timeouts.ConnectTimeoutMs);
                    int headersTimeout = ep.Timeouts.EffectiveResponseHeadersTimeoutMs(ep.TimeoutMs);
                    if (headersTimeout > 0) headersCts.CancelAfter(headersTimeout);
                    CancellationToken sendToken = headersCts.Token;

                    // The origin is called with HttpClient directly (not RestWrapper) so the HTTP version can be
                    // chosen per origin and the response body can be relayed byte for byte as it arrives.
                    Uri originUri = OriginUri(url, ep);
                    (Version requestVersion, HttpVersionPolicy versionPolicy) = OriginProtocolSelector.Select(
                        origin.Connection,
                        String.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase),
                        ctx.Request.ProtocolVersion);

                    using (HttpRequestMessage req = new HttpRequestMessage(ConvertHttpMethod(ctx.Request.Method), originUri))
                    {
                        req.Version = requestVersion;
                        req.VersionPolicy = versionPolicy;

                        #region Request-Body

                        ClientBodyContent streamedBody = null;
                        bool grpcRequest = IsGrpcRequest(ctx);
                        // 7.6.1: lets the origin connection stop a body the origin answered without reading. A gRPC call may go
                        // on sending after its response starts.
                        OriginUpload upload = null;
                        // E4: a body the decision hook replaced (only ever a buffered one) is sent from memory on every
                        // attempt, with its own Content-Length.
                        byte[] replacementBody = facts?.Decision?.ReplacementBody;
                        // SB-12: the decision's request body filter, if it asked for one.
                        RequestBodyFilterPlan bodyFilter = facts?.RequestBodyFilter;
                        if (replacementBody != null)
                        {
                            req.Content = new BufferedBodyContent(replacementBody);
                        }
                        else if (state.FilteredRequestBody != null)
                        {
                            // SB-12: a body in memory was filtered before any origin was contacted; its output is sent on
                            // every attempt, with its own Content-Length.
                            req.Content = new BufferedBodyContent(state.FilteredRequestBody);
                        }
                        else if (grpcRequest)
                        {
                            // gRPC bodies are never buffered (see BufferRequestBodyAsync): messages go to the origin
                            // as the client sends them, which client-streaming and bidirectional calls need.
                            streamedBody = new ClientBodyContent(async token =>
                            {
                                Chunk chunk = await ctx.Request.ReadChunk(token).ConfigureAwait(false);
                                return (chunk?.Data, chunk == null || chunk.IsFinal);
                            }, ep.MaxRequestBodySize);
                            req.Content = streamedBody;
                        }
                        else if (state.HookRequestBody != null)
                        {
                            // SB-5: a body without a length that the decision hook read in full is sent from memory, with a
                            // Content-Length, on every attempt.
                            req.Content = new BufferedBodyContent(state.DecodedRequestBody ?? state.HookRequestBody);
                        }
                        else if (ctx.Request.ChunkedTransfer || IsStreamedRequestBody(ctx))
                        {
                            // A chunked upload, or a body whose declared Content-Length is over the buffered limit, is
                            // relayed to the origin as it arrives, each read limited by the idle timeout. A body
                            // something already read in full (an authentication callback, for example) is sent from
                            // memory as one chunk.
                            Func<CancellationToken, Task<(byte[] Data, bool IsFinal)>> readChunk;
                            long knownLength = -1;
                            if (!IsStreamedRequestBody(ctx))
                            {
                                byte[] buffered = null;
                                if (TryExtractChunkedPayload(ctx.Request.DataAsBytes, out byte[] normalizedPayload)) buffered = normalizedPayload;
                                else if (ctx.Request.DataAsBytes != null && ctx.Request.DataAsBytes.Length > 0) buffered = ctx.Request.DataAsBytes;
                                buffered ??= Array.Empty<byte>();
                                _Logging.Debug(_Header + "forwarding buffered request body: " + buffered.Length + " bytes");
                                readChunk = _ => Task.FromResult<(byte[], bool)>((buffered, true));
                            }
                            else if (ctx.Request.ChunkedTransfer)
                            {
                                readChunk = WithIdleTimeout(async token =>
                                {
                                    Chunk chunk = await ctx.Request.ReadChunk(token).ConfigureAwait(false);
                                    return (chunk?.Data, chunk == null || chunk.IsFinal);
                                }, ep.Timeouts.IdleTimeoutMs);
                                // SB-5: the bytes the decision hook read of a body it did not get in full go first, byte for
                                // byte. Built per attempt; an attempt that sent any of the body is never retried.
                                if (state.HookRequestPrefix != null) readChunk = PrefixedChunkReader(state.HookRequestPrefix, readChunk);
                            }
                            else
                            {
                                readChunk = DeclaredLengthReader(ctx.Request.Data, ctx.Request.ContentLength, ep.Timeouts.IdleTimeoutMs);
                                knownLength = ctx.Request.ContentLength;
                                _Logging.Debug(_Header + "streaming request body of " + knownLength + " bytes to origin " + origin.Identifier);
                            }

                            // A compressed body (Compression.DecompressRequests) is decoded as it is forwarded, and
                            // the size limit applies to the decoded bytes, whose length is not known.
                            if (state.RequestCodings != null)
                                streamedBody = new ClientBodyContent(RequestDecompressor.Streamed(readChunk, state.RequestCodings), DecompressedBodyLimit(ep));
                            else
                                streamedBody = new ClientBodyContent(readChunk, ep.MaxRequestBodySize, bodyFilter != null && bodyFilter.Mode == GatewayRequestBodyFilterModeEnum.Transform ? -1 : knownLength);

                            // SB-12: the body goes through the filter as it is forwarded; Inspect keeps the client's length,
                            // Transform sends it without one. The filter itself is created when the body is first read.
                            if (bodyFilter != null)
                                streamedBody.Filter = StartRequestBodyFilterRun(ctx, facts, ep, bodyFilter, false, state.RequestCodings != null ? -1 : knownLength);
                            req.Content = streamedBody;
                        }
                        else if (state.DecodedRequestBody != null)
                        {
                            if (state.DecodedRequestBody.Length > 0) req.Content = new BufferedBodyContent(state.DecodedRequestBody);
                        }
                        else if (ctx.Request.DataAsBytes != null && ctx.Request.DataAsBytes.Length > 0)
                        {
                            req.Content = new BufferedBodyContent(ctx.Request.DataAsBytes);
                        }
                        state.RequestBody = streamedBody;
                        if (req.Content != null && !grpcRequest)
                        {
                            upload = new OriginUpload(streamedBody != null);
                            if (streamedBody != null) streamedBody.Upload = upload;
                            else if (req.Content is BufferedBodyContent buffered) buffered.Upload = upload;
                        }

                        // A streamed upload is limited by the idle timeout, not by the response headers timer, which
                        // would otherwise cap how long a large upload may take: the timer covers connecting, stops
                        // while the client's body is relayed, and starts again once the whole body was sent. gRPC
                        // calls keep the timer as before (their bodies may never end before the response starts).
                        if (streamedBody != null && !grpcRequest && headersTimeout > 0)
                        {
                            streamedBody.OnStarted = () =>
                            {
                                lock (timerLock)
                                {
                                    if (!headersArrived) TryCancelAfter(headersCts, Timeout.Infinite);
                                }
                            };
                            streamedBody.OnCompleted = () =>
                            {
                                lock (timerLock)
                                {
                                    if (!headersArrived) TryCancelAfter(headersCts, headersTimeout);
                                }
                            };
                        }

                        if (req.Content != null)
                        {
                            string requestContentType = !String.IsNullOrEmpty(ctx.Request.ContentType) ? ctx.Request.ContentType : Constants.BinaryContentType;
                            if (replacementBody != null && facts.Decision.ReplacementContentType != null) requestContentType = facts.Decision.ReplacementContentType;
                            req.Content.Headers.TryAddWithoutValidation("Content-Type", requestContentType);
                        }

                        #endregion

                        #region Request-Headers

                        NameValueCollection outgoing = BuildOutgoingHeaders(ctx, ep, facts, authResult, requestGuid);
                        // E5.3: a transform that reads the body asks the origin for an uncompressed one; the endpoint's
                        // compression policy applies after the transform. gRPC ignores response transforms (D5).
                        if (transformPlan != null && transformPlan.WantsIdentity && !grpcRequest) outgoing.Set("Accept-Encoding", "identity");
                        string hostOverride = OriginHostOverride(ctx, ep, outgoing);
                        if (state.Cache != null && !state.Cache.Bypass) ApplyCacheConditionals(outgoing, state.Cache);

                        // 7.2.2 SB-10: a request with no body can still carry content headers that mean something to
                        // the origin (the new content type of an object whose metadata is replaced, for example). An
                        // empty body carries them; without one the transport would drop them. TRACE never has content.
                        if (req.Content == null
                            && ctx.Request.Method != HttpMethod.TRACE
                            && HasForwardableContentHeader(ctx, outgoing, state))
                        {
                            req.Content = new ByteArrayContent(Array.Empty<byte>());
                            if (!String.IsNullOrEmpty(ctx.Request.ContentType))
                                req.Content.Headers.TryAddWithoutValidation("Content-Type", ctx.Request.ContentType);
                        }

                        foreach (string key in outgoing.AllKeys)
                        {
                            if (String.IsNullOrEmpty(key)) continue;
                            string val = outgoing.Get(key);
                            if (String.IsNullOrEmpty(val)) continue;

                            // The same rules RestWrapper applied: the transport owns Connection and Content-Length,
                            // Content-Type comes from the request body, other content headers go on the body (and are
                            // dropped when there is none), and everything else, Authorization included, is sent as is.
                            if (key.Equals("connection", StringComparison.OrdinalIgnoreCase)
                                || key.Equals("close", StringComparison.OrdinalIgnoreCase)
                                || key.Equals("content-length", StringComparison.OrdinalIgnoreCase)
                                || key.Equals("content-type", StringComparison.OrdinalIgnoreCase))
                                continue;

                            // A decoded body is sent without the client's Content-Encoding.
                            if (state.RequestCodings != null && key.Equals("content-encoding", StringComparison.OrdinalIgnoreCase))
                                continue;

                            if (key.StartsWith("content-", StringComparison.OrdinalIgnoreCase))
                            {
                                req.Content?.Headers.TryAddWithoutValidation(key, val);
                                continue;
                            }

                            if (!req.Headers.TryAddWithoutValidation(key, val))
                                _Logging.Debug(_Header + "unable to forward request header " + key);
                        }

                        // TE is hop-by-hop and is not forwarded, but a client that accepts trailers (every gRPC client
                        // sends "TE: trailers") gets them relayed, so the gateway asks the origin for trailers itself.
                        // gRPC servers require it.
                        string clientTe = ctx.Request.Headers?.Get("TE");
                        if (clientTe != null && clientTe.IndexOf("trailers", StringComparison.OrdinalIgnoreCase) >= 0)
                            req.Headers.TryAddWithoutValidation("TE", "trailers");

                        if (hostOverride == null)
                        {
                            // The handler takes the TLS server name from the Host header, so a configured server name is
                            // sent as both.
                            string tlsHost = OriginTls.HostHeader(origin);
                            if (tlsHost != null) req.Headers.Host = tlsHost;
                        }
                        else
                        {
                            req.Headers.TryAddWithoutValidation("Host", hostOverride);
                            if (String.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                                && !OriginTls.HostNamesServer(origin, hostOverride))
                            {
                                // The handler would take SNI and the certificate check from this Host, so the TLS
                                // connection is made by OriginHttpClientCache.GetOwnTls with the origin's own server
                                // name and handed to the handler, which keeps the https URI (HTTP/2 sends :scheme
                                // https). HTTP/2 and the HTTP/1.1 fallback are negotiated with ALPN on that
                                // connection. HTTP/3 cannot be sent this way: the handler makes QUIC connections
                                // itself, with no callback, and takes their server name (and :authority) from the
                                // Host header, so it becomes HTTP/2. A Host that names the origin's own server needs
                                // none of this and stays on the default pool, HTTP/3 included.
                                client = _HttpClients.GetOwnTls(origin, ep.Timeouts.ConnectTimeoutMs);
                                if (OriginProtocolSelector.FitOwnTls(req)) RecordHttp3Downgrade(origin);
                                requestVersion = req.Version;
                                versionPolicy = req.VersionPolicy;
                            }
                        }

                        #endregion

                        #region Log-Request-Body

                        if (ep.LogRequestBody || origin.LogRequestBody)
                        {
                            if (IsStreamedRequestBody(ctx))
                            {
                                _Logging.Debug(_Header + "request body logging skipped for streamed request body");
                            }
                            else if (replacementBody != null)
                            {
                                // Hook output is never logged (plan D8).
                                _Logging.Debug(_Header + "request body replaced by the decision hook (" + replacementBody.Length + " bytes)");
                            }
                            else if (ctx.Request.DataAsBytes != null)
                            {
                                _Logging.Debug(
                                    _Header
                                    + "request body (" + ctx.Request.DataAsBytes.Length + " bytes): "
                                    + Environment.NewLine
                                    + Encoding.UTF8.GetString(ctx.Request.DataAsBytes));
                            }

                            _Logging.Debug(_Header + "using content-type: " + req.Content?.Headers.ContentType);
                        }

                        #endregion

                        #region Send-Request

                        _Logging.Debug(_Header + "request transfer encoding: " + ctx.Request.Headers.Get("Transfer-Encoding") + ", chunked: " + ctx.Request.ChunkedTransfer + ", origin version " + requestVersion + " (" + versionPolicy + ")");

                        long originSentTicks = Stopwatch.GetTimestamp();
                        // Name the request for the handler's queue time (OriginQueueTimeListener), added to the pool wait.
                        bool timeQueue = facts != null && !refreshOnly && _Analytics != null && _Analytics.Enabled;
                        if (timeQueue)
                        {
                            facts.AnalyticsMarks.OriginQueueMicros = 0;
                            Switchboard.Core.Analytics.OriginQueueTimeListener.Request.Value = facts;
                        }
                        try
                        {
                            try
                            {
                                OriginUpload.Current.Value = upload;
                                resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, sendToken).ConfigureAwait(false);
                            }
                            finally
                            {
                                OriginUpload.Current.Value = null;
                                if (timeQueue) Switchboard.Core.Analytics.OriginQueueTimeListener.Request.Value = null;
                            }
                            lock (timerLock) headersArrived = true;
                            if (upload != null && upload.Stopped)
                                _Logging.Debug(_Header + "origin " + origin.Identifier + " answered " + (int)resp.StatusCode + " before the request body was sent; the rest is not sent, request " + requestGuid.ToString());
                            if (facts != null && !refreshOnly) NoteOriginResponse(facts, origin, resp, originSentTicks, poolWaitTicks);
                            CountProtocolFallback(origin, requestVersion, resp.Version);
                        }
                        catch (Exception sendError) when (streamedBody == null || !streamedBody.Started)
                        {
                            // Nothing of the request reached the origin when the connection itself could not be made.
                            state.RequestNotSent = IsNotSentFailure(sendError, headersCts);
                            throw;
                        }

                        #endregion

                        #region Process-Response

                        string originProtocol = OriginProtocolSelector.Label(resp.Version);
                        int statusCode = (int)resp.StatusCode;
                        string originContentType = resp.Content?.Headers.ContentType != null
                            ? JoinRaw(resp.Content.Headers.NonValidated, "Content-Type")
                            : null;
                        bool isHead = ctx.Request.Method == HttpMethod.HEAD;
                        bool hasBody = !isHead && statusCode >= 200 && statusCode != 204 && statusCode != 304;
                        bool sse = IsEventStream(originContentType);
                        bool originChunked = resp.Headers.TransferEncodingChunked == true;
                        // gRPC responses are message streams ending in trailers: always relayed as they arrive, whatever
                        // Content-Length the origin claims (some servers send a wrong one on streamed HTTP/2 bodies).
                        bool grpc = GrpcProtocol.IsGrpcContentType(originContentType);
                        bool isStreamingResponse = hasBody
                            && (sse || grpc || originChunked || resp.Content?.Headers.ContentLength == null);
                        // D5: gRPC responses ignore ResponseMode.
                        ResponseTransformPlan responseTransform = grpc ? null : transformPlan;
                        // SB-2: the mode of this response (ByContentType picks it from the Content-Type now), and a Stream
                        // transform reads the body as it arrives, whatever its length.
                        responseTransform?.Resolve(hasBody, originContentType);
                        bool streamTransformBody = responseTransform != null && responseTransform.StreamsBody(hasBody);

                        // A body of known length is held in memory only up to the buffered limit (or the cache's
                        // largest entry, when the response may be stored); a larger one is relayed as it arrives,
                        // keeping its Content-Length, so a large download never sits in memory or under the response
                        // timer.
                        long originLength = resp.Content?.Headers.ContentLength ?? 0;
                        long bufferLimit = Constants.BufferedBodyLimit;
                        if (state.Cache != null && !state.Cache.Bypass && state.Cache.CanStore && state.Cache.Policy != null)
                            bufferLimit = Math.Max(bufferLimit, state.Cache.Policy.MaxEntryBytes);
                        // E5.1: a buffered transform takes precedence over the large-response relay, up to its own limit.
                        if (responseTransform != null
                            && responseTransform.EffectiveMode == GatewayResponseModeEnum.Buffered
                            && hasBody
                            && !isStreamingResponse
                            && originLength <= responseTransform.LimitBytes)
                            bufferLimit = Math.Max(bufferLimit, responseTransform.LimitBytes);
                        bool largeResponse = hasBody && !isStreamingResponse && originLength > bufferLimit;

                        // SB-5: a body read for a Buffered transform is reserved from the hook buffer budget first. One the
                        // budget cannot hold now is not read: it is relayed as it arrives, which the transform step treats
                        // as a response that cannot be buffered (OnUnbufferableResponse).
                        if (responseTransform != null
                            && responseTransform.EffectiveMode == GatewayResponseModeEnum.Buffered
                            && hasBody && !isStreamingResponse && !largeResponse && !streamTransformBody && resp.Content != null)
                        {
                            responseLease = _HookBuffers.Lease(HookBufferTelemetry.Kind.Response);
                            if (!responseLease.TryResize(originLength))
                            {
                                _Logging.Debug(_Header + "hook buffer budget exhausted; response body of " + originLength + " bytes from origin " + origin.Identifier + " not read for the response transform, request " + requestGuid.ToString());
                                largeResponse = true;
                            }
                        }

                        // A buffered body is read under the same response timer as the headers, as before.
                        byte[] body = Array.Empty<byte>();
                        if (hasBody && !isStreamingResponse && !largeResponse && !streamTransformBody && resp.Content != null)
                            body = await resp.Content.ReadAsByteArrayAsync(sendToken).ConfigureAwait(false);

                        // SB-2: BufferUnknownLength reads a body without a length, up to the transform's limit plus one
                        // byte; one that ended within the limit is a buffered body from here on. SB-5: each read is
                        // reserved from the hook buffer budget first; a refused one stops the reading as the limit does.
                        UnknownLengthBody unknownLength = null;
                        if (responseTransform != null && isStreamingResponse && resp.Content != null && responseTransform.BuffersUnknownLength(hasBody, sse))
                        {
                            responseLease ??= _HookBuffers.Lease(HookBufferTelemetry.Kind.Response);
                            unknownLength = await UnknownLengthBody.ReadAsync(resp.Content, responseTransform.LimitBytes, responseLease, sendToken).ConfigureAwait(false);
                            if (unknownLength.Complete)
                            {
                                body = unknownLength.Body;
                                isStreamingResponse = false;
                                unknownLength = null;
                            }
                        }

                        // Response headers (and any buffered body) arrived: stop the timer so it cannot interrupt a relay.
                        headersCts.CancelAfter(Timeout.Infinite);

                        NameValueCollection originHeaders = CollectResponseHeaders(resp);

                        #region Log-Response-Body

                        if (ep.LogResponseBody || origin.LogResponseBody)
                        {
                            if (isStreamingResponse || largeResponse)
                            {
                                _Logging.Debug(_Header + (sse ? "server-sent events" : "streamed") + " response body received (HTTP/" + originProtocol + (largeResponse ? ", " + originLength + " bytes" : "") + ")");
                            }
                            else if (body.Length > 0)
                            {
                                _Logging.Debug(
                                    _Header
                                    + "response body (" + body.Length + " bytes) status " + statusCode + ": "
                                    + Environment.NewLine
                                    + Encoding.UTF8.GetString(body));
                            }
                            else
                            {
                                _Logging.Debug(_Header + "response body (0 bytes) status " + statusCode);
                            }
                        }

                        #endregion

                        // When the response is retryable and another attempt remains (and the retry budget and any
                        // upstream Retry-After permit it), do not forward it to the client; return Failed so the caller
                        // retries another origin. Streaming responses cannot be deferred.
                        if (!isLastAttempt
                            && !isStreamingResponse
                            && (streamedBody == null || !streamedBody.Started)
                            && ep.RetryPolicy.IsRetryableStatus(statusCode, ep.RetryOn5xx))
                        {
                            bool retryAfterAcceptable = true;
                            int retryAfterMs = 0;
                            if (ep.RetryPolicy.RespectRetryAfter)
                            {
                                int? requested = ParseRetryAfterMs(originHeaders.Get("retry-after"));
                                if (requested.HasValue)
                                {
                                    if (requested.Value > ep.RetryPolicy.MaxRetryAfterMs) retryAfterAcceptable = false;
                                    else retryAfterMs = requested.Value;
                                }
                            }

                            if (retryAfterAcceptable && state.TryReserveRetry())
                            {
                                state.RetryReserved = true;
                                state.RetryAfterMs = retryAfterMs;
                                _Logging.Debug(_Header + "deferring HTTP " + statusCode + " from origin " + origin.Identifier + " for retry of request " + requestGuid.ToString());
                                return ProxyOutcome.Failed;
                            }
                        }

                        if (state.Cache != null
                            && state.Cache.Fallback != null
                            && !refreshOnly
                            && (statusCode == 500 || statusCode == 502 || statusCode == 503 || statusCode == 504))
                        {
                            // stale-if-error: the caller answers with the stale entry instead of this error.
                            state.StaleOnErrorStatus = statusCode;
                            return ProxyOutcome.Failed;
                        }

                        #region Response-Rules

                        // 7.4.0: the final origin response (after retries, failover, and stale-if-error) may be replaced by
                        // the first matching response rule, before any body byte is sent. The origin's body is not relayed;
                        // disposing the response closes the origin connection when the body was not read to its end. The
                        // response is never stored in the cache (a background refresh that meets a matching response simply
                        // ends), and the origin's status still counts for passive health (RecordProxyOutcome below).
                        int ruleIndex = FindResponseRule(ep, state, grpc || grpcRequest, streamedBody != null, statusCode, originContentType, originHeaders);
                        if (ruleIndex >= 0)
                        {
                            if (refreshOnly) return ProxyOutcome.Completed;

                            ResponseRule rule = ep.ResponseRules[ruleIndex];
                            NoteResponseRuleMatch(ctx, facts, ep, origin, rule, ruleIndex, statusCode, captureContext, activity);
                            await InvalidateAfterUnsafeRequestAsync(ctx, facts, statusCode).ConfigureAwait(false);
                            if (rule.Action == ResponseRuleActionEnum.Forward)
                            {
                                // The caller sends the request to the forward origin once this response is disposed.
                                state.PendingForward = rule;
                                state.PendingForwardIndex = ruleIndex;
                                state.PendingForwardOriginStatus = statusCode;
                                return ProxyOutcome.Completed;
                            }

                            if (state.Cache != null)
                            {
                                string ruleCacheResult = state.Cache.Bypass ? TelemetryLabels.CacheResult.Bypass : TelemetryLabels.CacheResult.Miss;
                                ResponseCache.CountResult(ep.Identifier, ruleCacheResult);
                                CountCacheResult(facts, ep.Identifier, ruleCacheResult);
                            }
                            responseStarted = true;
                            await SendResponseRuleAsync(ctx, facts, ep, state, captureContext, rule, statusCode).ConfigureAwait(false);
                            return ProxyOutcome.Completed;
                        }

                        #endregion

                        #region Response-Cache

                        string cacheResult = null;
                        if (state.Cache != null)
                        {
                            CacheRequestState cs = state.Cache;
                            if (cs.Bypass)
                            {
                                cacheResult = TelemetryLabels.CacheResult.Bypass;
                            }
                            else
                            {
                                DateTime responseTime = DateTime.UtcNow;
                                if (statusCode == 304 && cs.Stale != null)
                                {
                                    // The stored entry is still current: refresh it and answer with it.
                                    CachedResponse updated = HttpCacheRules.Revalidated(cs.Stale, originHeaders, cs.Policy, cs.RequestTimeUtc, responseTime);
                                    if (await ResponseCache.StoreAsync(cs.BaseKey, cs.Policy, ctx.Request.Headers, updated, responseTime).ConfigureAwait(false))
                                    {
                                        SwitchboardTelemetry.RecordCacheStore(ep.Identifier);
                                        CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.CacheStores, facts, ep.Identifier);
                                    }
                                    statusCode = updated.StatusCode;
                                    originContentType = updated.ContentType;
                                    originHeaders = updated.ToHeaderCollection();
                                    body = updated.Body;
                                    hasBody = !isHead && statusCode >= 200 && statusCode != 204 && statusCode != 304;
                                    sse = false;
                                    isStreamingResponse = false;
                                    largeResponse = false;
                                    cacheResult = TelemetryLabels.CacheResult.Revalidated;
                                }
                                else
                                {
                                    cacheResult = TelemetryLabels.CacheResult.Miss;
                                    if (cs.CanStore && largeResponse)
                                    {
                                        SwitchboardTelemetry.RecordCacheNotStored(ep.Identifier, "too_large");
                                        CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.CacheNotStored, facts, ep.Identifier);
                                    }
                                    else if (cs.CanStore)
                                        await StoreResponseAsync(ctx, facts, ep, origin, cs, statusCode, originContentType, originHeaders, body, isStreamingResponse && hasBody, responseTime).ConfigureAwait(false);
                                }

                                // The client's own conditional headers were not sent to the origin (so a full response
                                // could be stored); answer them here.
                                if (cs.CanStore
                                    && statusCode >= 200 && statusCode < 300
                                    && !isStreamingResponse
                                    && !largeResponse
                                    && HttpCacheRules.NotModified(ctx.Request.Headers, originHeaders.Get("etag"), originHeaders.Get("last-modified")))
                                {
                                    statusCode = 304;
                                    body = Array.Empty<byte>();
                                    hasBody = false;
                                }
                            }

                            // The request was counted (stale) when it was answered; the refresh is not another request.
                            if (!refreshOnly)
                            {
                                ResponseCache.CountResult(ep.Identifier, cacheResult);
                                CountCacheResult(facts, ep.Identifier, cacheResult);
                            }
                        }

                        // A background refresh is done once the cache is updated; the client was answered already.
                        if (refreshOnly) return ProxyOutcome.Completed;

                        #endregion

                        #region Response-Transform

                        // E5: the final response (never one deferred for a retry, above) goes to the response transform
                        // after hop-by-hop headers are removed and before Switchboard's own headers, the response header
                        // rules, and compression, so the transform cannot remove those. Learned affinity reads the
                        // origin's header before the transform can hide it.
                        int originStatusCode = statusCode;
                        bool transformEvents = false;
                        bool transformChunks = false;
                        string learnedFromOrigin = null;
                        if (responseTransform != null)
                        {
                            if (LearnedAffinity != null && Switchboard.Core.SharedState.LearnedAffinityService.IsEnabled(ep))
                                learnedFromOrigin = originHeaders.Get(ep.Affinity.LearnFromResponseHeader);
                            HeaderRuleApplier.StripHopByHop(originHeaders);
                            OriginResponseView view = new OriginResponseView
                            {
                                OriginStatusCode = statusCode,
                                StatusCode = statusCode,
                                ContentType = originContentType,
                                Headers = originHeaders,
                                Body = body,
                                HasBody = hasBody,
                                BodyInMemory = hasBody && !isStreamingResponse && !largeResponse,
                                ContentLength = resp.Content?.Headers.ContentLength ?? -1,
                                IsEventStream = sse
                            };
                            if (!await TransformOriginResponseAsync(ctx, facts, ep, origin, responseTransform, view, captureContext, clientToken).ConfigureAwait(false))
                                return ProxyOutcome.Completed;

                            statusCode = view.StatusCode;
                            originContentType = view.ContentType;
                            transformEvents = view.TransformEvents;
                            transformChunks = view.TransformChunks;
                            // SB-2: a body for the chunk transform (or one held back from a Stream transform that fell
                            // back to HeadersOnly) is relayed chunked as it arrives.
                            if (transformChunks || streamTransformBody)
                            {
                                isStreamingResponse = true;
                                largeResponse = false;
                            }
                            if (view.BodyReplaced)
                            {
                                hasBody = !isHead && statusCode >= 200 && statusCode != 204 && statusCode != 304;
                                body = hasBody ? view.Body : Array.Empty<byte>();
                            }
                        }

                        #endregion

                        #region Capture-Response-Data

                        if (captureContext != null)
                        {
                            if (originHeaders.Count > 0)
                            {
                                captureContext.ResponseHeaders = new Dictionary<string, string>();
                                foreach (string key in originHeaders.AllKeys)
                                {
                                    if (!String.IsNullOrEmpty(key)) captureContext.ResponseHeaders[key] = originHeaders.Get(key) ?? "";
                                }
                                if (originContentType != null) captureContext.ResponseHeaders["Content-Type"] = originContentType;
                            }

                            if (largeResponse)
                            {
                                captureContext.ResponseBodySize = originLength;
                                captureContext.ResponseBody = "[streamed body: " + originLength + " bytes]";
                            }
                            else if (!isStreamingResponse)
                            {
                                captureContext.ResponseBodySize = body.Length;
                                if (body.Length > 0)
                                {
                                    try
                                    {
                                        captureContext.ResponseBody = Encoding.UTF8.GetString(body);
                                    }
                                    catch
                                    {
                                        captureContext.ResponseBody = "[binary data: " + body.Length + " bytes]";
                                    }
                                }
                            }
                            else
                            {
                                captureContext.ResponseBody = sse ? "[server-sent events stream]" : "[chunked transfer stream]";
                            }
                        }

                        #endregion

                        // Learned affinity: this response is the one relayed, so record the value it issues (not on a
                        // DELETE, whose entry is removed once it has been proxied). No new entry ever names a draining
                        // origin (D23); an existing one was already refreshed when it routed the request here.
                        if (LearnedAffinity != null
                            && Switchboard.Core.SharedState.LearnedAffinityService.IsEnabled(ep)
                            && ctx.Request.Method != HttpMethod.DELETE
                            && !origin.IsDraining
                            && !state.Forwarded)
                        {
                            string learnedValue = responseTransform != null ? learnedFromOrigin : originHeaders.Get(ep.Affinity.LearnFromResponseHeader);
                            await LearnedAffinity.LearnAsync(ep, origin.Identifier, learnedValue, state.LearnedKey, state.LearnedHitOrigin).ConfigureAwait(false);
                        }

                        #region Set-Headers

                        NameValueCollection responseHeaders = originHeaders;
                        HeaderRuleApplier.StripHopByHop(responseHeaders);
                        responseHeaders.Add(Constants.OriginServerHeader, origin.Identifier);
                        responseHeaders.Add(Constants.RequestIdHeader, requestGuid.ToString());
                        if (cacheResult != null)
                        {
                            responseHeaders.Set(Constants.CacheStatusHeader, cacheResult.ToUpperInvariant());
                            if (captureContext != null)
                            {
                                captureContext.ResponseHeaders ??= new Dictionary<string, string>();
                                captureContext.ResponseHeaders[Constants.CacheStatusHeader] = cacheResult.ToUpperInvariant();
                            }
                        }
                        ApplyResponseDecorations(responseHeaders, facts, ep, state);

                        CompressionDecision compression = ResponseCompressor.Decide(
                            ep.Compression,
                            facts?.Method ?? ctx.Request.Method.ToString(),
                            statusCode,
                            originContentType,
                            responseHeaders,
                            facts?.Headers?.Get("accept-encoding") ?? ctx.Request.Headers?.Get("Accept-Encoding"),
                            sse,
                            isStreamingResponse,
                            largeResponse ? originLength : body.Length);
                        if (compression.AddVary) ResponseCompressor.AddVary(responseHeaders);
                        if (compression.Encoding.HasValue)
                        {
                            ResponseCompressor.ApplyEncodingHeaders(responseHeaders, compression.Encoding.Value);
                            if (captureContext?.ResponseHeaders != null)
                                captureContext.ResponseHeaders["Content-Encoding"] = ResponseCompressor.Token(compression.Encoding.Value) + " (applied by gateway)";
                        }
                        else if (compression.SkipReason != null)
                        {
                            SwitchboardTelemetry.RecordCompressionSkipped(ep.Identifier, compression.SkipReason);
                        }

                        ctx.Response.StatusCode = statusCode;
                        ctx.Response.ContentType = originContentType;
                        ctx.Response.Headers = responseHeaders;
                        // The body is relayed as raw bytes in both cases; server-sent events are not re-serialized.
                        ctx.Response.ServerSentEvents = false;
                        // A large body that is compressed has no known length any more, so it is sent chunked.
                        bool relayChunked = isStreamingResponse || (largeResponse && compression.Encoding.HasValue);
                        ctx.Response.ChunkedTransfer = relayChunked;

                        #endregion

                        #region Send-Response

                        // Before the response is sent, so a client that reads it and then asks again sees fresh data.
                        await InvalidateAfterUnsafeRequestAsync(ctx, facts, originStatusCode).ConfigureAwait(false);

                        responseStarted = true;
                        if (facts != null && !refreshOnly) facts.AnalyticsMarks.FirstByteTicks = Stopwatch.GetTimestamp();
                        streamed = isStreamingResponse || largeResponse;
                        relayedBytes = streamed ? 0 : body.Length;
                        // 7.6.1: the client is still sending (the origin answered early).
                        bool linger = NeedsLinger(ctx, streamedBody);
                        if (linger && (relayChunked || body.Length > 0 || largeResponse)) StartLinger(ctx, state, statusCode >= 400);

                        if (relayChunked)
                        {
                            if (sse) Interlocked.Increment(ref _SseStreamsOpen);
                            // Events relayed on a server-sent event stream, counted on the bytes the client was sent.
                            Switchboard.Core.Analytics.SseEventCounter sseEvents = default;
                            try
                            {
                                // Relay each read as soon as it arrives: nothing is held back, and the payload is not
                                // changed (no added newlines, no re-framing of events). The empty final chunk is sent when
                                // the origin's body ends.
                                using StreamingCompressor chunkCompressor = compression.Encoding.HasValue
                                    ? new StreamingCompressor(compression.Encoding.Value, ep.Compression.Level)
                                    : null;

                                Stream originStream = await resp.Content.ReadAsStreamAsync(CancellationToken.None).ConfigureAwait(false);
                                // SB-2: a body read in part for BufferUnknownLength is replayed first, byte for byte.
                                if (unknownLength != null) originStream = unknownLength.Replay();
                                if (transformEvents || transformChunks)
                                {
                                    // E5: server-sent events go through the event transform one complete event at a time;
                                    // SB-2: a Stream body goes through the chunk transform one chunk or line at a time.
                                    EventRelayProgress progress = new EventRelayProgress();
                                    ProxyOutcome? stopped;
                                    try
                                    {
                                        stopped = transformEvents
                                            ? await RelayTransformedEventsAsync(ctx, facts, ep, origin, responseTransform, originStream, idleCts, clientToken, requestGuid, captureContext, progress, statusCode, originContentType).ConfigureAwait(false)
                                            : await RelayTransformedChunksAsync(ctx, facts, ep, origin, responseTransform, originStream, idleCts, clientToken, requestGuid, captureContext, progress, statusCode, originContentType, chunkCompressor).ConfigureAwait(false);
                                    }
                                    finally
                                    {
                                        // Bytes sent to the client, as the summary and analytics report them. A stream
                                        // answered with an error before it started keeps the error's own count.
                                        relayedBytes = ctx.Response.ResponseStarted || progress.BytesSent > 0 ? progress.BytesSent : -1;
                                        sseEvents = progress.Events;
                                    }
                                    if (stopped.HasValue)
                                    {
                                        if (stopped.Value == ProxyOutcome.ClientDisconnected) clientDisconnected = true;
                                        return stopped.Value;
                                    }
                                }
                                else
                                {
                                    byte[] buffer = new byte[16384];
                                    while (true)
                                    {
                                        idleCts?.CancelAfter(ep.Timeouts.IdleTimeoutMs);
                                        int read = await originStream.ReadAsync(buffer, 0, buffer.Length, idleCts?.Token ?? clientToken).ConfigureAwait(false);
                                        if (read <= 0) break;
                                        relayedBytes += read;

                                        byte[] data = new byte[read];
                                        Buffer.BlockCopy(buffer, 0, data, 0, read);
                                        if (chunkCompressor != null) data = chunkCompressor.Write(data);

                                        // An empty non-final chunk would end the chunked body early. A failed write means the
                                        // client is gone: stop reading, and the origin response is disposed (closing its
                                        // connection) on the way out.
                                        if (data.Length > 0 && !await ctx.Response.SendChunk(data, false, clientToken).ConfigureAwait(false))
                                        {
                                            clientDisconnected = true;
                                            LogClientDisconnected(origin, ep, requestGuid, "relaying the response (" + relayedBytes + " bytes read from the origin)");
                                            return ProxyOutcome.ClientDisconnected;
                                        }
                                        if (sse) sseEvents.Observe(new ReadOnlySpan<byte>(buffer, 0, read));
                                    }
                                }

                                byte[] finalChunk = Array.Empty<byte>();
                                if (chunkCompressor != null)
                                {
                                    finalChunk = chunkCompressor.Finish();
                                    SwitchboardTelemetry.RecordCompression(ep.Identifier, ResponseCompressor.Token(compression.Encoding.Value), chunkCompressor.BytesIn, chunkCompressor.BytesOut);
                                    CountCompression(facts, ep.Identifier, chunkCompressor.BytesIn, chunkCompressor.BytesOut);
                                }
                                RelayTrailers(resp, ctx);
                                if (linger)
                                {
                                    // Writes the response head when no chunk did.
                                    await ctx.Response.SendChunk(Array.Empty<byte>(), false).ConfigureAwait(false);
                                    KeepOpenForLinger(ctx);
                                }
                                await ctx.Response.SendChunk(finalChunk, true).ConfigureAwait(false);
                            }
                            finally
                            {
                                if (sse)
                                {
                                    Interlocked.Decrement(ref _SseStreamsOpen);
                                    CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.SseEventsRelayed, facts, ep.Identifier, null, sseEvents.Events);
                                }
                            }
                        }
                        else if (largeResponse)
                        {
                            // Relayed as it arrives with the origin's Content-Length; each read is limited by the idle
                            // timeout, and an origin body that ends early closes the client connection.
                            Stream originStream = await resp.Content.ReadAsStreamAsync(CancellationToken.None).ConfigureAwait(false);
                            // Watson (8.0.2+) disposes the stream given to Send however the send ends; disposing it again
                            // here is harmless, and BytesRead and OriginFailure stay readable after disposal.
                            using KnownLengthRelayStream relay = new KnownLengthRelayStream(originStream, originLength, idleCts, ep.Timeouts.IdleTimeoutMs, clientToken);
                            if (linger) relay.OnFirstRead = () => KeepOpenForLinger(ctx);
                            bool sent;
                            try
                            {
                                sent = await ctx.Response.Send(originLength, relay, clientToken).ConfigureAwait(false);
                            }
                            finally
                            {
                                relayedBytes = relay.BytesRead;
                            }

                            if (relay.OriginFailure != null)
                                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(relay.OriginFailure).Throw();
                            if (!sent)
                            {
                                clientDisconnected = true;
                                LogClientDisconnected(origin, ep, requestGuid, "relaying the response (" + relayedBytes + " of " + originLength + " bytes read from the origin)");
                                return ProxyOutcome.ClientDisconnected;
                            }
                        }
                        else if (compression.Encoding.HasValue)
                        {
                            byte[] compressed = ResponseCompressor.Compress(body, compression.Encoding.Value, ep.Compression.Level);
                            SwitchboardTelemetry.RecordCompression(ep.Identifier, ResponseCompressor.Token(compression.Encoding.Value), body.Length, compressed.Length);
                            CountCompression(facts, ep.Identifier, body.Length, compressed.Length);
                            RelayTrailers(resp, ctx);
                            await SendBodyAsync(ctx, state, compressed, linger, clientToken).ConfigureAwait(false);
                        }
                        else if (isHead
                            && statusCode >= 200 && statusCode != 204 && statusCode != 304
                            && resp.Content?.Headers.ContentLength is long headLength
                            && headLength > 0)
                        {
                            // RFC 9110 section 9.3.2: a HEAD response carries the Content-Length the GET would. The web
                            // server sends no body for HEAD; the length goes through the stream overload because its
                            // HTTP/2 and HTTP/3 Send(long) reset it to 0. The stream is never read. HEAD is never
                            // compressed, so this is the origin's identity length.
                            using KnownLengthRelayStream noBody = new KnownLengthRelayStream(Stream.Null, headLength, null, 0, clientToken);
                            await ctx.Response.Send(headLength, noBody, clientToken).ConfigureAwait(false);
                        }
                        else
                        {
                            RelayTrailers(resp, ctx);
                            await SendBodyAsync(ctx, state, body, linger, clientToken).ConfigureAwait(false);
                        }

                        #endregion

                        return ProxyOutcome.Completed;

                        #endregion
                    }
                }
                catch (Exception) when (!refreshOnly && IsClientGone(ctx, clientToken))
                {
                    clientDisconnected = true;
                    LogClientDisconnected(origin, ep, requestGuid, responseStarted ? "relaying the response" : (enteredSemaphore ? "waiting for the origin's response" : "queued for the origin"));
                    return ProxyOutcome.ClientDisconnected;
                }
                catch (Exception) when (!refreshOnly && state.RequestBody?.Filter != null && state.RequestBody.Filter.Failed)
                {
                    // SB-12: the request body filter stopped the upload; the caller answers the client. Nothing the filter
                    // said is logged.
                    _Logging.Debug(_Header + "request body filter stopped the upload to origin " + origin.Identifier + " for request " + requestGuid.ToString());
                    return responseStarted ? ProxyOutcome.FailedResponseStarted : ProxyOutcome.Failed;
                }
                catch (OperationCanceledException oce)
                {
                    string phase = null;
                    if (responseStarted && idleCts != null && idleCts.IsCancellationRequested) phase = "idle";
                    else if (!responseStarted && headersCts.IsCancellationRequested) phase = "response_headers";
                    else if (!responseStarted && HasTimeoutCause(oce)) phase = "connect";

                    if (phase != null)
                    {
                        state.TimeoutPhase = phase;
                        SwitchboardTelemetry.RecordTimeout(ep.Identifier, phase);
                        CountAnalytics(TimeoutCounter(phase == "response_headers" && IsEndpointTimeout(ep) ? "total" : phase), facts, ep.Identifier, OriginKey(origin));
                    }

                    _Logging.Warn(
                        _Header
                        + (phase != null ? phase + " timeout" : "cancellation") + " proxying request to origin " + origin.Identifier
                        + " for endpoint " + ep.Identifier
                        + " for request " + requestGuid.ToString());

                    return responseStarted ? ProxyOutcome.FailedResponseStarted : ProxyOutcome.Failed;
                }
                catch (System.Net.Http.HttpRequestException hre)
                {
                    if (!responseStarted && HasTimeoutCause(hre))
                    {
                        state.TimeoutPhase = "connect";
                        SwitchboardTelemetry.RecordTimeout(ep.Identifier, "connect");
                        CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.TimeoutsConnect, facts, ep.Identifier, OriginKey(origin));
                    }

                    _Logging.Warn(
                        _Header
                        + "exception proxying request to origin " + origin.Identifier
                        + " for endpoint " + ep.Identifier
                        + " for request " + requestGuid.ToString()
                        + ": " + hre.Message);

                    return responseStarted ? ProxyOutcome.FailedResponseStarted : ProxyOutcome.Failed;
                }
                catch (SocketException se)
                {
                    _Logging.Warn(
                        _Header
                        + "exception proxying request to origin " + origin.Identifier
                        + " for endpoint " + ep.Identifier
                        + " for request " + requestGuid.ToString()
                        + ": " + se.Message);

                    return responseStarted ? ProxyOutcome.FailedResponseStarted : ProxyOutcome.Failed;
                }
                catch (Exception e)
                {
                    _Logging.Warn(
                        _Header
                        + "exception proxying request to origin " + origin.Identifier
                        + " for endpoint " + ep.Identifier
                        + " for request " + requestGuid.ToString()
                        + Environment.NewLine
                        + e.ToString());

                    return responseStarted ? ProxyOutcome.FailedResponseStarted : ProxyOutcome.Failed;
                }
                finally
                {
                    ts.End = DateTime.UtcNow;
                    _Logging.Debug(
                        _Header
                        + "completed request " + requestGuid.ToString() + " "
                        + "origin " + origin.Identifier + " "
                        + "endpoint " + ep.Identifier + " "
                        + (resp != null ? ((int)resp.StatusCode).ToString() : "0") + " "
                        + "(" + ts.TotalMs + "ms)");

                    if (origin.LogResponse)
                    {
                        if (resp != null)
                        {
                            string size = relayedBytes >= 0
                                ? relayedBytes + " bytes" + (streamed ? " streamed" : "")
                                : (resp.Content?.Headers.ContentLength is long cl ? cl + " bytes, not relayed" : "not relayed");
                            _Logging.Debug(
                                _Header
                                + "origin " + origin.Identifier + " response: status " + (int)resp.StatusCode + " HTTP/" + OriginProtocolSelector.Label(resp.Version)
                                + " (" + ts.TotalMs + "ms, " + size + ")"
                                + " endpoint " + ep.Identifier
                                + " request " + requestGuid.ToString());
                        }
                        else
                        {
                            _Logging.Debug(
                                _Header
                                + "origin " + origin.Identifier + " response: none"
                                + " (" + (state.TimeoutPhase != null ? state.TimeoutPhase + " timeout" : "failed") + " after " + ts.TotalMs + "ms)"
                                + " endpoint " + ep.Identifier
                                + " request " + requestGuid.ToString());
                        }
                    }

                    // Annotate the span with the outcome.
                    if (activity != null)
                    {
                        int spanCode = resp != null ? (int)resp.StatusCode : 0;
                        if (resp != null) activity.SetTag("network.protocol.version", OriginProtocolSelector.Label(resp.Version));
                        activity.SetTag("http.response.status_code", spanCode);
                        if (state.TimeoutPhase != null) activity.SetTag("switchboard.timeout.phase", state.TimeoutPhase);
                        if (clientDisconnected) activity.SetTag("switchboard.client_disconnected", true);
                        if ((resp == null && !clientDisconnected) || spanCode >= 500) activity.SetStatus(ActivityStatusCode.Error);
                    }

                    // Feed the outcome into passive health checking and latency-aware balancing before the
                    // response is disposed. A null response or a 5xx status counts as a failure.
                    // A client that left before the origin answered says nothing about the origin.
                    // SB-12: neither is a body the request body filter refused (not the origin's fault).
                    if ((resp != null || !clientDisconnected) && !(resp == null && state.RequestBody?.Filter != null && state.RequestBody.Filter.Failed))
                        RecordProxyOutcome(origin, ep.Identifier, facts?.ListenerId, resp != null ? (int)resp.StatusCode : 0, resp != null, (double)ts.TotalMs, resp != null ? OriginProtocolSelector.Label(resp.Version) : "unknown");

                    if (facts != null && !refreshOnly && resp != null)
                    {
                        if (relayedBytes >= 0) facts.AnalyticsMarks.BytesOut = relayedBytes;
                        int grpcStatus = ReadGrpcStatus(resp);
                        if (grpcStatus >= 0) facts.AnalyticsMarks.GrpcStatus = grpcStatus;
                    }

                    // Nothing more of the client's body goes to this origin; DefaultRoute reads what is left of it.
                    state.RequestBody?.Abandon();
                    if (resp != null) resp.Dispose();
                    responseLease?.Dispose();
                    headersCts.Dispose();
                    idleCts?.Dispose();

                    if (enteredSemaphore)
                    {
                        origin.Semaphore.Release();
                        Interlocked.Decrement(ref origin.ActiveRequests);
                    }
                    else
                    {
                        Interlocked.Decrement(ref origin.PendingRequests);
                    }
                }

                #endregion
            }
        }

        #endregion

#pragma warning restore CS1998 // Async method lacks 'await' operators and will run synchronously
    }
}
