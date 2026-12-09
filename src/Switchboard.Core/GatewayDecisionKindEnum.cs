namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a <see cref="GatewayDecision"/> asks the gateway to do.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum GatewayDecisionKindEnum
    {
        /// <summary>
        /// Proxy the request, with the decision's rewrites and identity applied. The default.
        /// </summary>
        [EnumMember(Value = "Continue")]
        Continue,

        /// <summary>
        /// Answer the request with the decision's status, content type, headers, and body, without contacting an
        /// origin.
        /// </summary>
        [EnumMember(Value = "Respond")]
        Respond
    }
}
