namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using WatsonWebserver.Core;

    /// <summary>
    /// Request body filters (plan item SB-12, 7.3.0): validating a decision that asks for one, filtering a body already in
    /// memory before any origin is contacted, attaching the filter to a streamed body, and answering the client when the
    /// filter rejects or fails.
    /// </summary>
    public partial class GatewayService
    {
        #region Private-Members

        private const string RequestBodyRejectedMessage = "Request body rejected by filter";
        private const string RequestBodyFilterFailedMessage = "Request body filter failed";

        // After a streamed body was refused, how long and how much of the rest of an HTTP/1.1 client's body is read and
        // discarded before the response is sent, so a client that writes its whole body before reading the response sees
        // the response rather than a reset connection.
        private const int RequestBodyLingerMs = 5000;
        private const long RequestBodyLingerBytes = 64L * 1024 * 1024;

        #endregion

        #region Private-Methods

        /// <summary>
        /// Add a problem for each reason a decision may not have the request body filter it asks for: an endpoint without <c>Hooks.RequestBodyFilter</c>, a route outside <c>Hooks.RequestBodyFilterRoutes</c>, a gRPC call,
        /// a WebSocket upgrade, or no delegate for the key. (<c>ReplaceBody</c> is checked by <see cref="GatewayDecision.Validate(bool)"/>.)
        /// </summary>
        private static void CheckRequestBodyFilter(List<string> problems, HttpContextBase ctx, ApiEndpoint endpoint, Func<GatewayRequestBodyContext, Stream, Stream> filter)
        {
            EndpointHooksPolicy hooks = endpoint.Hooks;
            if (!hooks.RequestBodyFilter)
                problems.Add("RequestBodyFilterMode needs Hooks.RequestBodyFilter on the endpoint.");
            else if (hooks.RequestBodyFilterRoutes.Count > 0
                && !RouteMatcher.MatchesAny(hooks.RequestBodyFilterRoutes, ctx.Request.Method.ToString(), ctx.Request.Url?.RawWithoutQuery))
                problems.Add("RequestBodyFilterMode is not allowed on this route (Hooks.RequestBodyFilterRoutes).");
            if (IsGrpcRequest(ctx))
                problems.Add("RequestBodyFilterMode is not available for gRPC calls.");
            if (UpgradeTunnel.IsWebSocketUpgrade(ctx.Request.Method.ToString(), ctx.Request.Headers))
                problems.Add("RequestBodyFilterMode is not available for WebSocket upgrades.");
            if (filter == null)
                problems.Add("RequestBodyFilterMode needs Callbacks.FilterRequestBody or a Callbacks.RequestBodyFilters entry for the handler key, and neither is assigned.");
        }

        /// <summary>
        /// Start a filter run for the request: the context the filter sees, its reservations, and its span.
        /// </summary>
        private RequestBodyFilterRun StartRequestBodyFilterRun(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, RequestBodyFilterPlan plan, bool inMemory, long contentLength)
        {
            Activity parent = Activity.Current;
            RequestBodyFilterRun run = new RequestBodyFilterRun(plan, _HookBuffers, endpoint?.Identifier, parent?.Context ?? default, r => new GatewayRequestBodyContext(r.Reserve)
            {
                RequestId = facts.RequestId ?? "",
                TraceId = TraceIdOf(parent),
                ListenerId = facts.ListenerId,
                EndpointId = endpoint?.Identifier,
                HandlerKey = plan.HandlerKey,
                Method = ctx.Request.Method.ToString(),
                Path = ctx.Request.Url?.RawWithoutQuery ?? "/",
                Headers = CopyCollection(ctx.Request.Headers),
                ClientIp = facts.ClientIp,
                HttpVersion = ctx.Request.ProtocolVersion ?? "HTTP/1.1",
                State = plan.State,
                Mode = plan.Mode,
                ContentLength = contentLength,
                IsBuffered = inMemory
            })
            {
                InMemory = inMemory,
                MaxOutputBytes = plan.Mode == GatewayRequestBodyFilterModeEnum.Transform ? endpoint?.MaxRequestBodySize ?? 0 : 0
            };
            plan.Run = run;
            return run;
        }

        /// <summary>
        /// Filter a request body that is already in memory, or can be read into memory now (a declared length within the
        /// buffered limit, or a body the decision hook read), before the response cache and origin selection. The output
        /// is kept, reserved from the hook buffer budget, and sent on every attempt. Returns false when the request has been
        /// answered: the filter rejected (its response) or failed (500, or 504 for a filter that did not finish within the
        /// hook timeout), the output passed <c>MaxRequestBodySize</c> (413), the budget could not hold the output (503 with
        /// <c>Retry-After: 1</c>), or the client went away. Returns true, doing nothing, for a body that streams (it is
        /// filtered as it is forwarded, see <see cref="ProxyRequest"/>).
        /// </summary>
        private async Task<bool> TryFilterBufferedBodyAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, ProxyAttemptState state, RequestCaptureContext captureContext)
        {
            RequestBodyFilterPlan plan = facts.RequestBodyFilter;
            if (plan == null) return true;
            if (state.HookRequestBody == null && (state.HookRequestPrefix != null || IsStreamedRequestBody(ctx))) return true;

            CancellationToken clientToken = ClientToken(ctx);
            byte[] body;
            if (state.HookRequestBody != null)
            {
                body = state.DecodedRequestBody ?? state.HookRequestBody;
            }
            else
            {
                if (!ctx.Request.ChunkedTransfer && !IsRequestBodyBuffered(ctx.Request))
                {
                    try
                    {
                        await ctx.Request.ReadBodyAsync(clientToken).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is IOException || e is OperationCanceledException || e is ObjectDisposedException)
                    {
                        _Logging.Warn(_Header + "client went away while sending a request body for the request body filter, request " + facts.RequestId + " on endpoint " + endpoint.Identifier);
                        facts.AnalyticsMarks.ClientAbortStatus = 499;
                        if (captureContext != null)
                        {
                            captureContext.StatusCode = 499;
                            captureContext.ErrorMessage = "Client disconnected";
                        }
                        AbortClientConnection(ctx);
                        return false;
                    }
                }

                if (state.DecodedRequestBody != null) body = state.DecodedRequestBody;
                else if (ctx.Request.ChunkedTransfer && TryExtractChunkedPayload(ctx.Request.DataAsBytes, out byte[] payload)) body = payload;
                else body = ctx.Request.DataAsBytes ?? Array.Empty<byte>();
            }

            RequestBodyFilterRun run = StartRequestBodyFilterRun(ctx, facts, endpoint, plan, true, body.Length);
            HookBufferLease outputLease = run.OwnLease();
            MemoryStream output = new MemoryStream();
            bool overBudget = false;
            bool timedOut = false;

            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(clientToken))
            {
                cts.CancelAfter(plan.TimeoutMs);
                try
                {
                    await run.RunAsync(new RequestBodyFilterInput(body), (data, token) =>
                    {
                        if (outputLease != null && !outputLease.TryGrow(data.Length)) throw new RequestBodyFilterOverBudgetException();
                        output.Write(data.Span);
                        return ValueTask.CompletedTask;
                    }, true, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (RequestBodyFilterOverBudgetException)
                {
                    overBudget = true;
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested && !clientToken.IsCancellationRequested)
                {
                    timedOut = true;
                    run.MarkTimeout();
                    run.ReleaseLeases();
                }
                catch (Exception)
                {
                    // Sorted below by the run's outcome.
                }
            }

            if (run.Outcome == RequestBodyFilterOutcomeEnum.Pass)
            {
                state.FilteredRequestBody = output.ToArray();
                return true;
            }

            run.ReleaseLeases();
            if (clientToken.IsCancellationRequested)
            {
                facts.AnalyticsMarks.ClientAbortStatus = 499;
                if (captureContext != null)
                {
                    captureContext.StatusCode = 499;
                    captureContext.ErrorMessage = "Client disconnected";
                }
                AbortClientConnection(ctx);
                return false;
            }

            if (overBudget)
            {
                _Logging.Debug(_Header + "hook buffer budget exhausted; filtered request body not kept for request " + facts.RequestId + " on endpoint " + endpoint.Identifier);
                NameValueCollection retryAfter = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                retryAfter.Add("Retry-After", "1");
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "The request could not be processed now; retry shortly", captureContext, retryAfter, captureMessage: "Request body filter over budget", policy: TelemetryLabels.Policy.HookError).ConfigureAwait(false);
                return false;
            }

            if (run.OutputLimitExceeded)
            {
                _Logging.Warn(_Header + "request body filter output passed the limit for request " + facts.RequestId + " on endpoint " + endpoint.Identifier);
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.TooLarge, "Your request was too large", captureContext, captureMessage: "Request too large", policy: TelemetryLabels.Policy.BodyTooLarge).ConfigureAwait(false);
                return false;
            }

            if (timedOut)
            {
                _Logging.Warn(_Header + "request body filter did not finish within " + plan.TimeoutMs + " ms for request " + facts.RequestId + " on endpoint " + endpoint.Identifier);
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "The request could not be processed in time", captureContext, captureMessage: "Request body filter timeout", policy: TelemetryLabels.Policy.HookTimeout).ConfigureAwait(false);
                return false;
            }

            await SendRequestBodyFilterFailureAsync(ctx, facts, endpoint, run, captureContext).ConfigureAwait(false);
            return false;
        }

        /// <summary>
        /// Answer a request whose filter rejected or failed: the rejection's response (validated), else 500. When the
        /// response to the client already started, the client connection is aborted instead. Logs the request ID, the
        /// endpoint, and the exception type only.
        /// </summary>
        private async Task SendRequestBodyFilterFailureAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, RequestBodyFilterRun run, RequestCaptureContext captureContext)
        {
            bool started = ctx.Response.ResponseStarted || ctx.Response.ResponseSent;
            GatewayRequestBodyRejectedException rejection = run.Outcome == RequestBodyFilterOutcomeEnum.Reject ? run.Rejection : null;
            if (run.Outcome == RequestBodyFilterOutcomeEnum.Error && run.Rejection != null)
                _Logging.Warn(_Header + "request body filter rejected request " + facts.RequestId + " on endpoint " + endpoint.Identifier + " with an invalid response: " + String.Join(" ", run.Rejection.Validate()));
            else if (run.Outcome == RequestBodyFilterOutcomeEnum.Error)
                _Logging.Warn(_Header + "request body filter failed (" + (run.ErrorReason ?? "error") + (run.ExceptionType != null ? ", " + run.ExceptionType : "") + ") for request " + facts.RequestId + " on endpoint " + endpoint.Identifier);
            else
                _Logging.Info(_Header + "request body filter rejected request " + facts.RequestId + " on endpoint " + endpoint.Identifier + " after " + run.BytesIn + " bytes");

            if (started)
            {
                string policy = rejection != null ? TelemetryLabels.Policy.RequestBodyRejected : TelemetryLabels.Policy.HookError;
                SwitchboardTelemetry.RecordRejection(ctx.Response.StatusCode, endpoint?.Identifier ?? "none", policy);
                facts.AnalyticsMarks.Policy = policy;
                if (captureContext != null)
                {
                    captureContext.StatusCode = ctx.Response.StatusCode;
                    captureContext.ErrorMessage = rejection != null ? RequestBodyRejectedMessage : RequestBodyFilterFailedMessage;
                }
                AbortClientConnection(ctx);
                return;
            }

            if (!run.InMemory) await LingerOnRequestBodyAsync(ctx).ConfigureAwait(false);

            ctx.Response.ChunkedTransfer = false;
            ctx.Response.ServerSentEvents = false;
            if (rejection != null)
            {
                await SendDecisionResponseAsync(ctx, facts, endpoint, rejection.ToDecision(), captureContext, TelemetryLabels.Policy.RequestBodyRejected).ConfigureAwait(false);
                if (captureContext != null) captureContext.ErrorMessage = RequestBodyRejectedMessage;
            }
            else
            {
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.InternalError, null, captureContext, captureMessage: RequestBodyFilterFailedMessage, policy: TelemetryLabels.Policy.HookError).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read and discard what an HTTP/1.1 client is still sending of a refused body, for at most
        /// <see cref="RequestBodyLingerMs"/> and <see cref="RequestBodyLingerBytes"/>, before the response goes out. When
        /// the body was not read to its end, the web server answers with <c>Connection: close</c> and closes the connection
        /// as soon as the response is written; closing a socket with unread data resets it, and a client that writes its
        /// whole body before reading (the .NET <c>HttpClient</c> on HTTP/1.1, for example) then sees the reset instead of
        /// the response. Reading the rest first, within bounds, avoids that; the bytes go nowhere (the upstream request is
        /// already aborted). Past the bounds the response is sent and the connection closed as before. HTTP/2 and HTTP/3
        /// need nothing: the web server resets only the stream, with <c>NO_ERROR</c>, after the response.
        /// </summary>
        private async Task LingerOnRequestBodyAsync(HttpContextBase ctx)
        {
            if (ctx.Request.Protocol != HttpProtocol.Http1) return;
            byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
            long drained = 0;
            try
            {
                using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ClientToken(ctx));
                cts.CancelAfter(RequestBodyLingerMs);
                if (ctx.Request.ChunkedTransfer)
                {
                    while (drained < RequestBodyLingerBytes)
                    {
                        Chunk chunk = await ctx.Request.ReadChunk(cts.Token).ConfigureAwait(false);
                        if (chunk == null) break;
                        drained += chunk.Data?.Length ?? 0;
                        if (chunk.IsFinal) break;
                    }
                }
                else if (ctx.Request.Data != null)
                {
                    while (drained < RequestBodyLingerBytes)
                    {
                        int read = await ctx.Request.Data.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).ConfigureAwait(false);
                        if (read <= 0) break;
                        drained += read;
                    }
                }
            }
            catch (Exception)
            {
                // The client stopped, went away, or took too long: the connection closes as it would have.
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>
        /// Whether an HTTP/1.1 client may still be sending a body that is no longer read for an origin (7.6.1: the origin
        /// answered early or failed, or the body could not be used). Not for gRPC, nor for a body the request body filter
        /// refused, which <see cref="SendRequestBodyFilterFailureAsync"/> handles.
        /// </summary>
        private static bool NeedsLinger(HttpContextBase ctx, ClientBodyContent body)
        {
            return body != null
                && body.Started
                && !body.Completed
                && ctx.Request.Protocol == HttpProtocol.Http1
                && !IsGrpcRequest(ctx)
                && (body.Filter == null || !body.Filter.Failed);
        }

        /// <summary>
        /// Start reading and discarding what the client still sends, alongside the response: a client that writes its whole
        /// body before it reads would otherwise stop the relay of a large response, and the relay would stop the client.
        /// The response says <c>Connection: close</c>. An HTTP/2 origin may go on taking the body while it answers; with
        /// <paramref name="refused"/> (status 400 or more) it gets no more of it, as on HTTP/1.1.
        /// </summary>
        private static void StartLinger(HttpContextBase ctx, ProxyAttemptState state, bool refused)
        {
            if (refused) state.RequestBody.Abandon();
            ctx.Response.Headers.Set("Connection", "close");
            state.Linger = new RequestBodyLinger(ctx, state.RequestBody, ClientToken(ctx), RequestBodyLingerMs, RequestBodyLingerBytes);
        }

        /// <summary>
        /// Keep the web server from closing the client connection as soon as the response is written, which would reset it
        /// under a client that is still sending. Called once the response head, with its <c>Connection: close</c>, is on the
        /// wire: the web server decides from the request's keep-alive state (false when the client asked to close), then from
        /// the <c>Connection</c> header, whether to close after the body. <see cref="FinishRequestBodyAsync"/> has the
        /// connection closed.
        /// </summary>
        private static void KeepOpenForLinger(HttpContextBase ctx)
        {
            ctx.Request.Keepalive = true;
            ctx.Response.Headers.Set("Connection", "keep-alive");
        }

        /// <summary>
        /// Send a response body in memory. With <paramref name="linger"/>, the client connection stays open after it; an
        /// empty body gives no moment to arrange that, so the rest of the request body is read before the response instead.
        /// </summary>
        private static async Task SendBodyAsync(HttpContextBase ctx, ProxyAttemptState state, byte[] body, bool linger, CancellationToken token)
        {
            if (linger && body.Length > 0 && ctx.Request.Method != HttpMethod.HEAD)
            {
                using KnownLengthRelayStream stream = new KnownLengthRelayStream(new MemoryStream(body, false), body.Length, null, 0, token);
                stream.OnFirstRead = () => KeepOpenForLinger(ctx);
                await ctx.Response.Send(body.Length, stream, token).ConfigureAwait(false);
                return;
            }
            if (linger) await DiscardStoppedBodyAsync(ctx, state.RequestBody).ConfigureAwait(false);
            await ctx.Response.Send(body).ConfigureAwait(false);
        }

        /// <summary>
        /// The last step of a request whose streamed body was not read to its end (7.6.1): gives a client that is still
        /// sending its time to read the response (<see cref="StartLinger"/>), then has the connection closed. Ends any read of
        /// the client's body: the web server reuses the context.
        /// </summary>
        private static async Task FinishRequestBodyAsync(HttpContextBase ctx, ProxyAttemptState state)
        {
            ClientBodyContent body = state?.RequestBody;
            if (body == null || !body.Started) return;
            if (state.Linger != null)
            {
                GatewayListener.CloseAfterResponse(ctx);
                bool open = ctx.Response.ResponseSent && ctx.RouteType != WatsonWebserver.Core.Routing.RouteTypeEnum.WebSocket;
                await state.Linger.FinishAsync(open).ConfigureAwait(false);
            }
            if (!body.Completed)
            {
                body.Abandon();
                body.CancelReads();
            }
        }

        /// <summary>
        /// Stop reading a streamed body for its origin, then read and discard the rest of it before the response, within the
        /// bounds of <see cref="LingerOnRequestBodyAsync"/>.
        /// </summary>
        private static Task DiscardStoppedBodyAsync(HttpContextBase ctx, ClientBodyContent body)
        {
            return new RequestBodyLinger(ctx, body, ClientToken(ctx), RequestBodyLingerMs, RequestBodyLingerBytes).FinishAsync(true);
        }

        #endregion
    }
}
