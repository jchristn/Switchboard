namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How a request body filter (<see cref="SwitchboardCallbacks.RequestBodyFilters"/>,
    /// <see cref="SwitchboardCallbacks.FilterRequestBody"/>) may change the body it passes to the origin, chosen per request by
    /// <see cref="GatewayDecision.RequestBodyFilterMode"/> (added in 7.3.0). Values are only ever appended, so a
    /// <c>switch</c> over this enum should keep a default branch.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum GatewayRequestBodyFilterModeEnum
    {
        /// <summary>
        /// No filter. The body goes to the origin as it does without one. The default.
        /// </summary>
        [EnumMember(Value = "None")]
        None,

        /// <summary>
        /// The filter must return exactly the bytes it read, in order. It may hold bytes back and release them later, and it
        /// may reject the body, but the origin gets the client's length and framing: a declared <c>Content-Length</c> is kept,
        /// a chunked body stays chunked. Output longer than the input read so far, or a different total, fails the request
        /// (hook error reason <c>invalid_length</c>). The mode for verifiers: signatures, checksums, scanners, and limits.
        /// </summary>
        [EnumMember(Value = "Inspect")]
        Inspect,

        /// <summary>
        /// The filter may return any bytes. A streamed body is sent to the origin without a <c>Content-Length</c> (chunked
        /// on HTTP/1.1, DATA frames on HTTP/2 and HTTP/3); a body already in memory is sent with the length of the filter's
        /// output. The decision is responsible for any header that describes the body (<see cref="GatewayDecision.SetHeader"/>,
        /// <see cref="GatewayDecision.RemoveHeader"/>). The output still counts against the endpoint's
        /// <c>MaxRequestBodySize</c> as the client's bytes do.
        /// </summary>
        [EnumMember(Value = "Transform")]
        Transform
    }
}
