#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The response transform a request's decision asked for (plan item E5), fixed when the decision is accepted: the mode,
    /// the buffer limit, what to do with a response that cannot be buffered, and the transform delegates and timeout read
    /// once from the current <see cref="SwitchboardCallbacks"/>, so a later reassignment never half-applies. Each delegate
    /// is resolved by the endpoint's handler key (plan item SB-4): the keyed registry entry, else the single delegate. Exists only
    /// for a request whose decision set a <see cref="GatewayDecision.ResponseMode"/> other than
    /// <see cref="GatewayResponseModeEnum.None"/>. Not thread-safe; one per request.
    /// </summary>
    internal sealed class ResponseTransformPlan
    {
        #region Internal-Members

        /// <summary>
        /// The requested mode; never <see cref="GatewayResponseModeEnum.None"/>.
        /// </summary>
        internal GatewayResponseModeEnum Mode { get; init; } = GatewayResponseModeEnum.HeadersOnly;

        /// <summary>
        /// Largest buffered body or event, in bytes.
        /// </summary>
        internal long LimitBytes { get; init; } = GatewayDecision.DefaultResponseBufferLimitBytes;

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
        /// <see cref="GatewayResponseModeEnum.Buffered"/> and <see cref="GatewayResponseModeEnum.EventStream"/>, whose
        /// transforms read the body.
        /// </summary>
        internal bool WantsIdentity => Mode == GatewayResponseModeEnum.Buffered || Mode == GatewayResponseModeEnum.EventStream;

        #endregion
    }
}
