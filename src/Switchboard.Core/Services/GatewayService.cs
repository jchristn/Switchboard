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
    using System.Net.Sockets;
    using System.Reflection;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using RestWrapper;
    using SerializationHelper;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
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
    public class GatewayService : IDisposable
    {
#pragma warning disable CS1998 // Async method lacks 'await' operators and will run synchronously

        #region Public-Members

        /// <summary>
        /// Request history capture service.
        /// If set, requests will be captured for history tracking.
        /// </summary>
        public RequestHistoryCaptureService RequestHistoryService { get; set; } = null;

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
        /// Predicate identifying non-gateway paths (management API, OpenAPI document, Swagger UI) whose CORS
        /// preflight requests are answered permissively, independent of gateway CORS policies. May be null.
        /// </summary>
        public Func<string, bool> IsInfrastructurePath { get; set; } = null;

        /// <summary>
        /// Per-client rate limiter shared by all endpoints. Exposed for diagnostics and tests.
        /// </summary>
        public RateLimiter RateLimiter
        {
            get => _RateLimiter;
        }

        /// <summary>
        /// Pooled HTTP clients used to reach origins. Exposed for diagnostics and tests.
        /// </summary>
        public OriginHttpClientCache HttpClients
        {
            get => _HttpClients;
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[GatewayService] ";
        private SwitchboardSettings _Settings = null;
        private SwitchboardCallbacks _Callbacks = null;
        private LoggingModule _Logging = null;
        private Serializer _Serializer = null;
        private Random _Random = new Random(Guid.NewGuid().GetHashCode());
        private readonly object _RandomLock = new object();
        private double _EwmaSmoothingFactor = 0.3;
        private bool _IsDisposed = false;

        private readonly RateLimiter _RateLimiter = new RateLimiter();
        private readonly RetryBudget _RetryBudget = new RetryBudget();
        private readonly OriginHttpClientCache _HttpClients = new OriginHttpClientCache();
        private readonly JwtAuthenticator _Jwt = new JwtAuthenticator();
        private Func<string, CancellationToken, Task<Credential>> _CredentialLookup = null;
        private CachedCredentialLookup _CachedCredentials = null;
        private readonly ConcurrentDictionary<string, IpAddressMatcher> _IpMatchers = new ConcurrentDictionary<string, IpAddressMatcher>(StringComparer.Ordinal);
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
                    _HttpClients.Dispose();
                    _Jwt.Dispose();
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
        /// Initialize routes.
        /// </summary>
        /// <param name="webserver">Webserver.</param>
        public void InitializeRoutes(WebserverBase webserver)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, "/", GetRootRoute);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.HEAD, "/", HeadRootRoute);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, "/favicon.ico", GetFaviconRoute);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.HEAD, "/favicon.ico", HeadFaviconRoute);
        }

        /// <summary>
        /// Route for handling every OPTIONS request. Infrastructure paths (management API, OpenAPI, Swagger)
        /// receive a permissive CORS preflight response. For gateway paths, a CORS preflight is answered from
        /// the matched endpoint's CORS policy (or the global default) when that policy is enabled; otherwise an
        /// OPTIONS request that matches an endpoint's OPTIONS route is proxied to the origin, and any other
        /// OPTIONS request receives 204 with an <c>Allow</c> header and no CORS headers.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <returns>Task.</returns>
        public async Task OptionsRoute(HttpContextBase ctx)
        {
            string path = ctx.Request.Url.RawWithoutQuery;
            if (IsInfrastructurePath != null && IsInfrastructurePath(path))
            {
                await PermissivePreflightRoute(ctx).ConfigureAwait(false);
                return;
            }

            RequestFacts facts = BuildFacts(ctx, Guid.NewGuid());
            NameValueCollection headers = ctx.Request.Headers;

            if (CorsEvaluator.IsPreflight("OPTIONS", headers))
            {
                string requestedMethod = (headers.Get("access-control-request-method") ?? "GET").Trim().ToUpperInvariant();
                MatchingApiEndpoint target = RouteMatcher.FindEndpoint(_Settings.Endpoints, requestedMethod, path, facts)
                    ?? RouteMatcher.FindEndpoint(_Settings.Endpoints, "OPTIONS", path, facts);
                CorsPolicy policy = EffectiveCors(target?.Endpoint);

                if (policy != null && policy.Enabled)
                {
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
                    return;
                }
            }

            if (RouteMatcher.FindEndpoint(_Settings.Endpoints, "OPTIONS", path, facts) != null)
            {
                await DefaultRoute(ctx).ConfigureAwait(false);
                return;
            }

            NameValueCollection response = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            response.Add("Allow", String.Join(", ", AllowedMethods(path, facts)));
            response.Add("Vary", "Origin");
            response.Add(Constants.RequestIdHeader, facts.RequestId);
            ctx.Response.StatusCode = 204;
            ctx.Response.Headers = response;
            await ctx.Response.Send().ConfigureAwait(false);
        }

        /// <summary>
        /// Permissive CORS preflight handler used for infrastructure paths (management API, OpenAPI, Swagger),
        /// which browsers such as the dashboard call cross-origin.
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
        /// Default request handler.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <returns>Task.</returns>
        public async Task DefaultRoute(HttpContextBase ctx)
        {
            Guid requestGuid = Guid.NewGuid();
            AuthContext authContext = null;
            RequestCaptureContext captureContext = null;
            RequestFacts facts = BuildFacts(ctx, requestGuid);
            ApiEndpoint endpoint = null;

            // Bounded labels for the request-level metrics recorded in the finally block. The endpoint
            // identifier stays "none" until a matching endpoint is found.
            string telemetryEndpoint = "none";
            string telemetryMethod = ctx.Request.Method.ToString();

            // Start request capture if enabled
            if (RequestHistoryService != null)
            {
                captureContext = RequestHistoryService.BeginCapture(requestGuid);
                captureContext.HttpMethod = ctx.Request.Method.ToString();
                captureContext.RequestPath = ctx.Request.Url.RawWithoutQuery;
                captureContext.QueryString = ctx.Request.Query?.Querystring;
                captureContext.ClientIp = facts.ClientIp;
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
                MatchingApiEndpoint match = RouteMatcher.FindEndpoint(_Settings.Endpoints, ctx.Request.Method.ToString(), ctx.Request.Url.RawWithoutQuery, facts);
                if (match == null)
                {
                    _Logging.Warn(_Header + "no API endpoint found for " + ctx.Request.Method.ToString() + " " + ctx.Request.Url.RawWithoutQuery);
                    await SendErrorAsync(ctx, facts, null, ApiErrorEnum.BadRequest, "No matching API endpoint found", captureContext).ConfigureAwait(false);
                    return;
                }

                endpoint = match.Endpoint;
                telemetryEndpoint = endpoint.Identifier;
                facts.EndpointId = endpoint.Identifier;
                facts.RouteParameters = match.Parameters;

                if (captureContext != null)
                {
                    captureContext.EndpointIdentifier = endpoint.Identifier;
                    captureContext.Endpoint = endpoint;
                }

                if (endpoint.LogRequestFull)
                    _Logging.Debug(_Header + "incoming request:" + Environment.NewLine + _Serializer.SerializeJson(ctx.Request, true));

                #region IP-Filter

                if (endpoint.IpFilter.Enabled && !IsIpPermitted(endpoint.IpFilter, facts.ClientIp))
                {
                    _Logging.Warn(_Header + "client " + facts.ClientIp + " rejected by IP filter on endpoint " + endpoint.Identifier);
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.Forbidden, "Your address is not permitted to access this endpoint", captureContext).ConfigureAwait(false);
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
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.UnsupportedHttpVersion, null, captureContext, captureMessage: "HTTP/1.0 not supported").ConfigureAwait(false);
                    return;
                }

                #region Authentication

                if (match.AuthRequired)
                {
                    authContext = await AuthenticateAsync(ctx, facts, match, captureContext).ConfigureAwait(false);
                    if (authContext == null) return;

                    if (!String.IsNullOrEmpty(authContext.Identity)) facts.Identity = authContext.Identity;
                    if (captureContext != null) captureContext.WasAuthenticated = true;
                }

                #endregion

                #region Rate-Limit

                ProxyAttemptState state = new ProxyAttemptState();

                if (endpoint.RateLimit.Enabled)
                {
                    string key = RequestKeyResolver.ResolveOrClientIp(facts, endpoint.RateLimit.KeySource, endpoint.RateLimit.KeyName) ?? "unknown";
                    RateLimitDecision decision = _RateLimiter.TryAcquire(endpoint.Identifier, key, endpoint.RateLimit);
                    if (endpoint.RateLimit.IncludeHeaders) state.RateLimit = decision;

                    if (!decision.Allowed)
                    {
                        _Logging.Warn(_Header + "rate limit exceeded on endpoint " + endpoint.Identifier + " for key " + key);
                        SwitchboardTelemetry.RecordRateLimited(endpoint.Identifier);
                        NameValueCollection extra = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                        extra.Add("Retry-After", decision.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture));
                        if (endpoint.RateLimit.IncludeHeaders) AddRateLimitHeaders(extra, decision);
                        await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.SlowDown, "Rate limit exceeded; retry after " + decision.RetryAfterSeconds + " second(s)", captureContext, extraHeaders: extra, captureMessage: "Rate limit exceeded").ConfigureAwait(false);
                        return;
                    }
                }

                #endregion

                // The request-size limit is origin-independent, so enforce it before selecting an origin.
                if (endpoint.MaxRequestBodySize > 0 && ctx.Request.ContentLength > endpoint.MaxRequestBodySize)
                {
                    _Logging.Warn(_Header + "request too large from " + facts.ClientIp + ": " + ctx.Request.ContentLength + " bytes");
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.TooLarge, "Your request was too large", captureContext, captureMessage: "Request too large").ConfigureAwait(false);
                    return;
                }

                #region Affinity-Cookie

                string cookieOrigin = null;
                AffinityCookieSettings cookieSettings = endpoint.Affinity.Cookie;
                if (cookieSettings.Enabled
                    && facts.Cookies.TryGetValue(cookieSettings.Name, out string cookieValue)
                    && CookieCodec().TryDecode(cookieValue, endpoint.Identifier, out string decoded))
                {
                    cookieOrigin = decoded;
                }

                #endregion

                #region WebSocket

                if (UpgradeTunnel.IsWebSocketUpgrade(ctx.Request.Method.ToString(), ctx.Request.Headers))
                {
                    await ProxyWebSocketAsync(ctx, facts, match, authContext, captureContext, requestGuid, cookieOrigin, state).ConfigureAwait(false);
                    return;
                }

                #endregion

                // Select an origin and proxy the request, retrying against other origins on failure when the
                // endpoint permits it and the method is idempotent. Never retry once bytes have been sent.
                HashSet<string> triedOrigins = new HashSet<string>(StringComparer.Ordinal);
                bool idempotent = IsIdempotentMethod(ctx.Request.Method);
                int maxAttempts = 1 + (idempotent ? endpoint.MaxRetries : 0);
                ProxyOutcome outcome = ProxyOutcome.Failed;
                RetryPolicy retryPolicy = endpoint.RetryPolicy;

                _RetryBudget.RecordRequest(endpoint.Identifier, retryPolicy);
                state.TryReserveRetry = () =>
                {
                    if (_RetryBudget.TryAcquireRetry(endpoint.Identifier, retryPolicy)) return true;
                    SwitchboardTelemetry.RecordRetryBudgetExhausted(endpoint.Identifier);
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
                        state.RetryAfterMs = 0;
                        if (delay > 0) await Task.Delay(delay).ConfigureAwait(false);
                    }

                    OriginSelection selection = FindOriginServer(endpoint, facts, cookieOrigin, triedOrigins);
                    if (selection.Rejected)
                    {
                        _Logging.Warn(_Header + "pinning rule '" + (selection.MatchedRule?.Name ?? selection.MatchedRule?.Origin) + "' requires unavailable origin " + selection.MatchedRule?.Origin + " for endpoint " + endpoint.Identifier);
                        await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "The origin assigned to your request is unavailable", captureContext, captureMessage: "Pinned origin unavailable").ConfigureAwait(false);
                        return;
                    }

                    OriginServer origin = selection.Origin;
                    if (origin == null) break;
                    triedOrigins.Add(origin.Identifier);
                    facts.OriginId = origin.Identifier;

                    SwitchboardTelemetry.RecordSelection(endpoint.Identifier, origin.Identifier);
                    if (selection.Reason == SelectionReasonEnum.Pinned) SwitchboardTelemetry.RecordPinned(endpoint.Identifier, origin.Identifier);
                    if (attempt > 0) SwitchboardTelemetry.RecordRetry(endpoint.Identifier);

                    state.AffinityCookie = null;
                    if (cookieSettings.Enabled && !String.Equals(cookieOrigin, origin.Identifier, StringComparison.Ordinal))
                        state.AffinityCookie = AffinityCookieCodec.BuildSetCookie(cookieSettings, CookieCodec().Encode(endpoint.Identifier, origin.Identifier), facts.Scheme == "https");

                    if (captureContext != null)
                    {
                        captureContext.OriginIdentifier = origin.Identifier;
                        captureContext.Origin = origin;
                    }

                    if (captureContext != null
                        && !ctx.Request.ChunkedTransfer
                        && (_Settings.RequestHistory.CaptureRequestBody || endpoint.CaptureRequestBody || origin.CaptureRequestBody))
                    {
                        CaptureBufferedRequestBody(captureContext, ctx.Request.DataAsBytes);
                    }

                    int totalRequests =
                        Volatile.Read(ref origin.ActiveRequests) +
                        Volatile.Read(ref origin.PendingRequests);

                    if (totalRequests > origin.RateLimitRequestsThreshold)
                    {
                        _Logging.Warn(_Header + "too many active requests for origin " + origin.Identifier + ", sending 429 response to request from " + facts.ClientIp);
                        await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.SlowDown, null, captureContext, captureMessage: "Rate limit exceeded").ConfigureAwait(false);
                        return;
                    }

                    Interlocked.Increment(ref origin.PendingRequests);

                    bool lastAttempt = (attempt == maxAttempts - 1);
                    state.TimeoutPhase = null;
                    outcome = await ProxyRequest(
                        requestGuid,
                        ctx,
                        match,
                        origin,
                        authContext,
                        facts,
                        state,
                        captureContext,
                        lastAttempt).ConfigureAwait(false);

                    if (outcome == ProxyOutcome.Completed) break;

                    if (outcome == ProxyOutcome.FailedResponseStarted && !ctx.Response.ResponseStarted && !ctx.Response.ResponseSent)
                    {
                        // The relay failed before any byte reached the client (streaming relays hold one
                        // chunk/event back), so a proper error can still be sent instead of letting the web
                        // server fall back to a bare 500.
                        _Logging.Warn(_Header + "streaming response from " + origin.Identifier + " failed before any bytes were sent to the client for request " + requestGuid.ToString());
                        ctx.Response.ChunkedTransfer = false;
                        ctx.Response.ServerSentEvents = false;
                        if (state.TimeoutPhase != null)
                            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "Origin " + state.TimeoutPhase.Replace('_', ' ') + " timeout", captureContext, captureMessage: "Origin " + state.TimeoutPhase + " timeout").ConfigureAwait(false);
                        else
                            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadGateway, "The origin response failed before it could be relayed", captureContext, captureMessage: "Origin response failed before relay").ConfigureAwait(false);
                        return;
                    }

                    if (outcome == ProxyOutcome.FailedResponseStarted)
                    {
                        _Logging.Warn(_Header + "streaming response from " + origin.Identifier + " failed after bytes were sent; cannot retry request " + requestGuid.ToString());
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

                    if (!lastAttempt) SwitchboardTelemetry.RecordFailover(endpoint.Identifier);
                    _Logging.Warn(_Header + "attempt " + (attempt + 1) + " to origin " + origin.Identifier + " failed for endpoint " + endpoint.Identifier + (lastAttempt ? "; no further origins to try" : "; retrying against another origin"));
                }

                if (outcome != ProxyOutcome.Completed)
                {
                    if (state.TimeoutPhase != null)
                    {
                        _Logging.Warn(_Header + "origin " + state.TimeoutPhase + " timeout for API endpoint " + endpoint.Identifier + " after " + triedOrigins.Count + " origin attempt(s)");
                        await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "Origin " + state.TimeoutPhase.Replace('_', ' ') + " timeout", captureContext, captureMessage: "Origin " + state.TimeoutPhase + " timeout").ConfigureAwait(false);
                        return;
                    }

                    _Logging.Warn(_Header + "no successful response for API endpoint " + endpoint.Identifier + " after " + triedOrigins.Count + " origin attempt(s)");
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadGateway, "No origin servers are available to service your request", captureContext, captureMessage: "No response from origin").ConfigureAwait(false);
                    return;
                }

                if (captureContext != null)
                {
                    captureContext.StatusCode = ctx.Response.StatusCode;
                    captureContext.ResponseBodySize = ctx.Response.ContentLength;
                }
            }
            catch (Exception e)
            {
                _Logging.Warn(_Header + "exception:" + Environment.NewLine + e.ToString());
                SwitchboardTelemetry.RecordRejection(500);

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
                // Record the request-level metrics from the final response, regardless of outcome.
                SwitchboardTelemetry.RecordRequest(telemetryEndpoint, telemetryMethod, ctx.Response.StatusCode);
                SwitchboardTelemetry.RecordBodySizes(telemetryEndpoint, ctx.Request.ContentLength, ctx.Response.ContentLength);

                // End request capture
                if (captureContext != null && RequestHistoryService != null)
                {
                    _ = RequestHistoryService.EndCaptureAsync(captureContext, ctx.Token);
                }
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
            ArgumentNullException.ThrowIfNull(ctx);

            string localScheme = ctx.Request.Url?.Scheme;
            if (String.IsNullOrEmpty(localScheme)) localScheme = _Settings.Webserver.Ssl.Enable ? "https" : "http";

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
                RequestId = requestGuid.ToString()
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
            int statusOverride = 0)
        {
            SwitchboardApiErrorResponse err = new SwitchboardApiErrorResponse(error, null, description);
            RenderedResponse rendered = ErrorResponseRenderer.Render(err, statusOverride, _Settings.ErrorResponses, facts, e => _Serializer.SerializeJson(e, true));
            SwitchboardTelemetry.RecordRejection(rendered.StatusCode);

            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            headers.Add(Constants.RequestIdHeader, facts.RequestId);
            if (extraHeaders != null) headers.Add(extraHeaders);
            ApplyResponseDecorations(headers, facts, endpoint, null);

            ctx.Response.StatusCode = rendered.StatusCode;
            ctx.Response.ContentType = rendered.ContentType;
            ctx.Response.Headers = headers;
            await ctx.Response.Send(rendered.Body).ConfigureAwait(false);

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

            if (m.Body == null)
            {
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "Endpoint '" + endpoint.Identifier + "' is under maintenance", captureContext, extra, "Endpoint in maintenance", m.StatusCode).ConfigureAwait(false);
                return;
            }

            SwitchboardTelemetry.RecordRejection(m.StatusCode);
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

        private async Task<AuthContext> AuthenticateAsync(HttpContextBase ctx, RequestFacts facts, MatchingApiEndpoint match, RequestCaptureContext captureContext)
        {
            ApiEndpoint endpoint = match.Endpoint;
            EndpointAuthenticationPolicy policy = endpoint.Authentication;

            if (policy.AnyBuiltInEnabled)
            {
                AuthenticationOutcome success = null;
                List<string> reasons = new List<string>();
                string challenge = null;
                bool expired = false;

                if (policy.ApiKey.Enabled)
                {
                    Func<string, CancellationToken, Task<Credential>> lookup = null;
                    if (_CachedCredentials != null) lookup = _CachedCredentials.LookupAsync;
                    AuthenticationOutcome apiKey = await ApiKeyAuthenticator.AuthenticateAsync(facts, policy.ApiKey, endpoint.Identifier, lookup, ctx.Token).ConfigureAwait(false);
                    if (apiKey.Success) success = apiKey;
                    else reasons.Add(apiKey.FailureReason);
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
                    }
                }

                if (success == null)
                {
                    string methods = (policy.ApiKey.Enabled ? "ApiKey" : "") + (policy.ApiKey.Enabled && policy.Jwt.Enabled ? "+" : "") + (policy.Jwt.Enabled ? "Jwt" : "");
                    string reason = String.Join(" ", reasons.Where(r => !String.IsNullOrEmpty(r)));
                    _Logging.Warn(_Header + "built-in authentication failed for " + ctx.Request.Method.ToString() + " " + ctx.Request.Url.RawWithoutQuery + " on endpoint " + endpoint.Identifier + ": " + reason);
                    SwitchboardTelemetry.RecordAuthFailure(endpoint.Identifier, methods);

                    NameValueCollection extra = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                    if (!String.IsNullOrEmpty(challenge)) extra.Add("WWW-Authenticate", challenge);
                    await SendErrorAsync(ctx, facts, endpoint, expired ? ApiErrorEnum.TokenExpired : ApiErrorEnum.AuthenticationFailed, reason, captureContext, extra).ConfigureAwait(false);
                    return null;
                }

                AuthContext builtIn = new AuthContext
                {
                    Identity = success.Identity,
                    Method = success.Method,
                    Claims = success.Claims
                };

                if (!policy.InvokeCallback || _Callbacks?.AuthenticateAndAuthorize == null) return builtIn;

                AuthContext fromCallback = await _Callbacks.AuthenticateAndAuthorize(ctx).ConfigureAwait(false);
                if (!CallbackSucceeded(fromCallback))
                {
                    await SendCallbackFailureAsync(ctx, facts, endpoint, fromCallback, captureContext).ConfigureAwait(false);
                    return null;
                }

                fromCallback.Identity ??= builtIn.Identity;
                fromCallback.Method ??= builtIn.Method;
                fromCallback.Claims ??= builtIn.Claims;
                return fromCallback;
            }

            if (_Callbacks == null || _Callbacks.AuthenticateAndAuthorize == null)
            {
                _Logging.Warn(_Header + "API endpoint " + ctx.Request.Method.ToString() + " " + ctx.Request.Url.RawWithoutQuery + " requires auth but no auth callback set");
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.AuthenticationFailed, null, captureContext, captureMessage: "Authentication required but no callback set").ConfigureAwait(false);
                return null;
            }

            AuthContext authContext = await _Callbacks.AuthenticateAndAuthorize(ctx).ConfigureAwait(false);
            if (!CallbackSucceeded(authContext))
            {
                await SendCallbackFailureAsync(ctx, facts, endpoint, authContext, captureContext).ConfigureAwait(false);
                return null;
            }

            return authContext;
        }

        private static bool CallbackSucceeded(AuthContext authContext)
        {
            if (authContext == null) return false;
            return authContext.Authentication.Result == SwitchboardAuthenticationResultEnum.Success
                || authContext.Authorization.Result == SwitchboardAuthorizationResultEnum.Success;
        }

        private async Task SendCallbackFailureAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, AuthContext authContext, RequestCaptureContext captureContext)
        {
            _Logging.Warn(
                _Header +
                "auth failure reported for " + ctx.Request.Method.ToString() + " " + ctx.Request.Url.RawWithoutQuery + " " +
                (authContext == null
                    ? "(callback returned no context)"
                    : "(" + authContext.Authentication.Result + "/" + authContext.Authorization.Result + ")" + ": " + authContext.FailureMessage));

            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.AuthenticationFailed, authContext?.FailureMessage, captureContext).ConfigureAwait(false);
        }

        private void ApplyResponseDecorations(NameValueCollection headers, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state)
        {
            CorsEvaluator.ApplyToResponse(EffectiveCors(endpoint), facts?.Headers.Get("origin"), headers);

            if (state?.RateLimit != null) AddRateLimitHeaders(headers, state.RateLimit);
            if (!String.IsNullOrEmpty(state?.AffinityCookie)) headers.Add("Set-Cookie", state.AffinityCookie);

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

            if (authResult != null && endpoint.IncludeAuthContextHeader)
                outgoing.Set(Constants.AuthContextHeader, authResult.ToBase64String());

            ApiKeyAuthSettings apiKey = endpoint.Authentication.ApiKey;
            bool stripApiKey = apiKey.Enabled && apiKey.StripFromRequest;

            if (ctx.Request.Headers != null)
            {
                foreach (string key in ctx.Request.Headers.AllKeys)
                {
                    if (!ShouldForwardRequestHeader(key, endpoint)) continue;
                    if (outgoing.GetValues(key) != null) continue;
                    if (IsManagedForwardingHeader(key, fwd, facts)) continue;
                    if (stripApiKey && key.Equals(apiKey.HeaderName, StringComparison.OrdinalIgnoreCase)) continue;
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

            HeaderRuleApplier.Apply(endpoint.HeaderRules, HeaderRulePhaseEnum.Request, outgoing, facts, name => !ShouldForwardRequestHeader(name, endpoint));
            return outgoing;
        }

        private static string ForwardedHostValue(RequestFacts facts)
        {
            string host = facts.Host.Contains(':') && !facts.Host.StartsWith("[", StringComparison.Ordinal) ? "[" + facts.Host + "]" : facts.Host;
            if (!facts.Port.HasValue) return host;
            bool defaultPort = (facts.Scheme == "https" && facts.Port.Value == 443) || (facts.Scheme == "http" && facts.Port.Value == 80);
            return defaultPort ? host : host + ":" + facts.Port.Value.ToString(CultureInfo.InvariantCulture);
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

        private string BuildOriginPathAndQuery(HttpContextBase ctx, ApiEndpoint endpoint)
        {
            string url = UrlTools.RewriteUrl(
                ctx.Request.Method.ToString(),
                ctx.Request.Url.RawWithoutQuery,
                endpoint);

            string query = ctx.Request.Query?.Querystring;
            ApiKeyAuthSettings apiKey = endpoint.Authentication.ApiKey;
            if (apiKey.Enabled && apiKey.StripFromRequest && !String.IsNullOrWhiteSpace(apiKey.QueryParameter))
                query = QueryStringTools.Remove(query, apiKey.QueryParameter.Trim());

            if (!String.IsNullOrEmpty(query)) url += "?" + query;
            return url;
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
            ProxyAttemptState state)
        {
            ApiEndpoint endpoint = match.Endpoint;

            Stream clientStream = ctx.Request.Protocol == HttpProtocol.Http1 ? GetRawConnectionStream(ctx) : null;
            if (clientStream == null)
            {
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadRequest, "WebSocket upgrade is supported only over HTTP/1.1", captureContext, captureMessage: "WebSocket upgrade not supported on this connection").ConfigureAwait(false);
                return;
            }

            if (captureContext != null) captureContext.ResponseBody = "[websocket upgrade]";

            HashSet<string> triedOrigins = new HashSet<string>(StringComparer.Ordinal);
            int maxAttempts = 1 + endpoint.MaxRetries;
            string timeoutPhase = null;

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                OriginSelection selection = FindOriginServer(endpoint, facts, cookieOrigin, triedOrigins);
                if (selection.Rejected)
                {
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "The origin assigned to your request is unavailable", captureContext, captureMessage: "Pinned origin unavailable").ConfigureAwait(false);
                    return;
                }

                OriginServer origin = selection.Origin;
                if (origin == null) break;
                triedOrigins.Add(origin.Identifier);
                facts.OriginId = origin.Identifier;
                SwitchboardTelemetry.RecordSelection(endpoint.Identifier, origin.Identifier);
                if (attempt > 0) SwitchboardTelemetry.RecordRetry(endpoint.Identifier);

                if (captureContext != null)
                {
                    captureContext.OriginIdentifier = origin.Identifier;
                    captureContext.Origin = origin;
                }

                NameValueCollection headers = BuildOutgoingHeaders(ctx, endpoint, facts, authContext, requestGuid);
                headers.Remove("Host");
                headers.Remove("Upgrade");
                headers.Remove("Connection");
                headers.Remove("Content-Length");
                NameValueCollection head = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                head.Add("Host", origin.Hostname + ":" + origin.Port.ToString(CultureInfo.InvariantCulture));
                head.Add("Upgrade", "websocket");
                head.Add("Connection", "Upgrade");
                head.Add(headers);

                string pathAndQuery = origin.UrlPrefix.Length > 0
                    ? new Uri(origin.UrlPrefix + BuildOriginPathAndQuery(ctx, endpoint)).PathAndQuery
                    : BuildOriginPathAndQuery(ctx, endpoint);

                NameValueCollection extra = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                extra.Add(Constants.OriginServerHeader, origin.Identifier);
                extra.Add(Constants.RequestIdHeader, requestGuid.ToString());
                if (endpoint.Affinity.Cookie.Enabled && !String.Equals(cookieOrigin, origin.Identifier, StringComparison.Ordinal))
                    extra.Add("Set-Cookie", AffinityCookieCodec.BuildSetCookie(endpoint.Affinity.Cookie, CookieCodec().Encode(endpoint.Identifier, origin.Identifier), facts.Scheme == "https"));
                HeaderRuleApplier.Apply(endpoint.HeaderRules, HeaderRulePhaseEnum.Response, extra, facts);

                int connectTimeout = endpoint.Timeouts.ConnectTimeoutMs > 0 ? endpoint.Timeouts.ConnectTimeoutMs : (endpoint.TimeoutMs > 0 ? endpoint.TimeoutMs : 10000);
                int handshakeTimeout = endpoint.Timeouts.EffectiveResponseHeadersTimeoutMs(endpoint.TimeoutMs);

                TunnelOptions options = new TunnelOptions
                {
                    Hostname = origin.Hostname,
                    Port = origin.Port,
                    Ssl = origin.Ssl,
                    RequestHead = UpgradeTunnel.BuildRequestHead("GET", pathAndQuery, head),
                    ConnectTimeoutMs = connectTimeout,
                    HandshakeTimeoutMs = handshakeTimeout > 0 ? handshakeTimeout : 30000,
                    IdleTimeoutMs = endpoint.Timeouts.IdleTimeoutMs,
                    AdditionalResponseHeaders = extra
                };

                Interlocked.Increment(ref origin.ActiveRequests);
                SwitchboardTelemetry.RecordWebSocket(endpoint.Identifier, origin.Identifier, 1);
                TunnelResult result;
                Stopwatch sw = Stopwatch.StartNew();
                try
                {
                    _Logging.Debug(_Header + "tunneling websocket request " + requestGuid.ToString() + " to origin " + origin.Identifier);
                    result = await UpgradeTunnel.RunAsync(clientStream, options, CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref origin.ActiveRequests);
                    SwitchboardTelemetry.RecordWebSocket(endpoint.Identifier, origin.Identifier, -1);
                }

                if (result.ResponseStarted)
                {
                    // The tunnel wrote the response directly to the connection; tell the server not to write
                    // another and to close the connection when this handler returns.
                    ctx.Response.StatusCode = result.StatusCode;
                    ctx.Response.ResponseSent = true;
                    ctx.RouteType = WatsonWebserver.Core.Routing.RouteTypeEnum.WebSocket;
                    // A long-lived tunnel's duration says nothing about origin latency, so only non-upgrade
                    // responses feed passive health and latency tracking.
                    if (result.Upgraded) SwitchboardTelemetry.RecordOriginRequest(origin.Identifier, result.StatusCode);
                    else RecordProxyOutcome(origin, endpoint.Identifier, result.StatusCode, true, sw.Elapsed.TotalMilliseconds);
                    SwitchboardTelemetry.RecordWebSocketBytes(endpoint.Identifier, result.BytesFromClient, result.BytesFromOrigin);

                    if (captureContext != null)
                    {
                        captureContext.StatusCode = result.StatusCode;
                        if (result.IdleClosed) captureContext.ErrorMessage = "WebSocket closed after idle timeout";
                    }

                    _Logging.Debug(_Header + "websocket request " + requestGuid.ToString() + " ended (" + result.StatusCode + ", " + result.BytesFromClient + " bytes up, " + result.BytesFromOrigin + " bytes down)");
                    return;
                }

                RecordProxyOutcome(origin, endpoint.Identifier, 0, false, sw.Elapsed.TotalMilliseconds);
                if (result.TimedOut)
                {
                    timeoutPhase = result.FailedPhase == "connect" ? "connect" : "response_headers";
                    SwitchboardTelemetry.RecordTimeout(endpoint.Identifier, timeoutPhase);
                }
                else
                {
                    timeoutPhase = null;
                }

                _Logging.Warn(_Header + "websocket " + result.FailedPhase + " to origin " + origin.Identifier + " failed: " + result.Error);
                if (attempt < maxAttempts - 1) SwitchboardTelemetry.RecordFailover(endpoint.Identifier);
            }

            if (timeoutPhase != null)
            {
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "Origin " + timeoutPhase.Replace('_', ' ') + " timeout", captureContext, captureMessage: "Origin " + timeoutPhase + " timeout").ConfigureAwait(false);
                return;
            }

            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadGateway, "No origin servers are available to service your request", captureContext, captureMessage: "No response from origin").ConfigureAwait(false);
        }

        private byte[] AppendNewLine(byte[] data)
        {
            if (data == null) return null;

            // RestWrapper.ReadLineAsync() strips line endings (\n, \r\n, or \r)
            // We need to restore a line ending so the next ReadLineAsync() call
            // can properly delimit chunks. Use \n for consistency across platforms.
            byte[] newLine = new byte[] { 0x0A }; // \n
            byte[] result = new byte[data.Length + newLine.Length];

            Buffer.BlockCopy(data, 0, result, 0, data.Length);
            Buffer.BlockCopy(newLine, 0, result, data.Length, newLine.Length);

            return result;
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

        private async Task GetRootRoute(HttpContextBase ctx)
        {
            // A configured API endpoint for GET / takes precedence over the built-in homepage, so the
            // root path can be proxied like any other route; the homepage is only a fallback.
            if (FindApiEndpoint(ctx) != null)
            {
                await DefaultRoute(ctx).ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = Constants.HtmlContentType;
            await ctx.Response.Send(Constants.HtmlHomepage).ConfigureAwait(false);
        }

        private async Task HeadRootRoute(HttpContextBase ctx)
        {
            // A configured API endpoint for HEAD / takes precedence over the built-in homepage.
            if (FindApiEndpoint(ctx) != null)
            {
                await DefaultRoute(ctx).ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = Constants.TextContentType;
            await ctx.Response.Send().ConfigureAwait(false);
        }

        private async Task GetFaviconRoute(HttpContextBase ctx)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = Constants.FaviconContentType;
            await ctx.Response.Send(File.ReadAllBytes(Constants.FaviconFilename));
        }

        private async Task HeadFaviconRoute(HttpContextBase ctx)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = Constants.FaviconContentType;
            await ctx.Response.Send();
        }

        private MatchingApiEndpoint FindApiEndpoint(HttpContextBase ctx)
        {
            // Routes without a catch-all win in configuration order; catch-all routes ({*name}) are a
            // fallback, most specific first. Host and condition tiers apply first. See RouteMatcher.
            RequestFacts facts = BuildFacts(ctx, Guid.Empty);
            return RouteMatcher.FindEndpoint(_Settings.Endpoints, ctx.Request.Method.ToString(), ctx.Request.Url.RawWithoutQuery, facts);
        }

        private OriginSelection FindOriginServer(ApiEndpoint endpoint, RequestFacts facts, string cookieOrigin, ISet<string> exclude)
        {
            if (endpoint == null) return new OriginSelection();

            lock (endpoint.Lock)
            {
                return OriginSelector.SelectOrigin(endpoint, _Settings.Origins, facts, cookieOrigin, exclude, _Random, DateTime.UtcNow);
            }
        }

        // Idempotent methods may be safely retried against another origin after a failed attempt.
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
        private void RecordProxyOutcome(OriginServer origin, string endpointId, int statusCode, bool hadResponse, double latencyMs)
        {
            bool failure = !hadResponse || statusCode >= 500;
            bool ejectedNow = false;
            DateTime now = DateTime.UtcNow;

            lock (origin.Lock)
            {
                if (!failure)
                {
                    origin.ConsecutiveProxyFailures = 0;
                    origin.EjectedUntilUtc = null;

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
                else
                {
                    origin.ConsecutiveProxyFailures++;
                    if (origin.MaxFailures > 0 && origin.ConsecutiveProxyFailures >= origin.MaxFailures)
                    {
                        origin.EjectedUntilUtc = now.AddMilliseconds(origin.EjectionDurationMs);
                        origin.ConsecutiveProxyFailures = 0;
                        ejectedNow = true;
                        _Logging.Warn(_Header + "origin " + origin.Identifier + " ejected from routing for " + origin.EjectionDurationMs + "ms after " + origin.MaxFailures + " consecutive failures");
                    }
                }
            }

            // Emit telemetry outside the origin lock. When there was no response (null), the origin request
            // still counts, tagged with code 0.
            SwitchboardTelemetry.RecordOriginRequest(origin.Identifier, statusCode);
            SwitchboardTelemetry.RecordDuration(endpointId, origin.Identifier, latencyMs / 1000.0);
            if (ejectedNow) SwitchboardTelemetry.RecordEjection(origin.Identifier);
        }

        // Start the per-proxy span, continuing the client's trace when an inbound W3C traceparent is present.
        // Returns null when no tracing provider is listening, in which case the caller records nothing.
        private static Activity StartProxyActivity(HttpContextBase ctx, string endpointId, string originId, string method)
        {
            ActivityContext parentContext = default;
            string traceparent = ctx?.Request?.Headers?.Get("traceparent");
            if (!String.IsNullOrEmpty(traceparent))
            {
                string tracestate = ctx.Request.Headers.Get("tracestate");
                if (ActivityContext.TryParse(traceparent, tracestate, out ActivityContext parsed))
                    parentContext = parsed;
            }

            Activity activity = SwitchboardTelemetry.ActivitySource.StartActivity(
                "proxy " + endpointId,
                ActivityKind.Server,
                parentContext);

            if (activity != null)
            {
                activity.SetTag("switchboard.endpoint", endpointId);
                activity.SetTag("switchboard.origin", originId);
                activity.SetTag("http.request.method", method);
                activity.SetTag("http.route", endpointId);
            }

            return activity;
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
            bool isLastAttempt = true)
        {
            _Logging.Debug(_Header + "proxying request to " + origin.Identifier + " for endpoint " + endpoint.Endpoint.Identifier + " for request " + requestGuid.ToString());

            ApiEndpoint ep = endpoint.Endpoint;
            RestResponse resp = null;
            bool responseStarted = false;
            bool enteredSemaphore = false;
            CancellationTokenSource headersCts = new CancellationTokenSource();
            CancellationTokenSource idleCts = ep.Timeouts.IdleTimeoutMs > 0 ? new CancellationTokenSource() : null;

            using (Activity activity = StartProxyActivity(ctx, ep.Identifier, origin.Identifier, ctx.Request.Method.ToString()))
            using (Timestamp ts = new Timestamp())
            {
                try
                {
                    #region Rewrite-URL

                    string url = origin.UrlPrefix + BuildOriginPathAndQuery(ctx, ep);

                    #endregion

                    #region Enter-Semaphore

                    await origin.Semaphore.WaitAsync().ConfigureAwait(false);
                    enteredSemaphore = true;
                    Interlocked.Increment(ref origin.ActiveRequests);
                    Interlocked.Decrement(ref origin.PendingRequests);

                    #endregion

                    #region Build-Request-and-Send

                    HttpClient client = _HttpClients.Get(origin, ep.Timeouts.ConnectTimeoutMs);
                    int headersTimeout = ep.Timeouts.EffectiveResponseHeadersTimeoutMs(ep.TimeoutMs);
                    if (headersTimeout > 0) headersCts.CancelAfter(headersTimeout);
                    CancellationToken sendToken = headersCts.Token;

                    using (RestRequest req = new RestRequest(url, ConvertHttpMethod(ctx.Request.Method), client))
                    {
                        NameValueCollection outgoing = BuildOutgoingHeaders(ctx, ep, facts, authResult, requestGuid);
                        foreach (string key in outgoing.AllKeys)
                        {
                            if (String.IsNullOrEmpty(key)) continue;
                            string val = outgoing.Get(key);

                            if (key.Equals(Constants.AuthorizationHeader, StringComparison.OrdinalIgnoreCase))
                            {
                                // RestWrapper applies the Authorization header from the typed Authorization
                                // property and intentionally ignores a raw "Authorization" entry in Headers.
                                // Route it through Authorization.Raw so the client's credentials are forwarded
                                // to the origin verbatim, preserving any scheme (Bearer, Basic, or custom).
                                req.Authorization.Raw = val;
                            }
                            else
                            {
                                req.Headers.Add(key, val);
                            }
                        }

                        #region Log-Request-Body

                        if (ep.LogRequestBody || origin.LogRequestBody)
                        {
                            if (ctx.Request.ChunkedTransfer)
                            {
                                _Logging.Debug(_Header + "request body logging skipped for chunked transfer request");
                            }
                            else if (ctx.Request.DataAsBytes != null)
                            {
                                _Logging.Debug(
                                    _Header
                                    + "request body (" + ctx.Request.DataAsBytes.Length + " bytes): "
                                    + Environment.NewLine
                                    + Encoding.UTF8.GetString(ctx.Request.DataAsBytes));
                            }

                            _Logging.Debug(_Header + "using content-type: " + req.ContentType);
                        }

                        #endregion

                        #region Send-Request

                        _Logging.Debug(_Header + "request transfer encoding: " + ctx.Request.Headers.Get("Transfer-Encoding") + ", chunked: " + ctx.Request.ChunkedTransfer);

                        if (ctx.Request.ChunkedTransfer)
                        {
                            #region Chunked-Transfer-Request

                            if (!String.IsNullOrEmpty(ctx.Request.ContentType))
                                req.ContentType = ctx.Request.ContentType;
                            else
                                req.ContentType = Constants.BinaryContentType;

                            req.ChunkedTransfer = true;

                            _Logging.Debug(_Header + "forwarding chunked request to " + origin.Identifier);

                            if (TryExtractChunkedPayload(ctx.Request.DataAsBytes, out byte[] normalizedPayload))
                            {
                                _Logging.Debug(_Header + "forwarding normalized buffered chunked payload: " + normalizedPayload.Length + " bytes");
                                resp = await req.SendChunkAsync(normalizedPayload, true, sendToken).ConfigureAwait(false);
                            }
                            else if (ctx.Request.DataAsBytes != null && ctx.Request.DataAsBytes.Length > 0)
                            {
                                _Logging.Debug(_Header + "forwarding buffered chunked request as a single chunk: " + ctx.Request.DataAsBytes.Length + " bytes");
                                resp = await req.SendChunkAsync(ctx.Request.DataAsBytes, true, sendToken).ConfigureAwait(false);
                            }
                            else
                            {
                                bool finalChunk = false;
                                while (!finalChunk)
                                {
                                    Chunk chunk = await ctx.Request.ReadChunk().ConfigureAwait(false);
                                    finalChunk = (chunk != null && chunk.IsFinal);

                                    _Logging.Debug(_Header + "forwarding streamed chunk: " + chunk?.Length + " bytes, final: " + finalChunk);

                                    if (chunk != null && chunk.Length > 0)
                                    {
                                        resp = await req.SendChunkAsync(chunk.Data, finalChunk, sendToken).ConfigureAwait(false);
                                    }
                                    else if (finalChunk)
                                    {
                                        resp = await req.SendChunkAsync(Array.Empty<byte>(), true, sendToken).ConfigureAwait(false);
                                    }
                                }
                            }

                            #endregion
                        }
                        else if (ctx.Request.DataAsBytes != null && ctx.Request.DataAsBytes.Length > 0)
                        {
                            #region With-Data

                            if (!String.IsNullOrEmpty(ctx.Request.ContentType))
                                req.ContentType = ctx.Request.ContentType;
                            else
                                req.ContentType = Constants.BinaryContentType;

                            resp = await req.SendAsync(ctx.Request.DataAsBytes, sendToken).ConfigureAwait(false);

                            #endregion
                        }
                        else
                        {
                            #region Without-Data

                            resp = await req.SendAsync(sendToken).ConfigureAwait(false);

                            #endregion
                        }

                        // Response headers arrived: stop the headers timer so it cannot interrupt body relay.
                        headersCts.CancelAfter(Timeout.Infinite);

                        #endregion

                        #region Process-Response

                        if (resp != null)
                        {
                            #region Log-Response-Body

                            if (ep.LogResponseBody || origin.LogResponseBody)
                            {
                                if (resp.ChunkedTransferEncoding)
                                {
                                    _Logging.Debug(_Header + "chunked transfer response body received");
                                }
                                else if (resp.ServerSentEvents)
                                {
                                    _Logging.Debug(_Header + "server-sent events response body received");
                                }
                                else
                                {
                                    if (resp.DataAsBytes != null && resp.DataAsBytes.Length > 0)
                                    {
                                        _Logging.Debug(
                                            _Header
                                            + "response body (" + resp.DataAsBytes.Length + " bytes) status " + resp.StatusCode + ": "
                                            + Environment.NewLine
                                            + Encoding.UTF8.GetString(resp.DataAsBytes));
                                    }
                                    else
                                    {
                                        _Logging.Debug(
                                            _Header
                                            + "response body (0 bytes) status " + resp.StatusCode);
                                    }
                                }
                            }

                            #endregion

                            // When the response is retryable and another attempt remains (and the retry budget
                            // and any upstream Retry-After permit it), do not forward it to the client; return
                            // Failed so the caller retries another origin. Streaming responses cannot be deferred.
                            bool isStreamingResponse = resp.ServerSentEvents || resp.ChunkedTransferEncoding;
                            if (!isLastAttempt
                                && !isStreamingResponse
                                && ep.RetryPolicy.IsRetryableStatus(resp.StatusCode, ep.RetryOn5xx))
                            {
                                int retryAfterMs = 0;
                                bool retryAfterAcceptable = true;
                                if (ep.RetryPolicy.RespectRetryAfter)
                                {
                                    int? requested = ParseRetryAfterMs(resp.Headers?.Get("retry-after"));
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
                                    _Logging.Debug(_Header + "deferring HTTP " + resp.StatusCode + " from origin " + origin.Identifier + " for retry of request " + requestGuid.ToString());
                                    return ProxyOutcome.Failed;
                                }
                            }

                            #region Capture-Response-Data

                            if (captureContext != null)
                            {
                                // Capture response headers
                                if (resp.Headers != null && resp.Headers.Count > 0)
                                {
                                    captureContext.ResponseHeaders = new Dictionary<string, string>();
                                    foreach (string key in resp.Headers.AllKeys)
                                    {
                                        if (!String.IsNullOrEmpty(key))
                                        {
                                            captureContext.ResponseHeaders[key] = resp.Headers.Get(key) ?? "";
                                        }
                                    }
                                }

                                // Capture response body (only for non-streaming responses)
                                if (!resp.ServerSentEvents && !resp.ChunkedTransferEncoding)
                                {
                                    captureContext.ResponseBodySize = resp.DataAsBytes?.Length ?? 0;
                                    if (resp.DataAsBytes != null && resp.DataAsBytes.Length > 0)
                                    {
                                        try
                                        {
                                            captureContext.ResponseBody = Encoding.UTF8.GetString(resp.DataAsBytes);
                                        }
                                        catch
                                        {
                                            // Binary data that can't be converted to UTF-8
                                            captureContext.ResponseBody = "[binary data: " + resp.DataAsBytes.Length + " bytes]";
                                        }
                                    }
                                }
                                else
                                {
                                    // For streaming responses, we can't capture the full body
                                    captureContext.ResponseBody = resp.ServerSentEvents
                                        ? "[server-sent events stream]"
                                        : "[chunked transfer stream]";
                                }
                            }

                            #endregion

                            #region Set-Headers

                            NameValueCollection responseHeaders = resp.Headers ?? new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                            HeaderRuleApplier.StripHopByHop(responseHeaders);
                            responseHeaders.Add(Constants.OriginServerHeader, origin.Identifier);
                            responseHeaders.Add(Constants.RequestIdHeader, requestGuid.ToString());
                            ApplyResponseDecorations(responseHeaders, facts, ep, state);

                            ctx.Response.StatusCode = resp.StatusCode;
                            ctx.Response.ContentType = resp.ContentType;
                            ctx.Response.Headers = responseHeaders;
                            ctx.Response.ChunkedTransfer = resp.ChunkedTransferEncoding;

                            #endregion

                            #region Send-Response

                            responseStarted = true;

                            if (resp.ServerSentEvents)
                            {
                                ctx.Response.ProtocolVersion = "HTTP/1.1";
                                ctx.Response.ServerSentEvents = true;

                                WatsonWebserver.Core.ServerSentEvent nextEvent = null;

                                while (true)
                                {
                                    idleCts?.CancelAfter(ep.Timeouts.IdleTimeoutMs);
                                    RestWrapper.ServerSentEvent sse = await resp.ReadEventAsync(idleCts?.Token ?? CancellationToken.None).ConfigureAwait(false);

                                    if (sse == null) break;

                                    if (nextEvent != null)
                                    {
                                        await ctx.Response.SendEvent(nextEvent, false).ConfigureAwait(false);
                                    }

                                    // RestWrapper.ReadEventAsync() may leave trailing \r in the data
                                    // Strip it before forwarding since Watson.SendEvent will add proper line endings
                                    string eventData = sse.Data;
                                    if (eventData != null)
                                    {
                                        eventData = eventData.TrimEnd('\r', '\n');
                                    }

                                    nextEvent = new WatsonWebserver.Core.ServerSentEvent
                                    {
                                        Id = sse.Id,
                                        Data = eventData,
                                        Event = sse.Event,
                                        Retry = (sse.Retry != null ? sse.Retry.ToString() : null)
                                    };
                                }

                                if (nextEvent != null)
                                {
                                    await ctx.Response.SendEvent(nextEvent, true).ConfigureAwait(false);
                                }
                            }
                            else if (resp.ChunkedTransferEncoding)
                            {
                                ChunkData nextChunk = null;

                                while (true)
                                {
                                    idleCts?.CancelAfter(ep.Timeouts.IdleTimeoutMs);
                                    ChunkData chunk = await resp.ReadChunkAsync(idleCts?.Token ?? CancellationToken.None).ConfigureAwait(false);
                                    if (chunk == null) break;

                                    if (nextChunk != null)
                                    {
                                        byte[] dataWithNewLine = AppendNewLine(nextChunk.Data);
                                        await ctx.Response.SendChunk(dataWithNewLine, false).ConfigureAwait(false);
                                    }

                                    nextChunk = chunk;
                                }

                                if (nextChunk != null)
                                {
                                    byte[] dataWithNewLine = AppendNewLine(nextChunk.Data);
                                    await ctx.Response.SendChunk(dataWithNewLine, true).ConfigureAwait(false);
                                }
                                else
                                {
                                    await ctx.Response.SendChunk(Array.Empty<byte>(), true).ConfigureAwait(false);
                                }
                            }
                            else
                            {
                                await ctx.Response.Send(resp.DataAsBytes).ConfigureAwait(false);
                            }

                            #endregion

                            return ProxyOutcome.Completed;
                        }
                        else
                        {
                            _Logging.Warn(_Header + "no response from origin " + url);
                            return ProxyOutcome.Failed;
                        }

                        #endregion
                    }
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
                        + (resp != null ? resp.StatusCode : "0") + " "
                        + "(" + ts.TotalMs + "ms)");

                    // Annotate the span with the outcome.
                    if (activity != null)
                    {
                        int spanCode = resp != null ? resp.StatusCode : 0;
                        activity.SetTag("http.response.status_code", spanCode);
                        if (resp == null || spanCode >= 500) activity.SetStatus(ActivityStatusCode.Error);
                    }

                    // Feed the outcome into passive health checking and latency-aware balancing before the
                    // response is disposed. A null response or a 5xx status counts as a failure.
                    RecordProxyOutcome(origin, ep.Identifier, resp != null ? resp.StatusCode : 0, resp != null, (double)ts.TotalMs);

                    if (resp != null) resp.Dispose();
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
