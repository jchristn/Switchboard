namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What happens when a response asked for in <see cref="GatewayResponseModeEnum.Buffered"/> mode cannot be buffered (no
    /// length, larger than the limit, or compressed with a coding Switchboard cannot decode), or an
    /// <see cref="GatewayResponseModeEnum.EventStream"/> stream is compressed
    /// (<see cref="GatewayDecision.OnUnbufferableResponse"/>).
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
        /// Answer 502 <c>BadGateway</c> instead of the response (gateway rejection policy <c>response_unbufferable</c>).
        /// </summary>
        [EnumMember(Value = "Fail502")]
        Fail502
    }
}
