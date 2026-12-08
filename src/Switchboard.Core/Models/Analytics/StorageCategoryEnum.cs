namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The kind of a storage group in <c>GET /analytics/storage</c>.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum StorageCategoryEnum
    {
        /// <summary>
        /// Analytics rollups, counters, dimension counts, samples, and slow requests.
        /// </summary>
        [EnumMember(Value = "Analytics")]
        Analytics,

        /// <summary>
        /// Request history, TCP session history, and management history.
        /// </summary>
        [EnumMember(Value = "History")]
        History,

        /// <summary>
        /// Everything else.
        /// </summary>
        [EnumMember(Value = "Other")]
        Other
    }
}
