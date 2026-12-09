namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using WatsonWebserver.Core;

    /// <summary>
    /// Response transforms (<see cref="SwitchboardCallbacks.TransformResponse"/> and
    /// <see cref="SwitchboardCallbacks.TransformEvent"/>, plan item E5): choosing what a transform may see of an origin
    /// response, running it with a timeout, failing closed, and relaying a server-sent event stream event by event.
    /// </summary>
    public partial class GatewayService
    {
        #region Private-Methods

        /// <summary>
        /// Run the response transform step on the final origin response of a request whose decision asked for a transform.
        /// Called from <c>ProxyRequest</c> after hop-by-hop headers are removed and before Switchboard adds its own headers.
        /// Decides the mode the transform gets:
        /// <list type="bullet">
        /// <item>No body (HEAD, 204, 304): <see cref="GatewayResponseModeEnum.HeadersOnly"/>.</item>
        /// <item><see cref="GatewayResponseModeEnum.Buffered"/>: when the body is in memory and no larger than the limit
        /// (decoded first when the origin compressed it anyway); otherwise the response cannot be buffered.</item>
        /// <item><see cref="GatewayResponseModeEnum.EventStream"/>: a <c>text/event-stream</c> body is relayed through the
        /// event transform (an encoded one cannot be); the head goes to <c>TransformResponse</c> when assigned, as
        /// <see cref="GatewayResponseModeEnum.HeadersOnly"/>.</item>
        /// </list>
        /// A response that cannot be buffered is answered with 502 under <see cref="UnbufferableResponseEnum.Fail502"/>, or
        /// passed through with <c>HeadersOnly</c> semantics. Returns false when the request has been answered: that 502, or
        /// 500 or 504 for a transform that threw, left an invalid result, or timed out. Nothing has been sent to the client
        /// when it runs.
        /// </summary>
        private async Task<bool> TransformOriginResponseAsync(
            HttpContextBase ctx,
            RequestFacts facts,
            ApiEndpoint endpoint,
            OriginServer origin,
            ResponseTransformPlan plan,
            OriginResponseView view,
            RequestCaptureContext captureContext,
            CancellationToken clientToken)
        {
            GatewayResponseModeEnum mode = GatewayResponseModeEnum.HeadersOnly;
            bool unbufferable = false;

            if (view.HasBody)
            {
                if (plan.Mode == GatewayResponseModeEnum.Buffered)
                {
                    if (!view.BodyInMemory || view.Body.Length > plan.LimitBytes)
                    {
                        unbufferable = true;
                    }
                    else if (IsEncodedBody(view.Headers.Get("Content-Encoding")))
                    {
                        // The origin was asked for identity but compressed anyway: decode for the transform.
                        byte[] decoded = TryDecodeResponseBody(view.Body, view.Headers.Get("Content-Encoding"), plan.LimitBytes);
                        if (decoded == null)
                        {
                            unbufferable = true;
                        }
                        else
                        {
                            view.Body = decoded;
                            view.Headers.Remove("Content-Encoding");
                            mode = GatewayResponseModeEnum.Buffered;
                        }
                    }
                    else
                    {
                        mode = GatewayResponseModeEnum.Buffered;
                    }
                }
                else if (plan.Mode == GatewayResponseModeEnum.EventStream && view.IsEventStream)
                {
                    if (IsEncodedBody(view.Headers.Get("Content-Encoding"))) unbufferable = true;
                    else view.TransformEvents = true;
                }
            }

            string endpointId = endpoint.Identifier;
            if (unbufferable && plan.OnUnbufferable == UnbufferableResponseEnum.Fail502)
            {
                _Logging.Warn(_Header + "origin " + origin.Identifier + " response for request " + facts.RequestId + " on endpoint " + endpointId + " cannot be buffered for the response transform (no length, over the limit, or an unsupported encoding); answering 502");
                HookTelemetry.End(null, plan.Mode == GatewayResponseModeEnum.EventStream ? HookTelemetry.HookName.Event : HookTelemetry.HookName.Response, HookTelemetry.Outcome.Unbufferable, -1, null);
                await FailTransformedResponseAsync(ctx, facts, endpoint, view, captureContext, HookTelemetry.Outcome.Unbufferable).ConfigureAwait(false);
                return false;
            }

            Func<GatewayResponseContext, CancellationToken, Task> transform = plan.TransformResponse;
            if (transform == null) return true;

            Activity activity = HookTelemetry.Start(HookTelemetry.HookName.Response, endpointId);
            GatewayResponseContext context = new GatewayResponseContext
            {
                RequestId = facts.RequestId ?? "",
                TraceId = TraceIdOf(activity),
                ListenerId = facts.ListenerId,
                EndpointId = endpointId,
                HandlerKey = plan.HandlerKey,
                OriginId = origin.Identifier,
                Method = ctx.Request.Method.ToString(),
                Path = ctx.Request.Url?.RawWithoutQuery ?? "/",
                State = plan.State,
                RequestedMode = plan.Mode,
                Mode = mode,
                OriginStatusCode = view.StatusCode,
                StatusCode = view.StatusCode,
                ContentType = view.ContentType,
                Headers = view.Headers,
                OriginContentLength = view.ContentLength,
                Body = mode == GatewayResponseModeEnum.Buffered ? view.Body : null
            };

            long started = Stopwatch.GetTimestamp();
            string failure = await InvokeTransformAsync(transform, context, plan.TimeoutMs, clientToken, HookTelemetry.HookName.Response, facts, endpointId).ConfigureAwait(false);
            double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;

            if (failure == null)
            {
                List<string> problems = context.Validate();
                if (problems.Count > 0)
                {
                    _Logging.Warn(_Header + "response transform left an invalid response for request " + facts.RequestId + " on endpoint " + endpointId + ": " + String.Join(" ", problems));
                    failure = HookTelemetry.Reason.InvalidResponse;
                }
            }

            if (failure != null)
            {
                bool timedOut = failure == HookTelemetry.Reason.Timeout;
                HookTelemetry.End(activity, HookTelemetry.HookName.Response, timedOut ? HookTelemetry.Outcome.Timeout : HookTelemetry.Outcome.Error, seconds, failure);
                if (timedOut) _Logging.Warn(_Header + "response transform did not finish within " + plan.TimeoutMs + " ms for request " + facts.RequestId + " on endpoint " + endpointId);
                await FailTransformedResponseAsync(ctx, facts, endpoint, view, captureContext, failure).ConfigureAwait(false);
                return false;
            }

            HookTelemetry.End(activity, HookTelemetry.HookName.Response, HookTelemetry.Outcome.Transformed, seconds, null);
            view.StatusCode = context.StatusCode;
            view.ContentType = context.ContentType;
            if (mode == GatewayResponseModeEnum.Buffered)
            {
                view.Body = context.Body ?? Array.Empty<byte>();
                view.BodyReplaced = true;
            }
            return true;
        }

        /// <summary>
        /// Relay a server-sent event stream through the event transform: parse events across reads, hand each complete
        /// event to <see cref="SwitchboardCallbacks.TransformEvent"/>, and send what it forwards as soon as the read that
        /// completed it is handled. Unchanged events keep their bytes; blank lines between events and a leading byte order
        /// mark pass through; an unfinished event at the end of the stream is dropped, as clients drop it. Returns null when
        /// the stream ended normally (the caller sends the final chunk), or the outcome when the relay stopped: the client
        /// went away, or the stream failed (a transform that threw, timed out, or left an invalid event, or an event over
        /// the limit). A failure before any byte was sent is answered with 500, 504, or 502; after that the client
        /// connection is closed. Origin read failures and the idle timeout propagate as exceptions, as in the plain relay.
        /// </summary>
        private async Task<ProxyOutcome?> RelayTransformedEventsAsync(
            HttpContextBase ctx,
            RequestFacts facts,
            ApiEndpoint endpoint,
            OriginServer origin,
            ResponseTransformPlan plan,
            Stream originStream,
            CancellationTokenSource idleCts,
            CancellationToken clientToken,
            Guid requestGuid,
            RequestCaptureContext captureContext,
            EventRelayProgress progress)
        {
            Func<GatewayEventStreamContext, CancellationToken, Task> transform = plan.TransformEvent;
            string endpointId = endpoint.Identifier;
            ServerSentEventParser parser = new ServerSentEventParser(plan.LimitBytes);
            byte[] buffer = new byte[16384];
            long sequence = 0;
            bool ended = false;

            while (!ended)
            {
                idleCts?.CancelAfter(endpoint.Timeouts.IdleTimeoutMs);
                int read = await originStream.ReadAsync(buffer, 0, buffer.Length, idleCts?.Token ?? clientToken).ConfigureAwait(false);
                // The idle timeout covers waiting for the origin, not the time the transform takes.
                idleCts?.CancelAfter(Timeout.Infinite);

                if (read <= 0)
                {
                    parser.Complete();
                    ended = true;
                }
                else
                {
                    progress.BytesRead += read;
                    parser.Append(new ReadOnlySpan<byte>(buffer, 0, read));
                }

                MemoryStream output = null;
                while (parser.TryRead(out byte[] block, out bool isBom))
                {
                    byte[] send = block;
                    if (!isBom)
                    {
                        GatewayServerSentEvent ev = GatewayServerSentEvent.Parse(block);
                        if (ev.Fields.Count > 0)
                        {
                            Activity activity = HookTelemetry.Start(HookTelemetry.HookName.Event, endpointId);
                            GatewayEventStreamContext context = new GatewayEventStreamContext
                            {
                                RequestId = facts.RequestId ?? "",
                                TraceId = TraceIdOf(activity),
                                ListenerId = facts.ListenerId,
                                EndpointId = endpointId,
                                HandlerKey = plan.HandlerKey,
                                OriginId = origin.Identifier,
                                Method = ctx.Request.Method.ToString(),
                                Path = ctx.Request.Url?.RawWithoutQuery ?? "/",
                                State = plan.State,
                                Sequence = sequence++,
                                Event = ev
                            };

                            long started = Stopwatch.GetTimestamp();
                            string failure = await InvokeTransformAsync(transform, context, plan.TimeoutMs, clientToken, HookTelemetry.HookName.Event, facts, endpointId).ConfigureAwait(false);
                            double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
                            if (failure == null && !context.Dropped)
                            {
                                List<string> problems = context.Event == null ? new List<string> { "Event is null." } : context.Event.Validate();
                                if (problems.Count > 0)
                                {
                                    _Logging.Warn(_Header + "event transform left an invalid event for request " + facts.RequestId + " on endpoint " + endpointId + ": " + String.Join(" ", problems));
                                    failure = HookTelemetry.Reason.InvalidResponse;
                                }
                            }

                            if (failure != null)
                            {
                                bool timedOut = failure == HookTelemetry.Reason.Timeout;
                                HookTelemetry.End(activity, HookTelemetry.HookName.Event, timedOut ? HookTelemetry.Outcome.Timeout : HookTelemetry.Outcome.Error, seconds, failure);
                                if (failure == HookTelemetry.Reason.Cancelled)
                                {
                                    LogClientDisconnected(origin, endpoint, requestGuid, "transforming server-sent events (" + progress.BytesRead + " bytes read from the origin)");
                                    return ProxyOutcome.ClientDisconnected;
                                }
                                if (timedOut) _Logging.Warn(_Header + "event transform did not finish within " + plan.TimeoutMs + " ms for request " + facts.RequestId + " on endpoint " + endpointId);
                                return await FailEventStreamAsync(ctx, facts, endpoint, captureContext, failure, output, progress).ConfigureAwait(false);
                            }

                            HookTelemetry.End(activity, HookTelemetry.HookName.Event, context.Dropped ? HookTelemetry.Outcome.Dropped : HookTelemetry.Outcome.Forwarded, seconds, null);
                            send = context.Dropped ? null : context.Event.ToBytes();
                        }
                    }

                    if (send == null || send.Length == 0) continue;
                    output ??= new MemoryStream();
                    output.Write(send, 0, send.Length);
                }

                if (parser.TooLarge)
                {
                    _Logging.Warn(_Header + "a server-sent event from origin " + origin.Identifier + " is larger than the " + plan.LimitBytes + " byte limit of the event transform for request " + facts.RequestId + " on endpoint " + endpointId);
                    HookTelemetry.End(null, HookTelemetry.HookName.Event, HookTelemetry.Outcome.Error, -1, HookTelemetry.Reason.EventTooLarge);
                    return await FailEventStreamAsync(ctx, facts, endpoint, captureContext, HookTelemetry.Reason.EventTooLarge, output, progress).ConfigureAwait(false);
                }

                if (output == null || output.Length == 0) continue;
                byte[] data = output.ToArray();
                if (!await ctx.Response.SendChunk(data, false, clientToken).ConfigureAwait(false))
                {
                    LogClientDisconnected(origin, endpoint, requestGuid, "relaying server-sent events (" + progress.BytesRead + " bytes read from the origin)");
                    return ProxyOutcome.ClientDisconnected;
                }
                progress.BytesSent += data.Length;
                progress.Events.Observe(data);
            }

            return null;
        }

        /// <summary>
        /// End an event stream the transform step could not continue. Events already forwarded by this read are sent
        /// first. Before any byte reached the client, the request is answered (500, 504, or 502 for an event over the
        /// limit); after that the client connection is closed so the client sees the stream end early.
        /// </summary>
        private async Task<ProxyOutcome?> FailEventStreamAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, RequestCaptureContext captureContext, string reason, MemoryStream pending, EventRelayProgress progress)
        {
            if (!ctx.Response.ResponseStarted && !ctx.Response.ResponseSent && (pending == null || pending.Length == 0))
            {
                ctx.Response.ChunkedTransfer = false;
                ctx.Response.ServerSentEvents = false;
                await SendTransformErrorAsync(ctx, facts, endpoint, captureContext, reason).ConfigureAwait(false);
                return ProxyOutcome.Completed;
            }

            if (pending != null && pending.Length > 0)
            {
                try
                {
                    byte[] last = pending.ToArray();
                    if (await ctx.Response.SendChunk(last, false, ClientToken(ctx)).ConfigureAwait(false)) progress.BytesSent += last.Length;
                }
                catch (Exception e) when (e is IOException || e is OperationCanceledException || e is ObjectDisposedException)
                {
                    // The client is gone; the connection is closed below either way.
                }
            }

            _Logging.Warn(_Header + "closing the server-sent event stream of request " + facts.RequestId + " on endpoint " + endpoint.Identifier + " after the event transform failed (" + reason + ")");
            if (captureContext != null) captureContext.ErrorMessage = "Event transform failed after the response started (" + reason + ")";
            AbortClientConnection(ctx);
            return ProxyOutcome.Completed;
        }

        /// <summary>
        /// Answer a request whose response transform step failed before anything was sent: the origin may have acted on
        /// an unsafe request, so cached entries for the URL are invalidated first.
        /// </summary>
        private async Task FailTransformedResponseAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, OriginResponseView view, RequestCaptureContext captureContext, string reason)
        {
            await InvalidateAfterUnsafeRequestAsync(ctx, facts, view.OriginStatusCode).ConfigureAwait(false);
            await SendTransformErrorAsync(ctx, facts, endpoint, captureContext, reason).ConfigureAwait(false);
        }

        private async Task SendTransformErrorAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, RequestCaptureContext captureContext, string reason)
        {
            if (reason == HookTelemetry.Reason.Timeout)
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.GatewayTimeout, "The response could not be prepared in time", captureContext, captureMessage: "Response transform timeout", policy: TelemetryLabels.Policy.HookTimeout).ConfigureAwait(false);
            else if (reason == HookTelemetry.Reason.EventTooLarge || reason == HookTelemetry.Outcome.Unbufferable)
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.BadGateway, "The origin response could not be prepared for this request", captureContext, captureMessage: "Origin response could not be buffered for the response transform", policy: TelemetryLabels.Policy.ResponseUnbufferable).ConfigureAwait(false);
            else
                await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.InternalError, null, captureContext, captureMessage: "Response transform failed", policy: TelemetryLabels.Policy.HookError).ConfigureAwait(false);
        }

        /// <summary>
        /// Call a transform with the request's token linked to its timeout. Returns null on success, else the failure
        /// reason (<see cref="HookTelemetry.Reason"/>): timeout, cancelled (the client left), or exception (logged with
        /// the request ID and the exception type only, D4).
        /// </summary>
        private async Task<string> InvokeTransformAsync<TContext>(
            Func<TContext, CancellationToken, Task> transform,
            TContext context,
            int timeoutMs,
            CancellationToken clientToken,
            string hookName,
            RequestFacts facts,
            string endpointId)
        {
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(clientToken))
            {
                cts.CancelAfter(timeoutMs);
                try
                {
                    // WaitAsync enforces the timeout even when the transform ignores its token.
                    await transform(context, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
                    return null;
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    return clientToken.IsCancellationRequested ? HookTelemetry.Reason.Cancelled : HookTelemetry.Reason.Timeout;
                }
                catch (Exception e)
                {
                    _Logging.Warn(_Header + hookName + " transform threw " + e.GetType().Name + " for request " + facts.RequestId + " on endpoint " + endpointId);
                    return HookTelemetry.Reason.Exception;
                }
            }
        }

        private static string TraceIdOf(Activity activity)
        {
            Activity trace = activity ?? Activity.Current;
            return trace != null && trace.TraceId != default(ActivityTraceId) ? trace.TraceId.ToHexString() : null;
        }

        /// <summary>
        /// True when a Content-Encoding value names any coding other than identity.
        /// </summary>
        private static bool IsEncodedBody(string contentEncoding)
        {
            if (String.IsNullOrWhiteSpace(contentEncoding)) return false;
            foreach (string part in contentEncoding.Split(','))
            {
                string token = part.Trim();
                if (token.Length > 0 && !token.Equals("identity", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Decode a compressed response body for a buffered transform, or null when the coding is not supported, the body
        /// is not valid for it, or the decoded body is over the limit.
        /// </summary>
        private static byte[] TryDecodeResponseBody(byte[] body, string contentEncoding, long limit)
        {
            if (!RequestDecompressor.TryParse(contentEncoding, out List<CompressionEncodingEnum> codings)) return null;
            try
            {
                return RequestDecompressor.Decompress(body, codings, limit);
            }
            catch (InvalidDataException)
            {
                return null;
            }
            catch (RequestBodyTooLargeException)
            {
                return null;
            }
        }

        #endregion
    }
}
