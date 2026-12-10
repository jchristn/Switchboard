namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What the decision hook can see of a request body (<see cref="GatewayDecisionContext.BodyState"/>).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum GatewayBodyStateEnum
    {
        /// <summary>
        /// The request has no body.
        /// </summary>
        [EnumMember(Value = "None")]
        None,

        /// <summary>
        /// The body was read into memory and is in <see cref="GatewayDecisionContext.Body"/> (decoded, when the endpoint
        /// has <c>Compression.DecompressRequests</c>). Requires the endpoint's <c>Hooks.DecisionBodyLimitBytes</c>. Only a
        /// buffered body can be replaced with <see cref="GatewayDecision.ReplaceBody"/>.
        /// </summary>
        [EnumMember(Value = "Buffered")]
        Buffered,

        /// <summary>
        /// The request has a body that is streamed to the origin and not shown to the hook: chunked (unless the endpoint sets
        /// <c>Hooks.DecisionBodyBufferUnknownLength</c>), gRPC, on an endpoint that buffers no bodies for the hook, or on a
        /// route outside its <c>Hooks.DecisionBodyRoutes</c>. Nothing was read.
        /// </summary>
        [EnumMember(Value = "Streamed")]
        Streamed,

        /// <summary>
        /// The body is longer than the endpoint's <c>Hooks.DecisionBodyLimitBytes</c> (its declared length, its decoded
        /// length, its length when HTTP/2 or HTTP/3 already read it, or, with <c>Hooks.DecisionBodyBufferUnknownLength</c>,
        /// the bytes read of a body without a length) or declares more than <c>MaxRequestBodySize</c>. It is not shown to
        /// the hook and nothing more of it is read; it is streamed as usual (a body without a length with the bytes already
        /// read sent first), or answered with 413 by the body size step when over <c>MaxRequestBodySize</c>.
        /// </summary>
        [EnumMember(Value = "TooLarge")]
        TooLarge,

        /// <summary>
        /// The body fits the endpoint's <c>Hooks.DecisionBodyLimitBytes</c>, but the instance's hook buffer budget
        /// (<c>SwitchboardSettings.HookBuffers.MaxTotalBytes</c>) cannot hold it now, so it is not read for the hook and is
        /// streamed to the origin as usual. A body without a length (<c>Hooks.DecisionBodyBufferUnknownLength</c>) that
        /// passes the budget while it is read is forwarded with the bytes already read sent first. The hook decides; a
        /// typical host answers 503 so the client retries later, since forwarding an uninspected body defeats the
        /// inspection. Never reported while the budget is 0 (no limit). Added in 7.2.0.
        /// </summary>
        [EnumMember(Value = "OverBudget")]
        OverBudget
    }
}
