#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The response transform a request's decision asked for (plan item E5), fixed when the decision is accepted: the mode,
    /// the buffer limit, what to do with a response that cannot be buffered, and the transform delegates and timeout read
    /// once from the current <see cref="SwitchboardCallbacks"/>, so a later reassignment never half-applies. Each delegate
    /// is resolved by the endpoint's handler key (plan item SB-4): the keyed registry entry, else the single delegate. Exists only
    /// for a request whose decision set a <see cref="GatewayDecision.ResponseMode"/> other than
    /// <see cref="GatewayResponseModeEnum.None"/>. <see cref="EffectiveMode"/> is set per origin response, when its headers
    /// arrive (plan item SB-2). Not thread-safe; one per request.
    /// </summary>
    internal sealed class ResponseTransformPlan
    {
        #region Internal-Members

        /// <summary>
        /// The requested mode; never <see cref="GatewayResponseModeEnum.None"/>. May be
        /// <see cref="GatewayResponseModeEnum.ByContentType"/>.
        /// </summary>
        internal GatewayResponseModeEnum Mode { get; init; } = GatewayResponseModeEnum.HeadersOnly;

        /// <summary>
        /// The mode of the current origin response: <see cref="Mode"/>, or for
        /// <see cref="GatewayResponseModeEnum.ByContentType"/> the mode of the first matching rule, set by
        /// <see cref="Resolve"/> when the origin's headers arrive. Never <see cref="GatewayResponseModeEnum.ByContentType"/>
        /// once resolved. Everything after the headers uses it.
        /// </summary>
        internal GatewayResponseModeEnum EffectiveMode { get; set; } = GatewayResponseModeEnum.HeadersOnly;

        /// <summary>
        /// The rules of a <see cref="GatewayResponseModeEnum.ByContentType"/> decision (the decision's, the endpoint's, or
        /// the defaults); null for other modes.
        /// </summary>
        internal IReadOnlyList<GatewayResponseModeRule>? Rules { get; init; } = null;

        /// <summary>
        /// Largest buffered body, in bytes.
        /// </summary>
        internal long LimitBytes { get; init; } = GatewayDecision.DefaultResponseBufferLimitBytes;

        /// <summary>
        /// Largest single event, line, or emitted item, in bytes (<see cref="GatewayDecision.StreamItemLimitBytes"/>, else
        /// <see cref="LimitBytes"/>).
        /// </summary>
        internal long ItemLimitBytes { get; init; } = GatewayDecision.DefaultResponseBufferLimitBytes;

        /// <summary>
        /// How a <see cref="GatewayResponseModeEnum.Stream"/> body is cut.
        /// </summary>
        internal GatewayChunkFramingEnum ChunkFraming { get; init; } = GatewayChunkFramingEnum.Raw;

        /// <summary>
        /// True to call the event or chunk transform once more at the end of the stream.
        /// </summary>
        internal bool NotifyStreamEnd { get; init; } = false;

        /// <summary>
        /// True to read a <see cref="GatewayResponseModeEnum.Buffered"/> body without a length into memory.
        /// </summary>
        internal bool BufferUnknownLength { get; init; } = false;

        /// <summary>
        /// What happens to a response that cannot be buffered.
        /// </summary>
        internal UnbufferableResponseEnum OnUnbufferable { get; init; } = UnbufferableResponseEnum.PassThrough;

        /// <summary>
        /// The response transform; may be null only for <see cref="GatewayResponseModeEnum.EventStream"/>.
        /// </summary>
        internal Func<GatewayResponseContext, CancellationToken, Task>? TransformResponse { get; init; } = null;

        /// <summary>
        /// The event transform; set for <see cref="GatewayResponseModeEnum.EventStream"/>.
        /// </summary>
        internal Func<GatewayEventStreamContext, CancellationToken, Task>? TransformEvent { get; init; } = null;

        /// <summary>
        /// The chunk transform; set for <see cref="GatewayResponseModeEnum.Stream"/> (and whenever it is registered).
        /// </summary>
        internal Func<GatewayResponseChunkContext, CancellationToken, Task>? TransformChunk { get; init; } = null;

        /// <summary>
        /// Time one transform call may take, in milliseconds.
        /// </summary>
        internal int TimeoutMs { get; init; } = SwitchboardCallbacks.DefaultHookTimeoutMs;

        /// <summary>
        /// The endpoint's decision handler key.
        /// </summary>
        internal string? HandlerKey { get; init; } = null;

        /// <summary>
        /// The decision's opaque state.
        /// </summary>
        internal object? State { get; init; } = null;

        /// <summary>
        /// True when the origin is asked for an uncompressed body (<c>Accept-Encoding: identity</c>): for
        /// <see cref="GatewayResponseModeEnum.Buffered"/>, <see cref="GatewayResponseModeEnum.EventStream"/>,
        /// <see cref="GatewayResponseModeEnum.Stream"/>, and <see cref="GatewayResponseModeEnum.ByContentType"/>, whose
        /// transforms (may) read the body.
        /// </summary>
        internal bool WantsIdentity =>
            Mode == GatewayResponseModeEnum.Buffered
            || Mode == GatewayResponseModeEnum.EventStream
            || Mode == GatewayResponseModeEnum.Stream
            || Mode == GatewayResponseModeEnum.ByContentType;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Resolve <see cref="EffectiveMode"/> for an origin response, right after its headers arrived and before any body
        /// is read: a response without a body (HEAD, 204, 304) is <see cref="GatewayResponseModeEnum.HeadersOnly"/>; a
        /// <see cref="GatewayResponseModeEnum.ByContentType"/> decision takes the mode of the first rule that matches the
        /// content type (<see cref="GatewayResponseModeEnum.HeadersOnly"/> when none does); any other decision keeps its
        /// mode.
        /// </summary>
        /// <param name="hasBody">True when the response has a body.</param>
        /// <param name="contentType">The origin's <c>Content-Type</c>; null when it sent none.</param>
        /// <returns>The resolved mode.</returns>
        internal GatewayResponseModeEnum Resolve(bool hasBody, string? contentType)
        {
            if (Mode != GatewayResponseModeEnum.ByContentType) EffectiveMode = Mode;
            else if (!hasBody) EffectiveMode = GatewayResponseModeEnum.HeadersOnly;
            else EffectiveMode = GatewayResponseModeRule.FirstMatch(Rules, contentType)?.Mode ?? GatewayResponseModeEnum.HeadersOnly;
            return EffectiveMode;
        }

        /// <summary>
        /// True when the body of the current response is read as it arrives for the chunk transform, whatever its length.
        /// </summary>
        /// <param name="hasBody">True when the response has a body.</param>
        internal bool StreamsBody(bool hasBody)
        {
            return hasBody && EffectiveMode == GatewayResponseModeEnum.Stream;
        }

        /// <summary>
        /// True when a body without a length is read into memory for a <see cref="GatewayResponseModeEnum.Buffered"/>
        /// transform (<see cref="BufferUnknownLength"/>); never for a server-sent event stream.
        /// </summary>
        /// <param name="hasBody">True when the response has a body.</param>
        /// <param name="isEventStream">True for a <c>text/event-stream</c> response.</param>
        internal bool BuffersUnknownLength(bool hasBody, bool isEventStream)
        {
            return hasBody && !isEventStream && BufferUnknownLength && EffectiveMode == GatewayResponseModeEnum.Buffered;
        }

        #endregion
    }
}
