namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How the response transforms see the origin's response (<see cref="GatewayDecision.ResponseMode"/>). Responses
    /// without a body (HEAD, 204, 304) get <see cref="HeadersOnly"/> semantics in every mode but <see cref="None"/>; gRPC
    /// responses ignore the mode. Values are only ever appended (<see cref="Stream"/> and <see cref="ByContentType"/> in
    /// 7.2.0), so a <c>switch</c> over this enum should keep a default branch.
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
        EventStream,

        /// <summary>
        /// The body is relayed as it arrives through <see cref="SwitchboardCallbacks.TransformChunk"/> (or a keyed chunk
        /// transform, <see cref="SwitchboardCallbacks.ChunkTransforms"/>), one chunk or one line at a time
        /// (<see cref="GatewayDecision.ChunkFraming"/>); <see cref="SwitchboardCallbacks.TransformResponse"/>, when
        /// assigned, sees the head as in <see cref="HeadersOnly"/>. The origin is asked for an uncompressed body; a
        /// compressed body follows <see cref="GatewayDecision.OnUnbufferableResponse"/>. Added in 7.2.0.
        /// </summary>
        [EnumMember(Value = "Stream")]
        Stream,

        /// <summary>
        /// The mode is chosen when the origin's headers arrive, from its <c>Content-Type</c>, by the first matching rule of
        /// <see cref="GatewayDecision.ResponseModeRules"/> (or the endpoint's <c>Hooks.ResponseModeRules</c>, or
        /// <see cref="GatewayResponseModeRule.Defaults"/>). A response no rule matches gets <see cref="HeadersOnly"/>
        /// semantics. The origin is asked for an uncompressed body. Added in 7.2.0.
        /// </summary>
        [EnumMember(Value = "ByContentType")]
        ByContentType
    }
}
