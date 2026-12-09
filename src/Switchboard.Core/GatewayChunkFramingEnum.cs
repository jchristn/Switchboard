namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How the body of a <see cref="GatewayResponseModeEnum.Stream"/> response is cut into the items the chunk transform
    /// (<see cref="SwitchboardCallbacks.TransformChunk"/>) is called with (<see cref="GatewayDecision.ChunkFraming"/>).
    /// Added in 7.2.0. Values are only ever appended.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum GatewayChunkFramingEnum
    {
        /// <summary>
        /// Each read from the origin, up to 16 KiB, is one chunk. Chunk boundaries carry no meaning: the same body may be
        /// cut differently on another request. The default.
        /// </summary>
        [EnumMember(Value = "Raw")]
        Raw,

        /// <summary>
        /// One chunk per line ending in LF, the LF (and a CR before it) included, for newline-delimited formats such as
        /// <c>application/x-ndjson</c>. A partial line is carried across reads; a final line without LF is delivered as a
        /// chunk when the body ends. A line longer than <see cref="GatewayDecision.StreamItemLimitBytes"/> (or
        /// <see cref="GatewayDecision.ResponseBufferLimitBytes"/>) fails the stream.
        /// </summary>
        [EnumMember(Value = "Lines")]
        Lines
    }
}
