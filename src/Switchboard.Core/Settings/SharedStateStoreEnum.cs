namespace Switchboard.Core.Settings
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Where Switchboard keeps the state that several instances may need to agree on: shared rate limit counters
    /// (<c>RateLimit.Scope</c> <c>Shared</c>) and learned affinity (<c>Affinity.LearnFromResponseHeader</c>).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum SharedStateStoreEnum
    {
        /// <summary>
        /// In this process's memory. Nothing is shared: each Switchboard instance has its own counters and its own
        /// learned affinity, and both are empty after a restart. Correct for a single instance.
        /// </summary>
        [EnumMember(Value = "Memory")]
        Memory,
        /// <summary>
        /// A PepperX node, reached over its RESP (Redis protocol) port. Shared by every Switchboard instance that
        /// points at it.
        /// </summary>
        [EnumMember(Value = "PepperX")]
        PepperX,
        /// <summary>
        /// A Redis server. Shared by every Switchboard instance that points at it.
        /// </summary>
        [EnumMember(Value = "Redis")]
        Redis
    }
}
