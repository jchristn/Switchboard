namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using WatsonWebserver.Core;
    using HttpMethod = WatsonWebserver.Core.HttpMethod;

    /// <summary>
    /// Endpoint actions and response rules (7.4.0): answering a request from an endpoint's <c>Respond</c> or
    /// <c>Redirect</c> settings without an origin, and replacing an origin's response with a response rule's action
    /// (<c>Respond</c>, <c>Redirect</c>, <c>Template</c>, or a single <c>Forward</c> to another origin).
    /// </summary>
    public partial class GatewayService
    {
        #region Private-Members

        // Request history tags (request_history_tags) that mark these responses.
        private const string ActionHistoryTag = "sb.action";
        private const string RuleHistoryTag = "sb.response_rule";
        private const string RuleActionHistoryTag = "sb.rule_action";
        private const string OriginStatusHistoryTag = "sb.origin_status";

        #endregion

        #region Private-Methods

        /// <summary>
        /// Answer a request with the endpoint's own action (<c>Respond</c> or <c>Redirect</c>). Runs after the endpoint's
        /// policies and before the response cache and origin selection.
        /// </summary>
        private async Task SendEndpointActionAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state, RequestCaptureContext captureContext)
        {
            EndpointActionEnum action = endpoint.Action;
            string actionName = action.ToString();
            using (Activity activity = StartGatewayActivity(ctx, "static " + endpoint.Identifier, facts.ListenerId))
            {
                bool sent;
                if (action == EndpointActionEnum.Redirect)
                {
                    RedirectResponse redirect = endpoint.Redirect;
                    if (redirect == null)
                    {
                        // Validation requires Redirect for this action; a configuration built in code may still lack it.
                        _Logging.Warn(_Header + "endpoint " + endpoint.Identifier + " has Action Redirect but no Redirect settings");
                        await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.InternalError, "The endpoint's redirect is not configured", captureContext, policy: TelemetryLabels.Policy.RedirectInvalid).ConfigureAwait(false);
                        return;
                    }
                    sent = await SendRedirectAsync(ctx, facts, endpoint, state, captureContext, redirect, Switchboard.Core.Models.Analytics.ResponseSourceEnum.Static).ConfigureAwait(false);
                }
                else
                {
                    StaticResponse respond = endpoint.Respond ?? new StaticResponse();
                    await SendStaticResponseAsync(ctx, facts, endpoint, state, captureContext, respond, respond.StatusCode, Switchboard.Core.Models.Analytics.ResponseSourceEnum.Static).ConfigureAwait(false);
                    sent = true;
                }

                if (!sent) return;
                int status = ctx.Response.StatusCode;
                SwitchboardTelemetry.RecordStaticResponse(endpoint.Identifier, actionName, status);
                CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.StaticResponses, facts, endpoint.Identifier);
                AddHistoryTag(captureContext, ActionHistoryTag, actionName);
                if (activity != null)
                {
                    activity.SetTag("switchboard.endpoint", endpoint.Identifier);
                    activity.SetTag("switchboard.endpoint.action", actionName);
                    activity.SetTag("http.request.method", ctx.Request.Method.ToString());
                    activity.SetTag("http.response.status_code", status);
                    if (!String.IsNullOrEmpty(facts.RequestId)) activity.SetTag("switchboard.request_id", facts.RequestId);
                }
            }
        }

        /// <summary>
        /// Send a <see cref="StaticResponse"/>: templated headers and body, then the endpoint's response decorations.
        /// </summary>
        private async Task SendStaticResponseAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state, RequestCaptureContext captureContext, StaticResponse respond, int status, Switchboard.Core.Models.Analytics.ResponseSourceEnum source)
        {
            Dictionary<string, string> variables = StaticResponseRenderer.Variables(facts, status);
            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            foreach (KeyValuePair<string, string> h in respond.Headers)
            {
                if (String.IsNullOrEmpty(h.Key) || !PolicyValidator.IsToken(h.Key) || HeaderRuleApplier.IsProtected(h.Key)) continue;
                if (String.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                headers.Set(h.Key, StaticResponseRenderer.RenderHeaderValue(h.Value, facts, variables));
            }

            string body = StaticResponseRenderer.RenderBody(respond.Body, respond.ContentType, facts, variables);
            byte[] bytes = body.Length > 0 ? Encoding.UTF8.GetBytes(body) : Array.Empty<byte>();
            await SendGeneratedAsync(ctx, facts, endpoint, state, captureContext, status, bytes.Length > 0 || respond.Body != null ? respond.ContentType : null, bytes, headers, source).ConfigureAwait(false);
        }

        /// <summary>
        /// Send a <see cref="RedirectResponse"/> with no body. A location that cannot be built is answered with 500 and
        /// false is returned.
        /// </summary>
        private async Task<bool> SendRedirectAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state, RequestCaptureContext captureContext, RedirectResponse redirect, Switchboard.Core.Models.Analytics.ResponseSourceEnum source)
        {
            Dictionary<string, string> variables = StaticResponseRenderer.Variables(facts, redirect.StatusCode);
            if (!StaticResponseRenderer.TryBuildLocation(redirect, facts, ctx.Request.Query?.Querystring, variables, out string location, out string error))
            {
                _Logging.Warn(_Header + "redirect location of endpoint " + endpoint.Identifier + " could not be built for request " + facts.RequestId + ": " + error);
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.InternalError, "The redirect location could not be built", captureContext, captureMessage: "Redirect location could not be built: " + error, policy: TelemetryLabels.Policy.RedirectInvalid).ConfigureAwait(false);
                return false;
            }

            int status = redirect.StatusCode;
            if (status != 301 && status != 302 && status != 303 && status != 307 && status != 308) status = 302;
            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            headers.Set("Location", location);
            await SendGeneratedAsync(ctx, facts, endpoint, state, captureContext, status, null, Array.Empty<byte>(), headers, source).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// Send a response Switchboard generated for an endpoint action or a response rule: <c>x-sb-request-id</c>, the
        /// endpoint's response decorations (CORS, rate limit headers, affinity cookie, response header rules), and
        /// compression; HEAD gets the headers and the length only.
        /// </summary>
        private async Task SendGeneratedAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state, RequestCaptureContext captureContext, int status, string contentType, byte[] body, NameValueCollection headers, Switchboard.Core.Models.Analytics.ResponseSourceEnum source)
        {
            if (ctx.Response.ResponseSent) return;
            facts.AnalyticsMarks.Source = source;

            headers.Set(Constants.RequestIdHeader, facts.RequestId);
            ApplyResponseDecorations(headers, facts, endpoint, state);

            bool isHead = ctx.Request.Method == HttpMethod.HEAD;
            if (status == 204 || status == 304) body = Array.Empty<byte>();
            long declaredLength = body.Length;
            byte[] original = body;

            if (body.Length > 0)
            {
                CompressionDecision compression = ResponseCompressor.Decide(
                    endpoint.Compression,
                    ctx.Request.Method.ToString(),
                    status,
                    contentType,
                    headers,
                    ctx.Request.Headers?.Get("Accept-Encoding"),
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
            }

            if (captureContext != null)
            {
                captureContext.StatusCode = status;
                captureContext.ResponseBodySize = declaredLength;
                captureContext.ResponseHeaders = new Dictionary<string, string>();
                foreach (string key in headers.AllKeys)
                {
                    if (!String.IsNullOrEmpty(key)) captureContext.ResponseHeaders[key] = headers.Get(key) ?? "";
                }
                if (contentType != null) captureContext.ResponseHeaders["Content-Type"] = contentType;
                captureContext.ResponseBody = declaredLength > 0 ? DescribeBodyForCapture(original) : null;
                captureContext.ErrorMessage = null;
            }

            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = contentType;
            ctx.Response.Headers = headers;
            ctx.Response.ServerSentEvents = false;
            ctx.Response.ChunkedTransfer = false;
            facts.AnalyticsMarks.BytesOut = isHead ? 0 : body.Length;
            facts.AnalyticsMarks.FirstByteTicks = Stopwatch.GetTimestamp();
            // Watson frames a HEAD response without its body, keeping the Content-Length the GET would have.
            await ctx.Response.Send(body).ConfigureAwait(false);
        }

        /// <summary>
        /// The response rule that applies to an origin response, or -1. Rules are not evaluated for a forwarded request
        /// (so a forward never loops), for gRPC, or for the 304 that confirms a stale cache entry. A <c>Forward</c> rule
        /// is passed over when the request body was streamed (it cannot be sent again).
        /// </summary>
        private static int FindResponseRule(ApiEndpoint endpoint, ProxyAttemptState state, bool grpc, bool bodyStreamed, int statusCode, string contentType, NameValueCollection originHeaders)
        {
            List<ResponseRule> rules = endpoint.ResponseRules;
            if (rules.Count == 0 || state.Forwarded || grpc) return -1;
            if (statusCode == 304 && state.Cache != null && state.Cache.Stale != null) return -1;

            NameValueCollection view = originHeaders;
            foreach (ResponseRule r in rules)
            {
                if (r?.Match?.Header != null && String.Equals(r.Match.Header, "Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    // Content-Type is kept apart from the relayed headers; a rule may still match on it.
                    view = new NameValueCollection(originHeaders);
                    if (contentType != null) view.Set("Content-Type", contentType);
                    break;
                }
            }
            return ResponseRuleEvaluator.FindMatch(rules, statusCode, view, r => bodyStreamed && r.Action == ResponseRuleActionEnum.Forward);
        }

        /// <summary>
        /// Note an origin response replaced by a response rule: telemetry, the analytics counter (against the origin), the
        /// span, the request history tags, and a log line.
        /// </summary>
        private void NoteResponseRuleMatch(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, OriginServer origin, ResponseRule rule, int index, int originStatus, RequestCaptureContext captureContext, Activity activity)
        {
            string label = rule.LabelAt(index);
            string action = rule.Action.ToString();
            SwitchboardTelemetry.RecordResponseRule(endpoint.Identifier, label, action, originStatus);
            CountAnalytics(Switchboard.Core.Analytics.AnalyticsCounterNames.ResponseRuleMatches, facts, endpoint.Identifier, OriginKey(origin));
            if (activity != null)
            {
                activity.SetTag("switchboard.response_rule", label);
                activity.SetTag("switchboard.response_rule.action", action);
                activity.SetTag("switchboard.response_rule.origin_status", originStatus);
            }
            AddHistoryTag(captureContext, RuleHistoryTag, label);
            AddHistoryTag(captureContext, RuleActionHistoryTag, action);
            AddHistoryTag(captureContext, OriginStatusHistoryTag, originStatus.ToString(CultureInfo.InvariantCulture));
            _Logging.Debug(_Header + "response rule " + label + " (" + action + ") replaced HTTP " + originStatus + " from origin " + origin.Identifier
                + " on endpoint " + endpoint.Identifier + " for request " + facts.RequestId);
        }

        /// <summary>
        /// Answer with a response rule's Respond, Redirect, or Template action in place of the origin's response.
        /// </summary>
        private async Task SendResponseRuleAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state, RequestCaptureContext captureContext, ResponseRule rule, int originStatus)
        {
            Switchboard.Core.Models.Analytics.ResponseSourceEnum source = Switchboard.Core.Models.Analytics.ResponseSourceEnum.Intercepted;
            switch (rule.Action)
            {
                case ResponseRuleActionEnum.Redirect:
                    if (rule.Redirect != null)
                    {
                        await SendRedirectAsync(ctx, facts, endpoint, state, captureContext, rule.Redirect, source).ConfigureAwait(false);
                        return;
                    }
                    break;
                case ResponseRuleActionEnum.Template:
                    int templateStatus = rule.Template != null && rule.Template.StatusCode > 0 ? rule.Template.StatusCode : originStatus;
                    if (templateStatus < 400 || templateStatus > 599) templateStatus = 502;
                    Switchboard.Core.ApiErrorResponse error = new Switchboard.Core.ApiErrorResponse(ErrorFor(templateStatus), null, null);
                    RenderedResponse rendered = ErrorResponseRenderer.Render(error, templateStatus, _Settings.ErrorResponses, facts, e => _Serializer.SerializeJson(e, true));
                    await SendGeneratedAsync(ctx, facts, endpoint, state, captureContext, rendered.StatusCode, rendered.ContentType, Encoding.UTF8.GetBytes(rendered.Body ?? ""), new NameValueCollection(StringComparer.InvariantCultureIgnoreCase), source).ConfigureAwait(false);
                    return;
            }

            StaticResponse respond = rule.Respond ?? new StaticResponse();
            Dictionary<string, string> variables = StaticResponseRenderer.Variables(facts, originStatus);
            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            foreach (KeyValuePair<string, string> h in respond.Headers)
            {
                if (String.IsNullOrEmpty(h.Key) || !PolicyValidator.IsToken(h.Key) || HeaderRuleApplier.IsProtected(h.Key)) continue;
                if (String.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                headers.Set(h.Key, StaticResponseRenderer.RenderHeaderValue(h.Value, facts, variables));
            }
            string body = StaticResponseRenderer.RenderBody(respond.Body, respond.ContentType, facts, variables);
            byte[] bytes = body.Length > 0 ? Encoding.UTF8.GetBytes(body) : Array.Empty<byte>();
            await SendGeneratedAsync(ctx, facts, endpoint, state, captureContext, respond.StatusCode, bytes.Length > 0 || respond.Body != null ? respond.ContentType : null, bytes, headers, source).ConfigureAwait(false);
        }

        /// <summary>
        /// Send the request once more, to a response rule's forward origin, and relay its response. Returns when the
        /// request has been answered (by the forward origin, a stale cache entry, or an error).
        /// </summary>
        private async Task ForwardForResponseRuleAsync(Guid requestGuid, HttpContextBase ctx, MatchingApiEndpoint match, AuthContext authContext, RequestFacts facts, ProxyAttemptState state, RequestCaptureContext captureContext)
        {
            ApiEndpoint endpoint = match.Endpoint;
            ResponseRule rule = state.PendingForward;
            int ruleIndex = state.PendingForwardIndex;
            state.PendingForward = null;
            string targetId = rule.Forward?.Origin;

            OriginServer configured = FindForwardOrigin(targetId);
            OriginServer target = configured == null ? null : OriginSelector.AvailableForwardTarget(configured, DateTime.UtcNow);
            if (target == null)
            {
                await SendForwardUnavailableAsync(configured == null ? ", which does not exist" : ", which is unavailable").ConfigureAwait(false);
                return;
            }

            state.ForwardPathAndQuery = null;
            if (rule.Forward.Path != null)
            {
                Dictionary<string, string> variables = StaticResponseRenderer.Variables(facts, state.PendingForwardOriginStatus);
                if (!StaticResponseRenderer.TryBuildPath(rule.Forward.Path, facts, OriginQuery(ctx, endpoint, facts), variables, out string pathAndQuery))
                {
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadGateway, "The fallback path for this response could not be built", captureContext, captureMessage: "Response rule forward path could not be built", policy: TelemetryLabels.Policy.ResponseRuleForwardFailed).ConfigureAwait(false);
                    return;
                }
                state.ForwardPathAndQuery = pathAndQuery;
            }

            // The forwarded response is the fallback for this request, not the answer for its URL: never stored, never
            // revalidated with the stored validators. stale-if-error still applies.
            state.Forwarded = true;
            if (state.Cache != null) state.Cache.Bypass = true;
            facts.OriginId = target.Identifier;
            if (captureContext != null)
            {
                captureContext.OriginIdentifier = target.Identifier;
                captureContext.Origin = target;
            }

            Interlocked.Increment(ref target.PendingRequests);
            if (!OriginSelector.MayStart(target, SelectionReasonEnum.None, 0, DateTime.UtcNow))
            {
                // A drain started after the origin was chosen.
                Interlocked.Decrement(ref target.PendingRequests);
                await SendForwardUnavailableAsync(", which is draining").ConfigureAwait(false);
                return;
            }

            async Task SendForwardUnavailableAsync(string why)
            {
                _Logging.Warn(_Header + "response rule " + rule.LabelAt(ruleIndex) + " on endpoint " + endpoint.Identifier + " forwards to origin " + targetId
                    + why + "; request " + requestGuid.ToString());
                if (await TryServeStaleOnErrorAsync(ctx, facts, endpoint, captureContext, requestGuid, state, "forward origin unavailable").ConfigureAwait(false)) return;
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadGateway, "The fallback origin for this response is unavailable", captureContext, captureMessage: "Response rule forward origin unavailable", policy: TelemetryLabels.Policy.ResponseRuleForwardFailed).ConfigureAwait(false);
            }

            state.TimeoutPhase = null;
            state.RequestNotSent = false;
            ProxyOutcome outcome = await ProxyRequest(requestGuid, ctx, match, target, authContext, facts, state, captureContext, true, 0, null).ConfigureAwait(false);
            facts.AnalyticsMarks.Source = Switchboard.Core.Models.Analytics.ResponseSourceEnum.Intercepted;

            if (outcome == ProxyOutcome.Completed) return;
            if (outcome == ProxyOutcome.ClientDisconnected || (outcome == ProxyOutcome.FailedResponseStarted && (ctx.Response.ResponseStarted || ctx.Response.ResponseSent)))
            {
                facts.AnalyticsMarks.ClientAbortStatus = ctx.Response.ResponseStarted ? ctx.Response.StatusCode : 499;
                if (captureContext != null)
                {
                    captureContext.StatusCode = facts.AnalyticsMarks.ClientAbortStatus;
                    captureContext.ErrorMessage = outcome == ProxyOutcome.ClientDisconnected ? "Client disconnected" : "Forwarded response failed after response started";
                }
                AbortClientConnection(ctx);
                return;
            }

            ctx.Response.ChunkedTransfer = false;
            ctx.Response.ServerSentEvents = false;
            if (await TryServeStaleOnErrorAsync(ctx, facts, endpoint, captureContext, requestGuid, state, "forward " + (state.TimeoutPhase != null ? state.TimeoutPhase + " timeout" : "failed")).ConfigureAwait(false)) return;
            if (state.TimeoutPhase != null)
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "Origin " + state.TimeoutPhase.Replace('_', ' ') + " timeout", captureContext, captureMessage: "Response rule forward " + state.TimeoutPhase + " timeout", policy: TelemetryLabels.Policy.Timeout).ConfigureAwait(false);
            else
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadGateway, "The fallback origin for this response did not answer", captureContext, captureMessage: "No response from response rule forward origin", policy: TelemetryLabels.Policy.ResponseRuleForwardFailed).ConfigureAwait(false);
        }

        // The configured top-level origin with an identifier (a forward names an origin, not a DNS instance), or null.
        private OriginServer FindForwardOrigin(string identifier)
        {
            List<OriginServer> origins = _Settings.Origins;
            if (origins == null || String.IsNullOrEmpty(identifier)) return null;
            try
            {
                foreach (OriginServer origin in origins)
                {
                    if (origin != null && origin.Type == OriginTypeEnum.Http && String.Equals(origin.Identifier, identifier, StringComparison.Ordinal)) return origin;
                }
            }
            catch (InvalidOperationException)
            {
                // The list changed under a reload.
            }
            return null;
        }

        // Add a request history tag when the record has room (GatewayDecision.MaxHistoryTags); the decision's own tags win.
        private static void AddHistoryTag(RequestCaptureContext captureContext, string key, string value)
        {
            if (captureContext == null) return;
            captureContext.Tags ??= new Dictionary<string, string>(StringComparer.Ordinal);
            if (captureContext.Tags.ContainsKey(key) || captureContext.Tags.Count >= GatewayDecision.MaxHistoryTags) return;
            if (value != null && value.Length > GatewayDecision.MaxHistoryTagValueLength) value = value.Substring(0, GatewayDecision.MaxHistoryTagValueLength);
            captureContext.Tags[key] = value ?? "";
        }

        // The error a status is rendered as by the Template action (its standard body names the error).
        private static ApiErrorEnum ErrorFor(int status)
        {
            switch (status)
            {
                case 400: return ApiErrorEnum.BadRequest;
                case 401: return ApiErrorEnum.AuthenticationFailed;
                case 403: return ApiErrorEnum.Forbidden;
                case 404: return ApiErrorEnum.NotFound;
                case 409: return ApiErrorEnum.Conflict;
                case 413: return ApiErrorEnum.TooLarge;
                case 429: return ApiErrorEnum.SlowDown;
                case 502: return ApiErrorEnum.BadGateway;
                case 503: return ApiErrorEnum.ServiceUnavailable;
                case 504: return ApiErrorEnum.GatewayTimeout;
                case 505: return ApiErrorEnum.UnsupportedHttpVersion;
                default: return status < 500 ? ApiErrorEnum.BadRequest : ApiErrorEnum.InternalError;
            }
        }

        #endregion
    }
}
