namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How the response transforms see the origin's response (<see cref="GatewayDecision.ResponseMode"/>). Responses
    /// without a body (HEAD, 204, 304) get <see cref="HeadersOnly"/> semantics in every mode but <see cref="None"/>; gRPC
    /// responses ignore the mode.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum GatewayResponseModeEnum
    {
        /// <summary>
        /// The response is relayed as it is today. The default.
        /// </summary>
        [EnumMember(Value = "None")]
        None,

        /// <summary>
        /// <see cref="SwitchboardCallbacks.TransformResponse"/> sees the status and headers and may change the headers.
        /// The body is relayed untouched, streamed as usual.
        /// </summary>
        [EnumMember(Value = "HeadersOnly")]
        HeadersOnly,

        /// <summary>
        /// <see cref="SwitchboardCallbacks.TransformResponse"/> sees and may replace the status, headers, and body of a
        /// response whose <c>Content-Length</c> is no larger than <see cref="GatewayDecision.ResponseBufferLimitBytes"/>.
        /// The origin is asked for an uncompressed body. Other responses follow
        /// <see cref="GatewayDecision.OnUnbufferableResponse"/>.
        /// </summary>
        [EnumMember(Value = "Buffered")]
        Buffered,

        /// <summary>
        /// For a <c>text/event-stream</c> response, <see cref="SwitchboardCallbacks.TransformEvent"/> is called once per
        /// complete event and may forward, change, or drop it; <see cref="SwitchboardCallbacks.TransformResponse"/>, when
        /// assigned, sees the head as in <see cref="HeadersOnly"/>. Other responses get <see cref="HeadersOnly"/>
        /// semantics. The origin is asked for an uncompressed body.
        /// </summary>
        [EnumMember(Value = "EventStream")]
        EventStream
    }
}
