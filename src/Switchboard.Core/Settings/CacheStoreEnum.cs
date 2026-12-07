namespace Switchboard.Core.Settings
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Where cached responses are kept.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum CacheStoreEnum
    {
        /// <summary>
        /// In this process's memory, capped by size, least recently used entries evicted first. Each Switchboard
        /// instance has its own cache, and it is empty after a restart.
        /// </summary>
        [EnumMember(Value = "Memory")]
        Memory,
        /// <summary>
        /// A PepperX node (REST API), shared by every Switchboard instance that points at it and kept across restarts.
        /// </summary>
        [EnumMember(Value = "PepperX")]
        PepperX,
        /// <summary>
        /// A Redis server, or any server that speaks the Redis protocol (RESP), shared by every Switchboard instance
        /// that points at it. Kept across Switchboard restarts; whether it survives a restart of the server is the
        /// server's persistence setting.
        /// </summary>
        [EnumMember(Value = "Redis")]
        Redis
    }
}
