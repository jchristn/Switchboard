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
        /// The body was read into memory and is in <see cref="GatewayDecisionContext.Body"/>. Requires the endpoint's
        /// <c>Hooks.DecisionBodyLimitBytes</c> (plan item E4).
        /// </summary>
        [EnumMember(Value = "Buffered")]
        Buffered,

        /// <summary>
        /// The request has a body that is streamed to the origin and not shown to the hook: chunked, gRPC, or on an
        /// endpoint that buffers no bodies for the hook.
        /// </summary>
        [EnumMember(Value = "Streamed")]
        Streamed,

        /// <summary>
        /// The body declares a length over the endpoint's <c>Hooks.DecisionBodyLimitBytes</c>; it is streamed and not
        /// shown to the hook (plan item E4).
        /// </summary>
        [EnumMember(Value = "TooLarge")]
        TooLarge
    }
}
