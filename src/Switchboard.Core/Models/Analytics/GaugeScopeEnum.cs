namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Which instance samples a gauge.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum GaugeScopeEnum
    {
        /// <summary>
        /// Every instance samples its own.
        /// </summary>
        [EnumMember(Value = "Instance")]
        Instance,

        /// <summary>
        /// One instance samples for all (the live instance with the lowest identifier).
        /// </summary>
        [EnumMember(Value = "Shared")]
        Shared
    }
}
