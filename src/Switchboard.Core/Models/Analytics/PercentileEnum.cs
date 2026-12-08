namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A field of a <see cref="LatencySummary"/> a series can fill (<c>percentiles</c>).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PercentileEnum
    {
        /// <summary>
        /// 50th percentile.
        /// </summary>
        [EnumMember(Value = "P50")]
        P50,

        /// <summary>
        /// 95th percentile.
        /// </summary>
        [EnumMember(Value = "P95")]
        P95,

        /// <summary>
        /// 99th percentile.
        /// </summary>
        [EnumMember(Value = "P99")]
        P99,

        /// <summary>
        /// 99.9th percentile.
        /// </summary>
        [EnumMember(Value = "P999")]
        P999,

        /// <summary>
        /// Exact mean.
        /// </summary>
        [EnumMember(Value = "Avg")]
        Avg,

        /// <summary>
        /// Exact maximum.
        /// </summary>
        [EnumMember(Value = "Max")]
        Max
    }
}
