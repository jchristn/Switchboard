namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What happens when a response asked for in <see cref="GatewayResponseModeEnum.Buffered"/> mode cannot be buffered (no
    /// length, larger than the limit, or compressed with a coding Switchboard cannot decode), or an
    /// <see cref="GatewayResponseModeEnum.EventStream"/> or <see cref="GatewayResponseModeEnum.Stream"/> stream is
    /// compressed (<see cref="GatewayDecision.OnUnbufferableResponse"/>). Values are only ever appended
    /// (<see cref="Stream"/> in 7.2.0).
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
        Fail502,

        /// <summary>
        /// Transform the response as a stream instead: <see cref="GatewayResponseModeEnum.EventStream"/> for
        /// <c>text/event-stream</c>, otherwise <see cref="GatewayResponseModeEnum.Stream"/>. When the needed transform
        /// delegate is not assigned, or the body is compressed, answer 502 as <see cref="Fail502"/>. Added in 7.2.0.
        /// </summary>
        [EnumMember(Value = "Stream")]
        Stream
    }
}
