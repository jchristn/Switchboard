namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a gauge reading is (ANALYTICS.md, Gauges): the current value, or the change since the previous sample.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum GaugeKindEnum
    {
        /// <summary>
        /// A reading of the current value.
        /// </summary>
        [EnumMember(Value = "Level")]
        Level,

        /// <summary>
        /// The change since the previous sample, so the bucket's sum is the bucket's total.
        /// </summary>
        [EnumMember(Value = "Delta")]
        Delta
    }
}
