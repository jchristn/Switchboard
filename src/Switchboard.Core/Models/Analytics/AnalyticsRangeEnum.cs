namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A named analytics window (<c>range</c>), ending with the open bucket.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AnalyticsRangeEnum
    {
        /// <summary>
        /// The last hour in 1-minute buckets.
        /// </summary>
        [EnumMember(Value = "Hour")]
        Hour,

        /// <summary>
        /// The last day in 15-minute buckets.
        /// </summary>
        [EnumMember(Value = "Day")]
        Day,

        /// <summary>
        /// The last week in 60-minute buckets.
        /// </summary>
        [EnumMember(Value = "Week")]
        Week,

        /// <summary>
        /// The last 30 days in 360-minute buckets.
        /// </summary>
        [EnumMember(Value = "Month")]
        Month
    }
}
