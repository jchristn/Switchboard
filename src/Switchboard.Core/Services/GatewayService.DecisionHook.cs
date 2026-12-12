namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using WatsonWebserver.Core;
    using HttpMethod = WatsonWebserver.Core.HttpMethod;
    using SwitchboardAuthenticationResultEnum = Switchboard.Core.AuthenticationResultEnum;
    using SwitchboardAuthorizationResultEnum = Switchboard.Core.AuthorizationResultEnum;

    /// <summary>
    /// The decision hook (<see cref="SwitchboardCallbacks.DecideRequest"/> or a <see cref="SwitchboardCallbacks.DecisionHandlers"/>
    /// entry, plan items E3, E4, and SB-4): reading the request
    /// body for the hook when the endpoint opts in, running the hook with a timeout, failing closed, answering
    /// <see cref="GatewayDecisionKindEnum.Respond"/> decisions, and applying <see cref="GatewayDecisionKindEnum.Continue"/>
    /// decisions to the request sent to the origin.
    /// </summary>
    public partial class GatewayService
    {
        #region Private-Methods

        /// <summary>
        /// Run the decision hook for a request. Returns the validated decision when the request goes on
        /// (<see cref="GatewayDecisionKindEnum.Continue"/>), or null when the request has been answered: by a
        /// <see cref="GatewayDecisionKindEnum.Respond"/> decision, or with 503 (no hook assigned), 504 (timeout), or 500
        /// (exception, null, or invalid decision). History tags and body capture apply in both cases. With an endpoint and
        /// <paramref name="state"/>, the body is first read for the hook as <see cref="PrepareDecisionBodyAsync"/> describes,
        /// which may also answer the request (400 or 413 for a compressed body, or a client that went away).
        /// </summary>
        private async Task<GatewayDecision> RunDecisionHookAsync(
            HttpContextBase ctx,
            RequestFacts facts,
            ApiEndpoint endpoint,
            string handlerKey,
            AuthContext legacyAuth,
            RequestCaptureContext captureContext,
            SwitchboardCallbacks callbacks,
            ProxyAttemptState state)
        {
            string endpointId = endpoint?.Identifier;
            // SB-4: the DecisionHandlers entry under the endpoint's key, else DecideRequest; read once for this request.
            Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>> decide = callbacks?.ResolveDecision(handlerKey);

            if (decide == null)
            {
                // D2: the endpoint names a handler this process does not have.
                _Logging.Warn(_Header + "endpoint " + endpointId + " names decision handler '" + handlerKey + "' but no DecisionHandlers entry or DecideRequest callback is assigned; answering 503 for request " + facts.RequestId);
                HookTelemetry.End(null, HookTelemetry.HookName.Decision, HookTelemetry.Outcome.NotRegistered, -1, HookTelemetry.Reason.NotRegistered);
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "The request handler for this endpoint is not available", captureContext, captureMessage: "Decision handler not registered", policy: TelemetryLabels.Policy.HookNotRegistered).ConfigureAwait(false);
                return null;
            }

            // E4: read the body for the hook before its timeout starts; reading is bounded by the client, not the hook.
            GatewayBodyStateEnum bodyState = HasRequestBody(ctx) ? GatewayBodyStateEnum.Streamed : GatewayBodyStateEnum.None;
            if (endpoint != null && state != null && bodyState != GatewayBodyStateEnum.None)
            {
                GatewayBodyStateEnum? prepared = await PrepareDecisionBodyAsync(ctx, facts, endpoint, state, captureContext).ConfigureAwait(false);
                if (prepared == null) return null;
                bodyState = prepared.Value;
            }

            int timeoutMs = endpoint?.Hooks.DecisionTimeoutMs ?? callbacks.HookTimeoutMs;
            CancellationToken clientToken = ClientToken(ctx);
            Activity activity = HookTelemetry.Start(HookTelemetry.HookName.Decision, endpointId);
            GatewayDecisionContext context = BuildDecisionContext(ctx, facts, endpoint, handlerKey, legacyAuth, activity, bodyState, state);

            long started = Stopwatch.GetTimestamp();
            GatewayDecision decision = null;
            string failure = null;

            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(clientToken))
            {
                cts.CancelAfter(timeoutMs);
                try
                {
                    // WaitAsync enforces the timeout even when the hook ignores its token.
                    decision = await decide(context, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    failure = clientToken.IsCancellationRequested ? HookTelemetry.Reason.Cancelled : HookTelemetry.Reason.Timeout;
                }
                catch (Exception e)
                {
                    // D4: the request ID and the exception type only; the message may carry what the hook saw.
                    _Logging.Warn(_Header + "decision hook threw " + e.GetType().Name + " for request " + facts.RequestId + " on endpoint " + (endpointId ?? "(none)"));
                    failure = HookTelemetry.Reason.Exception;
                }
            }

            double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;

            // E5: the transforms a decision asks for are read once, now, with the rest of this callback set. SB-4: each is
            // resolved by the endpoint's handler key (the keyed entry, else the single delegate); a keyed registry added
            // later resolves here the same way and is carried in ResponseTransformPlan.
            Func<GatewayResponseContext, CancellationToken, Task> transformResponse = null;
            Func<GatewayEventStreamContext, CancellationToken, Task> transformEvent = null;
            Func<GatewayResponseChunkContext, CancellationToken, Task> transformChunk = null;
            List<GatewayResponseModeRule> modeRules = null;
            // SB-12: the request body filter, resolved the same way.
            Func<GatewayRequestBodyContext, Stream, Stream> bodyFilter = null;

            if (failure == null)
            {
                List<string> problems = decision == null ? new List<string> { "The hook returned no decision." } : decision.Validate(endpoint?.PreservePathDotSegments ?? false);
                if (decision != null && decision.ReplacementBody != null && context.BodyState != GatewayBodyStateEnum.Buffered)
                    problems.Add("ReplaceBody needs a request body the hook saw (BodyState Buffered).");
                if (decision != null && decision.Kind == GatewayDecisionKindEnum.Continue && decision.ResponseMode != GatewayResponseModeEnum.None)
                {
                    transformResponse = callbacks.ResolveResponseTransform(handlerKey);
                    transformEvent = callbacks.ResolveEventTransform(handlerKey);
                    transformChunk = callbacks.ResolveChunkTransform(handlerKey);
                    if (decision.ResponseMode == GatewayResponseModeEnum.ByContentType)
                    {
                        // SB-2: the decision's rules, else the endpoint's, else the defaults; every delegate a rule could
                        // need must be assigned now, because the mode is only known when the origin answers.
                        modeRules = EffectiveModeRules(decision, endpoint);
                        if (decision.ResponseModeRules == null) problems.AddRange(GatewayResponseModeRule.Validate(modeRules, "Hooks.ResponseModeRules"));
                        foreach (GatewayResponseModeEnum ruleMode in modeRules.Where(r => r != null).Select(r => r.Mode).Distinct())
                            CheckTransformDelegate(problems, ruleMode, "A ResponseModeRules rule with mode ", transformResponse, transformEvent, transformChunk);
                    }
                    else
                    {
                        CheckTransformDelegate(problems, decision.ResponseMode, "ResponseMode ", transformResponse, transformEvent, transformChunk);
                    }
                }
                if (decision != null && endpoint != null && decision.Kind == GatewayDecisionKindEnum.Continue && decision.RequestBodyFilterMode != GatewayRequestBodyFilterModeEnum.None)
                {
                    // Fail closed: a verifier that is silently skipped is worse than a refused request.
                    bodyFilter = callbacks.ResolveRequestBodyFilter(handlerKey);
                    CheckRequestBodyFilter(problems, ctx, endpoint, bodyFilter);
                }
                if (problems.Count > 0)
                {
                    _Logging.Warn(_Header + "decision hook returned an invalid decision for request " + facts.RequestId + " on endpoint " + (endpointId ?? "(none)") + ": " + String.Join(" ", problems));
                    failure = HookTelemetry.Reason.InvalidDecision;
                }
            }

            if (failure == HookTelemetry.Reason.Cancelled)
            {
                // The client went away while the hook ran: nobody is left to answer. Recorded like any other client
                // disconnect (499, error category client_disconnected), not as a hook failure or a 500.
                HookTelemetry.End(activity, HookTelemetry.HookName.Decision, HookTelemetry.Outcome.Cancelled, seconds, null);
                _Logging.Debug(_Header + "client went away while the decision hook ran for request " + facts.RequestId + " on endpoint " + (endpointId ?? "(none)"));
                facts.AnalyticsMarks.ClientAbortStatus = 499;
                if (captureContext != null)
                {
                    captureContext.StatusCode = 499;
                    captureContext.ErrorMessage = "Client disconnected";
                }
                AbortClientConnection(ctx);
                return null;
            }

            if (failure != null)
            {
                bool timedOut = failure == HookTelemetry.Reason.Timeout;
                HookTelemetry.End(activity, HookTelemetry.HookName.Decision, timedOut ? HookTelemetry.Outcome.Timeout : HookTelemetry.Outcome.Error, seconds, failure);
                if (timedOut)
                {
                    _Logging.Warn(_Header + "decision hook did not finish within " + timeoutMs + " ms for request " + facts.RequestId + " on endpoint " + (endpointId ?? "(none)"));
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "The request could not be decided in time", captureContext, captureMessage: "Decision hook timeout", policy: TelemetryLabels.Policy.HookTimeout).ConfigureAwait(false);
                }
                else
                {
                    await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.InternalError, null, captureContext, captureMessage: "Decision hook failed", policy: TelemetryLabels.Policy.HookError).ConfigureAwait(false);
                }
                return null;
            }

            bool respond = decision.Kind == GatewayDecisionKindEnum.Respond;
            HookTelemetry.End(activity, HookTelemetry.HookName.Decision, respond ? HookTelemetry.Outcome.Respond : HookTelemetry.Outcome.Continue, seconds, null);
            ApplyDecisionToCapture(decision, captureContext);

            if (respond)
            {
                facts.RespondDecision = decision;
                await SendDecisionResponseAsync(ctx, facts, endpoint, decision, captureContext).ConfigureAwait(false);
                return null;
            }

            if (endpoint != null && decision.ResponseMode != GatewayResponseModeEnum.None)
            {
                facts.ResponseTransform = new ResponseTransformPlan
                {
                    Mode = decision.ResponseMode,
                    EffectiveMode = decision.ResponseMode,
                    Rules = modeRules,
                    LimitBytes = decision.ResponseBufferLimitBytes,
                    ItemLimitBytes = decision.StreamItemLimitBytes ?? decision.ResponseBufferLimitBytes,
                    ChunkFraming = decision.ChunkFraming,
                    NotifyStreamEnd = decision.NotifyStreamEnd,
                    BufferUnknownLength = decision.BufferUnknownLength,
                    OnUnbufferable = decision.OnUnbufferableResponse,
                    TransformResponse = transformResponse,
                    TransformEvent = transformEvent,
                    TransformChunk = transformChunk,
                    TimeoutMs = callbacks.HookTimeoutMs,
                    HandlerKey = handlerKey,
                    State = decision.State
                };
            }

            if (endpoint != null && decision.RequestBodyFilterMode != GatewayRequestBodyFilterModeEnum.None && HasRequestBody(ctx))
            {
                facts.RequestBodyFilter = new RequestBodyFilterPlan
                {
                    Mode = decision.RequestBodyFilterMode,
                    Filter = bodyFilter,
                    HandlerKey = handlerKey,
                    State = decision.State,
                    TimeoutMs = callbacks.HookTimeoutMs
                };
            }

            return decision;
        }

        /// <summary>
        /// The rules of a <see cref="GatewayResponseModeEnum.ByContentType"/> decision (plan item SB-2): its own
        /// <see cref="GatewayDecision.ResponseModeRules"/>, else the endpoint's <c>Hooks.ResponseModeRules</c> when not empty,
        /// else <see cref="GatewayResponseModeRule.Defaults"/>. Copied, so a later change to either list never half-applies.
        /// </summary>
        private static List<GatewayResponseModeRule> EffectiveModeRules(GatewayDecision decision, ApiEndpoint endpoint)
        {
            List<GatewayResponseModeRule> source = decision.ResponseModeRules;
            if (source == null)
            {
                List<GatewayResponseModeRule> endpointRules = endpoint?.Hooks?.ResponseModeRules;
                source = endpointRules != null && endpointRules.Count > 0 ? endpointRules : GatewayResponseModeRule.Defaults();
            }
            return source.Select(r => r == null ? null : new GatewayResponseModeRule(r.ContentType, r.Mode)).ToList();
        }

        /// <summary>
        /// Add a problem when the delegate a response mode needs is not assigned: the response transform for
        /// <c>HeadersOnly</c> and <c>Buffered</c>, the event transform for <c>EventStream</c>, the chunk transform for
        /// <c>Stream</c>.
        /// </summary>
        private static void CheckTransformDelegate(
            List<string> problems,
            GatewayResponseModeEnum mode,
            string prefix,
            Func<GatewayResponseContext, CancellationToken, Task> transformResponse,
            Func<GatewayEventStreamContext, CancellationToken, Task> transformEvent,
            Func<GatewayResponseChunkContext, CancellationToken, Task> transformChunk)
        {
            if ((mode == GatewayResponseModeEnum.HeadersOnly || mode == GatewayResponseModeEnum.Buffered) && transformResponse == null)
                problems.Add(prefix + mode + " needs Callbacks.TransformResponse or a Callbacks.ResponseTransforms entry for the handler key, and neither is assigned.");
            else if (mode == GatewayResponseModeEnum.EventStream && transformEvent == null)
                problems.Add(prefix + "EventStream needs Callbacks.TransformEvent or a Callbacks.EventTransforms entry for the handler key, and neither is assigned.");
            else if (mode == GatewayResponseModeEnum.Stream && transformChunk == null)
                problems.Add(prefix + "Stream needs Callbacks.TransformChunk or a Callbacks.ChunkTransforms entry for the handler key, and neither is assigned.");
        }

        /// <summary>
        /// Read the request body for the decision hook (plan item E4, D5) when the endpoint opts in with
        /// <c>Hooks.DecisionBodyLimitBytes</c> and the route matches <c>Hooks.DecisionBodyRoutes</c> (empty: every route),
        /// and report what the hook can see:
        /// <list type="bullet">
        /// <item><see cref="GatewayBodyStateEnum.Streamed"/>: gRPC, an HTTP/1.1 chunked body (unless
        /// <c>Hooks.DecisionBodyBufferUnknownLength</c>, see <see cref="ReadUnknownLengthDecisionBodyAsync"/>), a WebSocket
        /// upgrade, an endpoint that buffers nothing for the hook, or a route outside <c>DecisionBodyRoutes</c>. Nothing is
        /// read.</item>
        /// <item><see cref="GatewayBodyStateEnum.OverBudget"/>: the body fits the limit but not the hook buffer budget
        /// (SB-5); nothing is read.</item>
        /// <item><see cref="GatewayBodyStateEnum.TooLarge"/>: a declared (or, for HTTP/2 and HTTP/3, already read) length
        /// over the limit or over <c>MaxRequestBodySize</c>, or a decoded body over the limit. Nothing more is read; the
        /// 413 step after the hook still answers a body over <c>MaxRequestBodySize</c>.</item>
        /// <item><see cref="GatewayBodyStateEnum.Buffered"/>: the body is in memory. A body that pre-routing already read
        /// (HTTP/2 and HTTP/3, <see cref="BufferRequestBodyAsync(HttpContextBase)"/>) is used as is; any other is read once
        /// with the web server's <c>ReadBodyAsync</c>, which marks it buffered for the rest of the pipeline, so it is sent
        /// from memory and may be retried. With <c>Compression.DecompressRequests</c> it is decoded here, before the hook,
        /// into <see cref="ProxyAttemptState.DecodedRequestBody"/>.</item>
        /// </list>
        /// Returns null when the request has been answered (a body that cannot be decoded or decodes past the limit, or a
        /// client that went away while sending it).
        /// </summary>
        private async Task<GatewayBodyStateEnum?> PrepareDecisionBodyAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state, RequestCaptureContext captureContext)
        {
            EndpointHooksPolicy hooks = endpoint.Hooks;
            long limit = hooks.DecisionBodyLimitBytes;
            if (limit <= 0 || IsGrpcRequest(ctx)) return GatewayBodyStateEnum.Streamed;
            if (hooks.DecisionBodyRoutes.Count > 0
                && !RouteMatcher.MatchesAny(hooks.DecisionBodyRoutes, ctx.Request.Method.ToString(), ctx.Request.Url?.RawWithoutQuery))
                return GatewayBodyStateEnum.Streamed;

            // A WebSocket upgrade becomes a tunnel (E7 interception included); nothing of it is read before the hook.
            if (UpgradeTunnel.IsWebSocketUpgrade(ctx.Request.Method.ToString(), ctx.Request.Headers)) return GatewayBodyStateEnum.Streamed;
            if (ctx.Request.ChunkedTransfer)
            {
                // SB-5: a body without a length is read only when the endpoint opts in.
                if (!hooks.DecisionBodyBufferUnknownLength) return GatewayBodyStateEnum.Streamed;
                return await ReadUnknownLengthDecisionBodyAsync(ctx, facts, endpoint, state, captureContext, limit).ConfigureAwait(false);
            }
            bool buffered = IsRequestBodyBuffered(ctx.Request);

            // Never read more than the hook may see, nor a body the 413 step will refuse.
            long length = ctx.Request.ContentLength;
            if (length > limit) return GatewayBodyStateEnum.TooLarge;
            if (endpoint.MaxRequestBodySize > 0 && length > endpoint.MaxRequestBodySize) return GatewayBodyStateEnum.TooLarge;

            if (!buffered)
            {
                // SB-5: the bytes are reserved from the hook buffer budget before they are read; a body the budget cannot
                // hold now is not read (OverBudget) and streams as usual. A body the web server already read (HTTP/2 and
                // HTTP/3 pre-routing, at most Constants.BufferedBodyLimit) is in memory whatever the hook does, so it is
                // not reserved.
                HookBufferLease lease = _HookBuffers.Lease(HookBufferTelemetry.Kind.DecisionBody);
                state.DecisionBodyLease = lease;
                if (!lease.TryResize(length))
                {
                    _Logging.Debug(_Header + "hook buffer budget exhausted; request body of " + length + " bytes not read for the decision hook, request " + facts.RequestId + " on endpoint " + endpoint.Identifier);
                    return GatewayBodyStateEnum.OverBudget;
                }

                try
                {
                    await ctx.Request.ReadBodyAsync(ClientToken(ctx)).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException || e is OperationCanceledException || e is ObjectDisposedException)
                {
                    _Logging.Warn(_Header + "client went away while sending a request body for the decision hook, request " + facts.RequestId + " on endpoint " + endpoint.Identifier);
                    if (captureContext != null)
                    {
                        captureContext.StatusCode = 499;
                        captureContext.ErrorMessage = "Client disconnected";
                    }
                    AbortClientConnection(ctx);
                    return null;
                }
            }

            if (!await TryDecodeRequestBodyAsync(ctx, facts, endpoint, state, captureContext).ConfigureAwait(false)) return null;
            if (state.DecodedRequestBody != null && state.DecodedRequestBody.Length > limit) return GatewayBodyStateEnum.TooLarge;
            return GatewayBodyStateEnum.Buffered;
        }

        /// <summary>
        /// Read a request body without a length (HTTP/1.1 chunked) for the decision hook (plan item SB-5,
        /// <c>Hooks.DecisionBodyBufferUnknownLength</c>): chunk by chunk, each reserved from the hook buffer budget once it
        /// arrives, until the body ends or more than the limit (the smaller of <c>DecisionBodyLimitBytes</c> and
        /// <c>MaxRequestBodySize</c>) is held. A body that ended is sent from memory (<see cref="ProxyAttemptState.HookRequestBody"/>):
        /// <see cref="GatewayBodyStateEnum.Buffered"/> within the limit, else <see cref="GatewayBodyStateEnum.TooLarge"/>
        /// (or <see cref="GatewayBodyStateEnum.OverBudget"/>). One that did not is forwarded with the bytes already read
        /// sent first (<see cref="ProxyAttemptState.HookRequestPrefix"/>) and the rest streamed as it arrives. Returns null
        /// when the request has been answered (a client that went away, or a body that cannot be decoded).
        /// </summary>
        private async Task<GatewayBodyStateEnum?> ReadUnknownLengthDecisionBodyAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state, RequestCaptureContext captureContext, long limit)
        {
            long cap = limit;
            if (endpoint.MaxRequestBodySize > 0) cap = Math.Min(cap, endpoint.MaxRequestBodySize);

            HookBufferLease lease = _HookBuffers.Lease(HookBufferTelemetry.Kind.DecisionBody);
            state.DecisionBodyLease = lease;
            bool ended = false;
            bool overBudget = false;
            byte[] held;
            CancellationToken token = ClientToken(ctx);

            using (MemoryStream buffer = new MemoryStream())
            {
                try
                {
                    while (buffer.Length <= cap)
                    {
                        Chunk chunk = await ctx.Request.ReadChunk(token).ConfigureAwait(false);
                        if (chunk == null)
                        {
                            ended = true;
                            break;
                        }

                        byte[] data = chunk.Data;
                        if (data != null && data.Length > 0)
                        {
                            // The chunk is kept whatever happens: it was read, and it is replayed first when the hook does
                            // not get the body.
                            if (!overBudget && !lease.TryGrow(data.Length)) overBudget = true;
                            buffer.Write(data, 0, data.Length);
                        }

                        if (chunk.IsFinal)
                        {
                            ended = true;
                            break;
                        }
                        if (overBudget) break;
                    }
                }
                catch (Exception e) when (e is IOException || e is OperationCanceledException || e is ObjectDisposedException)
                {
                    _Logging.Warn(_Header + "client went away while sending a request body for the decision hook, request " + facts.RequestId + " on endpoint " + endpoint.Identifier);
                    if (captureContext != null)
                    {
                        captureContext.StatusCode = 499;
                        captureContext.ErrorMessage = "Client disconnected";
                    }
                    AbortClientConnection(ctx);
                    return null;
                }

                held = buffer.ToArray();
            }

            GatewayBodyStateEnum result = overBudget
                ? GatewayBodyStateEnum.OverBudget
                : held.Length > cap ? GatewayBodyStateEnum.TooLarge : GatewayBodyStateEnum.Buffered;
            if (result == GatewayBodyStateEnum.OverBudget)
                _Logging.Debug(_Header + "hook buffer budget exhausted while reading a request body without a length for the decision hook, request " + facts.RequestId + " on endpoint " + endpoint.Identifier);

            if (!ended)
            {
                // Forwarded as it arrives, after the bytes already read.
                state.HookRequestPrefix = held;
                return result;
            }

            // The whole body is in memory: it is sent from there (and may be retried), whatever the hook may see of it.
            state.HookRequestBody = held;
            if (!await TryDecodeRequestBodyAsync(ctx, facts, endpoint, state, captureContext).ConfigureAwait(false)) return null;
            if (result == GatewayBodyStateEnum.Buffered && state.DecodedRequestBody != null && state.DecodedRequestBody.Length > limit) return GatewayBodyStateEnum.TooLarge;
            return result;
        }

        private static bool HasRequestBody(HttpContextBase ctx)
        {
            return ctx.Request.ChunkedTransfer || ctx.Request.ContentLength > 0;
        }

        private GatewayDecisionContext BuildDecisionContext(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, string handlerKey, AuthContext legacyAuth, Activity activity, GatewayBodyStateEnum bodyState, ProxyAttemptState state)
        {
            bool hasBody = bodyState != GatewayBodyStateEnum.None;
            string traceId = null;
            Activity trace = activity ?? Activity.Current;
            if (trace != null && trace.TraceId != default(ActivityTraceId)) traceId = trace.TraceId.ToHexString();

            return new GatewayDecisionContext
            {
                RequestId = facts.RequestId ?? "",
                TraceId = traceId,
                ListenerId = facts.ListenerId,
                EndpointId = endpoint?.Identifier,
                HandlerKey = handlerKey,
                RouteParameters = CopyCollection(endpoint == null ? null : facts.RouteParameters),
                Method = ctx.Request.Method.ToString(),
                Path = ctx.Request.Url?.RawWithoutQuery ?? "/",
                QueryString = ctx.Request.Query?.Querystring ?? "",
                Query = CopyCollection(ctx.Request.Query?.Elements),
                Headers = CopyCollection(ctx.Request.Headers),
                ClientIp = facts.ClientIp,
                PeerIp = facts.PeerIp,
                PeerTrusted = facts.PeerTrusted,
                Scheme = facts.Scheme,
                Host = StripPort(facts.Host),
                HttpVersion = ctx.Request.ProtocolVersion ?? "HTTP/1.1",
                ContentLength = ctx.Request.ChunkedTransfer ? -1 : (ctx.Request.ContentLength > 0 ? ctx.Request.ContentLength : (hasBody ? -1 : 0)),
                IsWebSocketUpgrade = UpgradeTunnel.IsWebSocketUpgrade(ctx.Request.Method.ToString(), ctx.Request.Headers),
                IsGrpc = IsGrpcRequest(ctx),
                PreservePathDotSegments = endpoint?.PreservePathDotSegments ?? false,
                BodyState = bodyState,
                // Safe to read: the body is in memory (PrepareDecisionBodyAsync). Never touched on a streamed body.
                Body = bodyState == GatewayBodyStateEnum.Buffered
                    ? new ReadOnlyMemory<byte>(state?.DecodedRequestBody ?? state?.HookRequestBody ?? ctx.Request.DataAsBytes ?? Array.Empty<byte>())
                    : ReadOnlyMemory<byte>.Empty,
                LegacyAuth = legacyAuth
            };
        }

        private static NameValueCollection CopyCollection(NameValueCollection source)
        {
            NameValueCollection copy = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            if (source != null) copy.Add(source);
            return copy;
        }

        private static string StripPort(string host)
        {
            if (String.IsNullOrEmpty(host)) return null;
            int close = host.LastIndexOf(']');
            int colon = host.LastIndexOf(':');
            if (colon > close && (close >= 0 || host.IndexOf(':') == colon)) return host.Substring(0, colon);
            return host;
        }

        private static void ApplyDecisionToCapture(GatewayDecision decision, RequestCaptureContext captureContext)
        {
            if (captureContext == null) return;
            if (decision.HistoryTags != null && decision.HistoryTags.Count > 0)
                captureContext.Tags = new Dictionary<string, string>(decision.HistoryTags, StringComparer.Ordinal);
            if (decision.CaptureBodies == false) captureContext.CaptureBodies = false;
            if (decision.Identity != null) captureContext.WasAuthenticated = true;
        }

        /// <summary>
        /// Apply a <see cref="GatewayDecisionKindEnum.Continue"/> decision to the request: keep it on the facts for the
        /// origin request builders and later hooks, and set the identity and claims. Returns the request's authentication
        /// context, a new one when the decision changes the identity or claims (the legacy callback's object is never
        /// changed).
        /// </summary>
        private static AuthContext ApplyContinueDecision(GatewayDecision decision, RequestFacts facts, AuthContext authContext)
        {
            facts.Decision = decision;
            if (decision.Identity == null && (decision.Claims == null || decision.Claims.Count == 0)) return authContext;

            AuthContext updated = new AuthContext
            {
                Identity = authContext?.Identity,
                Method = authContext?.Method ?? "Hook",
                Metadata = authContext?.Metadata,
                Claims = authContext?.Claims == null ? null : new Dictionary<string, string>(authContext.Claims)
            };
            updated.Authentication.Result = authContext?.Authentication.Result ?? SwitchboardAuthenticationResultEnum.Success;
            updated.Authorization.Result = authContext?.Authorization.Result ?? SwitchboardAuthorizationResultEnum.Success;

            if (decision.Identity != null)
            {
                updated.Identity = decision.Identity;
                facts.Identity = decision.Identity;
            }

            if (decision.Claims != null && decision.Claims.Count > 0)
            {
                updated.Claims ??= new Dictionary<string, string>();
                foreach (KeyValuePair<string, string> claim in decision.Claims) updated.Claims[claim.Key] = claim.Value;
            }

            return updated;
        }

        /// <summary>
        /// Answer a request with a <see cref="GatewayDecisionKindEnum.Respond"/> decision: its status, content type,
        /// headers, and body, plus <c>x-sb-request-id</c>, the endpoint's CORS headers and response header rules, and
        /// response compression. Recorded with response source <c>Hook</c>. Response transforms never run on it (E5.5).
        /// </summary>
        private async Task SendDecisionResponseAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, GatewayDecision decision, RequestCaptureContext captureContext, string policy = TelemetryLabels.Policy.HookRespond)
        {
            if (ctx.Response.ResponseSent) return;

            int status = decision.ResponseStatusCode;
            if (status >= 400)
            {
                // A refusal: counted with the gateway's other rejections.
                RecordGatewayResponse(ctx, facts, endpoint, status, policy);
            }
            else
            {
                // A success the application produced is a completed request, not a rejection: response source Hook only.
                facts.AnalyticsMarks.Source = Switchboard.Core.Analytics.AnalyticsClassifier.SourceFromPolicy(TelemetryLabels.Policy.HookRespond);
            }

            NameValueCollection headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            if (decision.ResponseHeaders != null) headers.Add(decision.ResponseHeaders);
            headers.Set(Constants.RequestIdHeader, facts.RequestId);
            ApplyResponseDecorations(headers, facts, endpoint, null);

            byte[] body = decision.ResponseBody ?? Array.Empty<byte>();
            bool isHead = ctx.Request.Method == HttpMethod.HEAD;
            bool bodyAllowed = status != 204 && status != 304;
            if (!bodyAllowed) body = Array.Empty<byte>();
            long declaredLength = body.Length;
            string contentType = decision.ResponseContentType ?? (body.Length > 0 ? "application/octet-stream" : null);

            if (endpoint != null && body.Length > 0)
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
                if (decision.ResponseBody != null && declaredLength > 0)
                    captureContext.ResponseBody = DescribeBodyForCapture(decision.ResponseBody);
            }

            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = contentType;
            ctx.Response.Headers = headers;
            ctx.Response.ServerSentEvents = false;
            ctx.Response.ChunkedTransfer = false;
            facts.AnalyticsMarks.BytesOut = isHead ? 0 : body.Length;
            facts.AnalyticsMarks.FirstByteTicks = Stopwatch.GetTimestamp();
            await ctx.Response.Send(body).ConfigureAwait(false);
        }

        private static string DescribeBodyForCapture(byte[] body)
        {
            try
            {
                return new UTF8Encoding(false, true).GetString(body);
            }
            catch (ArgumentException)
            {
                return "[binary data: " + body.Length + " bytes]";
            }
        }

        /// <summary>
        /// Apply a decision's header changes to the headers sent to the origin: removals, then sets. Runs after the
        /// endpoint's request header rules. Blocked headers (endpoint and global) and the authentication context header
        /// still win: such a name is never set. Host and framing headers are rejected by <see cref="GatewayDecision.Validate(bool)"/>.
        /// </summary>
        private void ApplyDecisionHeaders(GatewayDecision decision, NameValueCollection outgoing, ApiEndpoint endpoint)
        {
            if (decision.RemoveHeaders != null)
            {
                foreach (string name in decision.RemoveHeaders)
                {
                    if (!IsHostHeader(name)) outgoing.Remove(name);
                }
            }

            if (decision.SetHeaders == null) return;
            foreach (string name in decision.SetHeaders.AllKeys)
            {
                if (String.IsNullOrEmpty(name) || IsHostHeader(name) || HeaderRuleApplier.IsProtected(name)) continue;
                if (!ShouldForwardRequestHeader(name, endpoint)) continue;
                if (endpoint.IncludeAuthContextHeader && name.Equals(AuthContextHeaderName(endpoint), StringComparison.OrdinalIgnoreCase)) continue;
                outgoing.Remove(name);
                string[] values = decision.SetHeaders.GetValues(name);
                if (values == null) continue;
                foreach (string value in values) outgoing.Add(name, value);
            }
        }

        /// <summary>
        /// True when the legacy callback's result must be refused with 403 under
        /// <see cref="LegacyDenialStatusEnum.DistinguishForbidden"/>: authentication succeeded, authorization was denied.
        /// </summary>
        private static bool IsLegacyForbidden(SwitchboardCallbacks callbacks, AuthContext result)
        {
            return callbacks != null
                && callbacks.LegacyDenialStatus == LegacyDenialStatusEnum.DistinguishForbidden
                && result != null
                && result.Authentication.Result == SwitchboardAuthenticationResultEnum.Success
                && result.Authorization.Result == SwitchboardAuthorizationResultEnum.Denied;
        }

        #endregion
    }
}
