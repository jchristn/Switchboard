namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How the response transform hook sees the origin's response (<see cref="GatewayDecision.ResponseMode"/>). Validated
    /// and carried since 7.1.0; the transforms themselves are plan item E5, and until then every value behaves as <c>None</c>.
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
        /// The transform sees the status and headers and may change the headers.
        /// </summary>
        [EnumMember(Value = "HeadersOnly")]
        HeadersOnly,

        /// <summary>
        /// The transform sees and may replace the status, headers, and body of a response no larger than
        /// <see cref="GatewayDecision.ResponseBufferLimitBytes"/>.
        /// </summary>
        [EnumMember(Value = "Buffered")]
        Buffered,

        /// <summary>
        /// The event transform is called once per server-sent event.
        /// </summary>
        [EnumMember(Value = "EventStream")]
        EventStream
    }
}
