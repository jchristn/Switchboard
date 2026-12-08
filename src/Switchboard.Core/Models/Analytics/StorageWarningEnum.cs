namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A storage condition worth attention in <c>GET /analytics/storage</c>.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum StorageWarningEnum
    {
        /// <summary>
        /// The projected growth is more than the free disk.
        /// </summary>
        [EnumMember(Value = "ProjectedExceedsFreeDisk")]
        ProjectedExceedsFreeDisk,

        /// <summary>
        /// The projected growth would take more than 80% of the free disk.
        /// </summary>
        [EnumMember(Value = "ProjectedNearFreeDisk")]
        ProjectedNearFreeDisk,

        /// <summary>
        /// A history keeps rows until deleted and has no row cap, so it grows without a limit.
        /// </summary>
        [EnumMember(Value = "UnboundedGrowth")]
        UnboundedGrowth,

        /// <summary>
        /// The volume that holds the database is nearly full now: less than
        /// <see cref="Switchboard.Core.Analytics.AnalyticsStorageProjection.LowFreeDiskBytes"/> free, or less than
        /// <see cref="Switchboard.Core.Analytics.AnalyticsStorageProjection.LowFreeDiskShare"/> of the volume. Measured, not
        /// projected.
        /// </summary>
        [EnumMember(Value = "LowFreeDisk")]
        LowFreeDisk
    }
}
