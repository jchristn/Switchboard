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
    /// Response transforms (<see cref="SwitchboardCallbacks.TransformResponse"/>, <see cref="SwitchboardCallbacks.TransformEvent"/>,
    /// plan item E5, and <see cref="SwitchboardCallbacks.TransformChunk"/>, plan item SB-2): choosing what a transform may
    /// see of an origin response, running it with a timeout, failing closed, and relaying a server-sent event stream event
    /// by event or another streamed body chunk by chunk.
    /// </summary>
    public partial class GatewayService
    {
        #region Private-Methods

        /// <summary>
        /// Run the response transform step on the final origin response of a request whose decision asked for a transform.
        /// Called from <c>ProxyRequest</c> after hop-by-hop headers are removed and before Switchboard adds its own headers.
        /// Decides the mode the transform gets from <see cref="ResponseTransformPlan.EffectiveMode"/> (the decision's mode,
        /// or for <see cref="GatewayResponseModeEnum.ByContentType"/> the mode of the first matching rule):
        /// <list type="bullet">
        /// <item>No body (HEAD, 204, 304): <see cref="GatewayResponseModeEnum.HeadersOnly"/>.</item>
        /// <item><see cref="GatewayResponseModeEnum.Buffered"/>: when the body is in memory and no larger than the limit
        /// (decoded first when the origin compressed it anyway); otherwise, and always for a <c>text/event-stream</c>
        /// response (which never ends on its own), the response cannot be buffered.</item>
        /// <item><see cref="GatewayResponseModeEnum.EventStream"/>: a <c>text/event-stream</c> body is relayed through the
        /// event transform (an encoded one cannot be); the head goes to <c>TransformResponse</c> when assigned, as
        /// <see cref="GatewayResponseModeEnum.HeadersOnly"/>.</item>
        /// <item><see cref="GatewayResponseModeEnum.Stream"/>: the body is relayed through the chunk transform (an encoded
        /// one cannot be); the head goes to <c>TransformResponse</c> as for <c>EventStream</c>.</item>
        /// </list>
        /// A response that cannot be buffered is answered with 502 under <see cref="UnbufferableResponseEnum.Fail502"/>,
        /// passed through with <c>HeadersOnly</c> semantics under <see cref="UnbufferableResponseEnum.PassThrough"/>, or
        /// under <see cref="UnbufferableResponseEnum.Stream"/> relayed through the event transform (<c>text/event-stream</c>)
        /// or the chunk transform (anything else), or answered with 502 when that delegate is missing or the body is
        /// encoded. Returns false when the request has been answered: that 502, or 500 or 504 for a transform that threw,
        /// left an invalid result, or timed out. Nothing has been sent to the client when it runs.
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
            GatewayResponseModeEnum streamMode = GatewayResponseModeEnum.None;
            GatewayResponseModeEnum effective = plan.EffectiveMode;
            bool encoded = IsEncodedBody(view.Headers.Get("Content-Encoding"));
            bool unbufferable = false;

            if (view.HasBody)
            {
                if (effective == GatewayResponseModeEnum.Buffered)
                {
                    if (view.IsEventStream || !view.BodyInMemory || view.Body.Length > plan.LimitBytes)
                    {
                        unbufferable = true;
                    }
                    else if (encoded)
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
                else if (effective == GatewayResponseModeEnum.EventStream && view.IsEventStream)
                {
                    if (encoded) unbufferable = true;
                    else streamMode = GatewayResponseModeEnum.EventStream;
                }
                else if (effective == GatewayResponseModeEnum.Stream)
                {
                    if (encoded) unbufferable = true;
                    else streamMode = GatewayResponseModeEnum.Stream;
                }
            }

            string endpointId = endpoint.Identifier;
            if (unbufferable && plan.OnUnbufferable == UnbufferableResponseEnum.Stream)
            {
                // SB-2: transform the response as a stream instead, when the body can be read as one and the delegate is there.
                GatewayResponseModeEnum fallback = view.IsEventStream ? GatewayResponseModeEnum.EventStream : GatewayResponseModeEnum.Stream;
                bool assigned = fallback == GatewayResponseModeEnum.EventStream ? plan.TransformEvent != null : plan.TransformChunk != null;
                if (!encoded && assigned)
                {
                    unbufferable = false;
                    streamMode = fallback;
                    plan.EffectiveMode = fallback;
                }
            }

            if (unbufferable && plan.OnUnbufferable != UnbufferableResponseEnum.PassThrough)
            {
                _Logging.Warn(_Header + "origin " + origin.Identifier + " response for request " + facts.RequestId + " on endpoint " + endpointId + " cannot be buffered or streamed for the response transform (no length, over the limit, an event stream, a missing stream transform, or an unsupported encoding); answering 502");
                SwitchboardTelemetry.RecordResponseModeResolved(endpointId, plan.Mode.ToString(), "Unbufferable");
                HookTelemetry.End(null, HookNameFor(effective), HookTelemetry.Outcome.Unbufferable, -1, null);
                await FailTransformedResponseAsync(ctx, facts, endpoint, view, captureContext, HookTelemetry.Outcome.Unbufferable).ConfigureAwait(false);
                return false;
            }

            view.TransformEvents = streamMode == GatewayResponseModeEnum.EventStream;
            view.TransformChunks = streamMode == GatewayResponseModeEnum.Stream;
            SwitchboardTelemetry.RecordResponseModeResolved(endpointId, plan.Mode.ToString(), (streamMode != GatewayResponseModeEnum.None ? streamMode : mode).ToString());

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
                StreamMode = streamMode,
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

            HookTelemetry.End(activity, HookTelemetry.HookName.Response, HookTelemetry.Outcome.Transform, seconds, null);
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
        /// event to <see cref="SwitchboardCallbacks.TransformEvent"/>, and send what it forwards, with the events it emits
        /// before and after it (SB-2), as soon as the read that completed it is handled. Unchanged events keep their bytes;
        /// blank lines between events and a leading byte order mark pass through; an unfinished event at the end of the
        /// stream is dropped, as clients drop it. With <see cref="ResponseTransformPlan.NotifyStreamEnd"/> the transform is
        /// called once more when the origin's stream ended normally. The relay is strictly serial (one origin read, its
        /// transforms, one awaited client write), so memory per stream is bounded by the read buffer, one pending event, and
        /// the output of one read. Returns null when the stream ended normally (the caller sends the final chunk), or the
        /// outcome when the relay stopped: the client went away, or the stream failed (a transform that threw, timed out,
        /// or left or emitted an invalid event, or an event over the item limit). A failure before any byte was sent is
        /// answered with 500, 504, or 502; after that the client connection is closed. Origin read failures and the idle
        /// timeout propagate as exceptions, as in the plain relay.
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
            EventRelayProgress progress,
            int statusCode,
            string contentType)
        {
            Func<GatewayEventStreamContext, CancellationToken, Task> transform = plan.TransformEvent;
            string endpointId = endpoint.Identifier;
            // The one place a pending event is held. SB-5: the bytes it holds are reserved from the hook buffer budget before
            // each read is added, and released as events are taken; the reservation goes when the relay ends, however.
            ServerSentEventParser parser = new ServerSentEventParser(plan.ItemLimitBytes);
            using HookBufferLease itemLease = _HookBuffers.Lease(HookBufferTelemetry.Kind.Event);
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
                    if (!itemLease.TryResize(parser.PendingBytes + read))
                    {
                        _Logging.Warn(_Header + "the hook buffer budget cannot hold a server-sent event from origin " + origin.Identifier + " for request " + facts.RequestId + " on endpoint " + endpointId + "; failing the stream as over the item limit");
                        HookTelemetry.End(null, HookTelemetry.HookName.Event, HookTelemetry.Outcome.Error, -1, HookTelemetry.Reason.EventTooLarge);
                        return await FailTransformedStreamAsync(ctx, facts, endpoint, captureContext, HookTelemetry.Reason.EventTooLarge, null, progress, "event").ConfigureAwait(false);
                    }
                    parser.Append(new ReadOnlySpan<byte>(buffer, 0, read));
                }

                MemoryStream output = null;
                while (parser.TryRead(out byte[] block, out bool isBom))
                {
                    if (isBom)
                    {
                        output ??= new MemoryStream();
                        output.Write(block, 0, block.Length);
                        continue;
                    }

                    GatewayServerSentEvent ev = GatewayServerSentEvent.Parse(block);
                    if (ev.Fields.Count == 0)
                    {
                        // Blank lines between events pass through as they are.
                        output ??= new MemoryStream();
                        output.Write(block, 0, block.Length);
                        continue;
                    }

                    output ??= new MemoryStream();
                    string failure = await TransformOneEventAsync(ctx, facts, origin, plan, transform, ev, sequence++, false, statusCode, contentType, endpointId, clientToken, output).ConfigureAwait(false);
                    if (failure != null) return await StopEventStreamAsync(ctx, facts, endpoint, origin, plan, captureContext, requestGuid, failure, output, progress).ConfigureAwait(false);
                }

                // Events taken are let go once transformed; only the pending part of the next one stays reserved.
                itemLease.TryResize(parser.PendingBytes);

                if (parser.TooLarge)
                {
                    _Logging.Warn(_Header + "a server-sent event from origin " + origin.Identifier + " is larger than the " + plan.ItemLimitBytes + " byte limit of the event transform for request " + facts.RequestId + " on endpoint " + endpointId);
                    HookTelemetry.End(null, HookTelemetry.HookName.Event, HookTelemetry.Outcome.Error, -1, HookTelemetry.Reason.EventTooLarge);
                    return await FailTransformedStreamAsync(ctx, facts, endpoint, captureContext, HookTelemetry.Reason.EventTooLarge, output, progress, "event").ConfigureAwait(false);
                }

                if (ended && plan.NotifyStreamEnd)
                {
                    // SB-2: the origin's stream ended normally; the transform may emit trailing events before the end.
                    output ??= new MemoryStream();
                    string failure = await TransformOneEventAsync(ctx, facts, origin, plan, transform, new GatewayServerSentEvent(), sequence, true, statusCode, contentType, endpointId, clientToken, output).ConfigureAwait(false);
                    if (failure != null) return await StopEventStreamAsync(ctx, facts, endpoint, origin, plan, captureContext, requestGuid, failure, output, progress).ConfigureAwait(false);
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
        /// Call the event transform for one event (or the end of the stream) and write what it sends to
        /// <paramref name="output"/>: the events emitted before it, the event unless dropped, the events emitted after it.
        /// Returns null on success, else the failure reason (the transform threw, timed out, or was cancelled; an event it
        /// left or emitted is invalid; an emitted event is over the item limit).
        /// </summary>
        private async Task<string> TransformOneEventAsync(
            HttpContextBase ctx,
            RequestFacts facts,
            OriginServer origin,
            ResponseTransformPlan plan,
            Func<GatewayEventStreamContext, CancellationToken, Task> transform,
            GatewayServerSentEvent ev,
            long sequence,
            bool endOfStream,
            int statusCode,
            string contentType,
            string endpointId,
            CancellationToken clientToken,
            MemoryStream output)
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
                StatusCode = statusCode,
                ContentType = contentType,
                IsEndOfStream = endOfStream,
                Sequence = sequence,
                Event = ev
            };

            long started = Stopwatch.GetTimestamp();
            string failure = await InvokeTransformAsync(transform, context, plan.TimeoutMs, clientToken, HookTelemetry.HookName.Event, facts, endpointId).ConfigureAwait(false);
            double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;

            bool sendEvent = !endOfStream && !context.Dropped;
            List<byte[]> before = null;
            List<byte[]> after = null;
            byte[] current = null;
            if (failure == null)
            {
                List<string> problems = new List<string>();
                if (sendEvent)
                {
                    if (context.Event == null) problems.Add("Event is null.");
                    else problems.AddRange(context.Event.Validate());
                }
                before = EmittedEvents(context.Before, problems, plan.ItemLimitBytes, out bool beforeTooLarge);
                after = EmittedEvents(context.After, problems, plan.ItemLimitBytes, out bool afterTooLarge);
                if (beforeTooLarge || afterTooLarge)
                {
                    _Logging.Warn(_Header + "event transform emitted an event larger than the " + plan.ItemLimitBytes + " byte item limit for request " + facts.RequestId + " on endpoint " + endpointId);
                    failure = HookTelemetry.Reason.EventTooLarge;
                }
                else if (problems.Count > 0)
                {
                    _Logging.Warn(_Header + "event transform left or emitted an invalid event for request " + facts.RequestId + " on endpoint " + endpointId + ": " + String.Join(" ", problems));
                    failure = HookTelemetry.Reason.InvalidResponse;
                }
                if (failure == null && sendEvent) current = context.Event.ToBytes();
            }

            if (failure != null)
            {
                bool timedOut = failure == HookTelemetry.Reason.Timeout;
                HookTelemetry.End(activity, HookTelemetry.HookName.Event, timedOut ? HookTelemetry.Outcome.Timeout : HookTelemetry.Outcome.Error, seconds, failure);
                if (timedOut) _Logging.Warn(_Header + "event transform did not finish within " + plan.TimeoutMs + " ms for request " + facts.RequestId + " on endpoint " + endpointId);
                return failure;
            }

            HookTelemetry.End(activity, HookTelemetry.HookName.Event, sendEvent || endOfStream ? HookTelemetry.Outcome.Forward : HookTelemetry.Outcome.Drop, seconds, null);
            if (before != null) foreach (byte[] item in before) output.Write(item, 0, item.Length);
            if (current != null && current.Length > 0) output.Write(current, 0, current.Length);
            if (after != null) foreach (byte[] item in after) output.Write(item, 0, item.Length);
            return null;
        }

        /// <summary>
        /// The bytes of emitted events, each validated and checked against the item limit.
        /// </summary>
        private static List<byte[]> EmittedEvents(IReadOnlyList<GatewayServerSentEvent> events, List<string> problems, long limit, out bool tooLarge)
        {
            tooLarge = false;
            if (events == null || events.Count == 0) return null;
            List<byte[]> bytes = new List<byte[]>(events.Count);
            foreach (GatewayServerSentEvent ev in events)
            {
                List<string> found = ev.Validate();
                if (found.Count > 0)
                {
                    problems.AddRange(found);
                    continue;
                }
                byte[] data = ev.ToBytes();
                if (data.Length > limit) tooLarge = true;
                bytes.Add(data);
            }
            return bytes;
        }

        /// <summary>
        /// End an event stream whose transform failed: a cancelled call is a client disconnect; anything else fails the
        /// stream (<see cref="FailTransformedStreamAsync"/>).
        /// </summary>
        private async Task<ProxyOutcome?> StopEventStreamAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, OriginServer origin, ResponseTransformPlan plan, RequestCaptureContext captureContext, Guid requestGuid, string failure, MemoryStream output, EventRelayProgress progress)
        {
            if (failure == HookTelemetry.Reason.Cancelled)
            {
                LogClientDisconnected(origin, endpoint, requestGuid, "transforming server-sent events (" + progress.BytesRead + " bytes read from the origin)");
                return ProxyOutcome.ClientDisconnected;
            }
            return await FailTransformedStreamAsync(ctx, facts, endpoint, captureContext, failure, output, progress, "event").ConfigureAwait(false);
        }

        /// <summary>
        /// Relay a response body through the chunk transform (plan item SB-2), the <see cref="GatewayResponseModeEnum.Stream"/>
        /// counterpart of <see cref="RelayTransformedEventsAsync"/>: read up to 16 KiB, cut it into chunks by
        /// <see cref="ResponseTransformPlan.ChunkFraming"/> (each read for <c>Raw</c>; lines, carried across reads, for
        /// <c>Lines</c>), call the transform per chunk, and send what it returns (emitted data before and after, the chunk
        /// unless dropped or replaced) in one write per read, compressed by the endpoint's compression when it applies.
        /// With <see cref="ResponseTransformPlan.NotifyStreamEnd"/> the transform is called once more when the body ended
        /// normally. Strictly serial, with no internal queue: memory per stream is bounded by the read buffer, one pending
        /// line (at most the item limit), and the output of one read; a slow client slows reads from the origin through TCP
        /// flow control. Returns null when the body ended normally (the caller sends the final chunk), or the outcome when
        /// the relay stopped, as <see cref="RelayTransformedEventsAsync"/> does (reason <c>item_too_large</c> for a line or
        /// emitted item over the limit).
        /// </summary>
        private async Task<ProxyOutcome?> RelayTransformedChunksAsync(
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
            EventRelayProgress progress,
            int statusCode,
            string contentType,
            StreamingCompressor compressor)
        {
            Func<GatewayResponseChunkContext, CancellationToken, Task> transform = plan.TransformChunk;
            string endpointId = endpoint.Identifier;
            // The one place a pending line is held. SB-5: the bytes it holds are reserved from the hook buffer budget before
            // each read is added, and released as lines are taken. Raw chunks are single reads and reserve nothing.
            StreamLineFramer framer = plan.ChunkFraming == GatewayChunkFramingEnum.Lines ? new StreamLineFramer(plan.ItemLimitBytes) : null;
            using HookBufferLease itemLease = _HookBuffers.Lease(HookBufferTelemetry.Kind.Line);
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
                    framer?.Complete();
                    ended = true;
                }
                else
                {
                    progress.BytesRead += read;
                    if (framer != null && !itemLease.TryResize(framer.PendingBytes + read))
                    {
                        _Logging.Warn(_Header + "the hook buffer budget cannot hold a line from origin " + origin.Identifier + " for request " + facts.RequestId + " on endpoint " + endpointId + "; failing the stream as over the item limit");
                        HookTelemetry.End(null, HookTelemetry.HookName.Chunk, HookTelemetry.Outcome.Error, -1, HookTelemetry.Reason.ItemTooLarge);
                        return await StopChunkStreamAsync(ctx, facts, endpoint, origin, captureContext, requestGuid, HookTelemetry.Reason.ItemTooLarge, null, progress, compressor).ConfigureAwait(false);
                    }
                    framer?.Append(new ReadOnlySpan<byte>(buffer, 0, read));
                }

                MemoryStream output = null;
                if (framer == null)
                {
                    if (read > 0)
                    {
                        output = new MemoryStream();
                        string failure = await TransformOneChunkAsync(ctx, facts, origin, plan, transform, new ReadOnlyMemory<byte>(buffer, 0, read), sequence++, false, statusCode, contentType, endpointId, clientToken, output).ConfigureAwait(false);
                        if (failure != null) return await StopChunkStreamAsync(ctx, facts, endpoint, origin, captureContext, requestGuid, failure, output, progress, compressor).ConfigureAwait(false);
                    }
                }
                else
                {
                    while (framer.TryRead(out byte[] line))
                    {
                        output ??= new MemoryStream();
                        string failure = await TransformOneChunkAsync(ctx, facts, origin, plan, transform, line, sequence++, false, statusCode, contentType, endpointId, clientToken, output).ConfigureAwait(false);
                        if (failure != null) return await StopChunkStreamAsync(ctx, facts, endpoint, origin, captureContext, requestGuid, failure, output, progress, compressor).ConfigureAwait(false);
                    }

                    itemLease.TryResize(framer.PendingBytes);

                    if (framer.TooLarge)
                    {
                        _Logging.Warn(_Header + "a line from origin " + origin.Identifier + " is larger than the " + plan.ItemLimitBytes + " byte limit of the chunk transform for request " + facts.RequestId + " on endpoint " + endpointId);
                        HookTelemetry.End(null, HookTelemetry.HookName.Chunk, HookTelemetry.Outcome.Error, -1, HookTelemetry.Reason.ItemTooLarge);
                        return await StopChunkStreamAsync(ctx, facts, endpoint, origin, captureContext, requestGuid, HookTelemetry.Reason.ItemTooLarge, output, progress, compressor).ConfigureAwait(false);
                    }
                }

                if (ended && plan.NotifyStreamEnd)
                {
                    // The origin's body ended normally; the transform may emit trailing data before the end.
                    output ??= new MemoryStream();
                    string failure = await TransformOneChunkAsync(ctx, facts, origin, plan, transform, ReadOnlyMemory<byte>.Empty, sequence, true, statusCode, contentType, endpointId, clientToken, output).ConfigureAwait(false);
                    if (failure != null) return await StopChunkStreamAsync(ctx, facts, endpoint, origin, captureContext, requestGuid, failure, output, progress, compressor).ConfigureAwait(false);
                }

                if (output == null || output.Length == 0) continue;
                byte[] data = output.ToArray();
                if (compressor != null) data = compressor.Write(data);
                // An empty non-final chunk would end the chunked body early.
                if (data.Length == 0) continue;
                if (!await ctx.Response.SendChunk(data, false, clientToken).ConfigureAwait(false))
                {
                    LogClientDisconnected(origin, endpoint, requestGuid, "relaying a transformed stream (" + progress.BytesRead + " bytes read from the origin)");
                    return ProxyOutcome.ClientDisconnected;
                }
                progress.BytesSent += data.Length;
            }

            return null;
        }

        /// <summary>
        /// Call the chunk transform for one chunk (or the end of the body) and write what it sends to
        /// <paramref name="output"/>: data emitted before it, the chunk (or its replacement) unless dropped, data emitted
        /// after it. Returns null on success, else the failure reason (the transform threw, timed out, or was cancelled;
        /// emitted data over the item limit).
        /// </summary>
        private async Task<string> TransformOneChunkAsync(
            HttpContextBase ctx,
            RequestFacts facts,
            OriginServer origin,
            ResponseTransformPlan plan,
            Func<GatewayResponseChunkContext, CancellationToken, Task> transform,
            ReadOnlyMemory<byte> data,
            long sequence,
            bool endOfStream,
            int statusCode,
            string contentType,
            string endpointId,
            CancellationToken clientToken,
            MemoryStream output)
        {
            Activity activity = HookTelemetry.Start(HookTelemetry.HookName.Chunk, endpointId);
            GatewayResponseChunkContext context = new GatewayResponseChunkContext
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
                StatusCode = statusCode,
                ContentType = contentType,
                Sequence = sequence,
                Data = data,
                IsEndOfStream = endOfStream
            };

            long started = Stopwatch.GetTimestamp();
            string failure = await InvokeTransformAsync(transform, context, plan.TimeoutMs, clientToken, HookTelemetry.HookName.Chunk, facts, endpointId).ConfigureAwait(false);
            double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;

            if (failure == null && (TooLargeItem(context.Before, plan.ItemLimitBytes) || TooLargeItem(context.After, plan.ItemLimitBytes)))
            {
                _Logging.Warn(_Header + "chunk transform emitted data larger than the " + plan.ItemLimitBytes + " byte item limit for request " + facts.RequestId + " on endpoint " + endpointId);
                failure = HookTelemetry.Reason.ItemTooLarge;
            }

            if (failure != null)
            {
                bool timedOut = failure == HookTelemetry.Reason.Timeout;
                HookTelemetry.End(activity, HookTelemetry.HookName.Chunk, timedOut ? HookTelemetry.Outcome.Timeout : HookTelemetry.Outcome.Error, seconds, failure);
                if (timedOut) _Logging.Warn(_Header + "chunk transform did not finish within " + plan.TimeoutMs + " ms for request " + facts.RequestId + " on endpoint " + endpointId);
                return failure;
            }

            string outcome = endOfStream || (!context.Dropped && !context.Replaced)
                ? HookTelemetry.Outcome.Forward
                : (context.Dropped ? HookTelemetry.Outcome.Drop : HookTelemetry.Outcome.Transform);
            HookTelemetry.End(activity, HookTelemetry.HookName.Chunk, outcome, seconds, null);

            WriteItems(output, context.Before);
            if (!endOfStream && !context.Dropped)
            {
                ReadOnlyMemory<byte> send = context.Replacement ?? data;
                if (send.Length > 0) output.Write(send.Span);
            }
            WriteItems(output, context.After);
            return null;
        }

        private static bool TooLargeItem(IReadOnlyList<ReadOnlyMemory<byte>> items, long limit)
        {
            if (items == null) return false;
            foreach (ReadOnlyMemory<byte> item in items)
            {
                if (item.Length > limit) return true;
            }
            return false;
        }

        private static void WriteItems(MemoryStream output, IReadOnlyList<ReadOnlyMemory<byte>> items)
        {
            if (items == null) return;
            foreach (ReadOnlyMemory<byte> item in items)
            {
                if (item.Length > 0) output.Write(item.Span);
            }
        }

        /// <summary>
        /// End a chunk stream whose transform failed: a cancelled call is a client disconnect; anything else fails the
        /// stream, sending what this read already produced first (compressed when the response is).
        /// </summary>
        private async Task<ProxyOutcome?> StopChunkStreamAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, OriginServer origin, RequestCaptureContext captureContext, Guid requestGuid, string failure, MemoryStream output, EventRelayProgress progress, StreamingCompressor compressor)
        {
            if (failure == HookTelemetry.Reason.Cancelled)
            {
                LogClientDisconnected(origin, endpoint, requestGuid, "transforming a stream (" + progress.BytesRead + " bytes read from the origin)");
                return ProxyOutcome.ClientDisconnected;
            }
            MemoryStream pending = output;
            if (compressor != null && output != null && output.Length > 0)
            {
                byte[] compressed = compressor.Write(output.ToArray());
                pending = new MemoryStream(compressed, false);
            }
            return await FailTransformedStreamAsync(ctx, facts, endpoint, captureContext, failure, pending, progress, "chunk").ConfigureAwait(false);
        }

        /// <summary>
        /// End an event or chunk stream the transform step could not continue. Data already produced by this read is sent
        /// first. Before any byte reached the client, the request is answered (500, 504, or 502 for an item over the
        /// limit); after that the client connection is closed so the client sees the stream end early.
        /// </summary>
        private async Task<ProxyOutcome?> FailTransformedStreamAsync(HttpContextBase ctx, RequestFacts facts, ApiEndpoint endpoint, RequestCaptureContext captureContext, string reason, MemoryStream pending, EventRelayProgress progress, string kind)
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

            string what = kind == "event" ? "server-sent event stream" : "transformed stream";
            _Logging.Warn(_Header + "closing the " + what + " of request " + facts.RequestId + " on endpoint " + endpoint.Identifier + " after the " + kind + " transform failed (" + reason + ")");
            if (captureContext != null) captureContext.ErrorMessage = (kind == "event" ? "Event" : "Chunk") + " transform failed after the response started (" + reason + ")";
            AbortClientConnection(ctx);
            return ProxyOutcome.Completed;
        }

        private static string HookNameFor(GatewayResponseModeEnum mode)
        {
            if (mode == GatewayResponseModeEnum.EventStream) return HookTelemetry.HookName.Event;
            if (mode == GatewayResponseModeEnum.Stream) return HookTelemetry.HookName.Chunk;
            return HookTelemetry.HookName.Response;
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
            else if (reason == HookTelemetry.Reason.EventTooLarge || reason == HookTelemetry.Reason.ItemTooLarge || reason == HookTelemetry.Outcome.Unbufferable)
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
