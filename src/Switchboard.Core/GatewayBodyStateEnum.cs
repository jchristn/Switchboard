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
        /// The request has a body that is streamed to the origin and not shown to the hook: chunked, gRPC, on an endpoint
        /// that buffers no bodies for the hook, or on a route outside its <c>Hooks.DecisionBodyRoutes</c>. Nothing was read.
        /// </summary>
        [EnumMember(Value = "Streamed")]
        Streamed,

        /// <summary>
        /// The body is longer than the endpoint's <c>Hooks.DecisionBodyLimitBytes</c> (its declared length, its decoded
        /// length, or its length when HTTP/2 or HTTP/3 already read it) or declares more than <c>MaxRequestBodySize</c>.
        /// It is not shown to the hook and nothing more of it is read; it is streamed as usual, or answered with 413 by the
        /// body size step when over <c>MaxRequestBodySize</c>.
        /// </summary>
        [EnumMember(Value = "TooLarge")]
        TooLarge
    }
}
