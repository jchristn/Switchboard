namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What happens when a response asked for in <see cref="GatewayResponseModeEnum.Buffered"/> mode cannot be buffered (no
    /// length, or larger than the limit) (<see cref="GatewayDecision.OnUnbufferableResponse"/>). Used from plan item E5.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum UnbufferableResponseEnum
    {
        /// <summary>
        /// Relay the response untouched, with <c>HeadersOnly</c> semantics. The default.
        /// </summary>
        [EnumMember(Value = "PassThrough")]
        PassThrough,

        /// <summary>
        /// Answer 502 <c>BadGateway</c> instead of the response.
        /// </summary>
        [EnumMember(Value = "Fail502")]
        Fail502
    }
}
