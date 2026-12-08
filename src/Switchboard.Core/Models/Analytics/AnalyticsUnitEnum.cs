namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The unit of a gauge's values (ANALYTICS.md, Gauges).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AnalyticsUnitEnum
    {
        /// <summary>
        /// A count.
        /// </summary>
        [EnumMember(Value = "Count")]
        Count,

        /// <summary>
        /// Bytes.
        /// </summary>
        [EnumMember(Value = "Bytes")]
        Bytes,

        /// <summary>
        /// Percent, 0 to 100.
        /// </summary>
        [EnumMember(Value = "Percent")]
        Percent,

        /// <summary>
        /// Seconds.
        /// </summary>
        [EnumMember(Value = "Seconds")]
        Seconds,

        /// <summary>
        /// Milliseconds.
        /// </summary>
        [EnumMember(Value = "Ms")]
        Ms,

        /// <summary>
        /// Days.
        /// </summary>
        [EnumMember(Value = "Days")]
        Days,

        /// <summary>
        /// 1 or 0.
        /// </summary>
        [EnumMember(Value = "Boolean")]
        Boolean
    }
}
