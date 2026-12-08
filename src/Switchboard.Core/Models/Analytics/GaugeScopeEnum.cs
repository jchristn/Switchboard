namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Who samples a gauge (ANALYTICS.md, Gauges): every instance its own, or one instance for all.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum GaugeScopeEnum
    {
        /// <summary>
        /// Every instance samples its own value.
        /// </summary>
        [EnumMember(Value = "Instance")]
        Instance,

        /// <summary>
        /// One instance (the live instance with the lowest identifier) samples for all, so the value is never double
        /// counted.
        /// </summary>
        [EnumMember(Value = "Shared")]
        Shared
    }
}
