namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A group of tables in <c>GET /analytics/storage</c>.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum StorageGroupEnum
    {
        /// <summary>
        /// <c>analytics_rollups</c>.
        /// </summary>
        [EnumMember(Value = "AnalyticsRollups")]
        AnalyticsRollups,

        /// <summary>
        /// <c>analytics_setup_rollups</c>.
        /// </summary>
        [EnumMember(Value = "SetupRollups")]
        SetupRollups,

        /// <summary>
        /// <c>analytics_counters</c>.
        /// </summary>
        [EnumMember(Value = "Counters")]
        Counters,

        /// <summary>
        /// <c>analytics_dimension_counts</c>.
        /// </summary>
        [EnumMember(Value = "DimensionCounts")]
        DimensionCounts,

        /// <summary>
        /// <c>analytics_samples</c> (gauge samples).
        /// </summary>
        [EnumMember(Value = "Samples")]
        Samples,

        /// <summary>
        /// <c>analytics_slow_requests</c>.
        /// </summary>
        [EnumMember(Value = "SlowRequests")]
        SlowRequests,

        /// <summary>
        /// <c>request_history</c>.
        /// </summary>
        [EnumMember(Value = "RequestHistory")]
        RequestHistory,

        /// <summary>
        /// <c>tcp_session_history</c>.
        /// </summary>
        [EnumMember(Value = "TcpSessionHistory")]
        TcpSessionHistory,

        /// <summary>
        /// <c>management_history</c>.
        /// </summary>
        [EnumMember(Value = "ManagementHistory")]
        ManagementHistory,

        /// <summary>
        /// Every other table: configuration, users, credentials, ACME, analytics instances.
        /// </summary>
        [EnumMember(Value = "Other")]
        Other
    }
}
