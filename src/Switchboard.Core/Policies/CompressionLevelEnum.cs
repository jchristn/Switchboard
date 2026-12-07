namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How hard the compressor works, trading CPU time for response size.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum CompressionLevelEnum
    {
        /// <summary>
        /// Least CPU per response; most of the size reduction for text. The default.
        /// </summary>
        [EnumMember(Value = "Fastest")]
        Fastest,
        /// <summary>
        /// A balance of CPU time and size.
        /// </summary>
        [EnumMember(Value = "Optimal")]
        Optimal,
        /// <summary>
        /// Smallest output at a noticeably higher CPU cost. Suited to large, rarely changing responses.
        /// </summary>
        [EnumMember(Value = "SmallestSize")]
        SmallestSize
    }
}
