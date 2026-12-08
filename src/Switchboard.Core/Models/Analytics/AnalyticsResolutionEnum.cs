namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A rollup tier; the value is the bucket width in minutes.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AnalyticsResolutionEnum
    {
        /// <summary>
        /// One-minute buckets.
        /// </summary>
        [EnumMember(Value = "Minute")]
        Minute = 1,

        /// <summary>
        /// Fifteen-minute buckets.
        /// </summary>
        [EnumMember(Value = "QuarterHour")]
        QuarterHour = 15,

        /// <summary>
        /// One-hour buckets.
        /// </summary>
        [EnumMember(Value = "Hour")]
        Hour = 60,

        /// <summary>
        /// Six-hour buckets.
        /// </summary>
        [EnumMember(Value = "SixHour")]
        SixHour = 360
    }
}
