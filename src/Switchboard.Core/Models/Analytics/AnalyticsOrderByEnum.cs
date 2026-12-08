namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Order of breakdown rows (<c>orderBy</c> of <c>GET /analytics/breakdown</c>).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AnalyticsOrderByEnum
    {
        /// <summary>
        /// Requests or connections, descending.
        /// </summary>
        [EnumMember(Value = "Count")]
        Count,

        /// <summary>
        /// Client and server errors, descending.
        /// </summary>
        [EnumMember(Value = "Errors")]
        Errors,

        /// <summary>
        /// Error rate, descending.
        /// </summary>
        [EnumMember(Value = "ErrorRate")]
        ErrorRate,

        /// <summary>
        /// Bytes in plus bytes out, descending.
        /// </summary>
        [EnumMember(Value = "Bytes")]
        Bytes,

        /// <summary>
        /// Bytes in, descending.
        /// </summary>
        [EnumMember(Value = "BytesIn")]
        BytesIn,

        /// <summary>
        /// Bytes out, descending.
        /// </summary>
        [EnumMember(Value = "BytesOut")]
        BytesOut,

        /// <summary>
        /// 50th percentile of the latency kind, descending.
        /// </summary>
        [EnumMember(Value = "P50")]
        P50,

        /// <summary>
        /// 95th percentile of the latency kind, descending.
        /// </summary>
        [EnumMember(Value = "P95")]
        P95,

        /// <summary>
        /// 99th percentile of the latency kind, descending.
        /// </summary>
        [EnumMember(Value = "P99")]
        P99,

        /// <summary>
        /// 99.9th percentile of the latency kind, descending.
        /// </summary>
        [EnumMember(Value = "P999")]
        P999,

        /// <summary>
        /// Average of the latency kind, descending.
        /// </summary>
        [EnumMember(Value = "Avg")]
        Avg,

        /// <summary>
        /// Maximum of the latency kind, descending.
        /// </summary>
        [EnumMember(Value = "Max")]
        Max,

        /// <summary>
        /// Group value, ascending (ordinal).
        /// </summary>
        [EnumMember(Value = "Value")]
        Value
    }
}
