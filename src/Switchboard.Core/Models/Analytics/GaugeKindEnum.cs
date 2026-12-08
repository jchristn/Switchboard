namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How a gauge reading is read.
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
        /// The change since the previous sample.
        /// </summary>
        [EnumMember(Value = "Delta")]
        Delta
    }
}
