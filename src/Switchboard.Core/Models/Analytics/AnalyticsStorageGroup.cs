#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A group of tables in <c>GET /analytics/storage</c>.
    /// </summary>
    public class AnalyticsStorageGroup
    {
        #region Public-Members

        /// <summary>
        /// Group.
        /// </summary>
        public StorageGroupEnum Group { get; set; } = StorageGroupEnum.Other;

        /// <summary>
        /// Category.
        /// </summary>
        public StorageCategoryEnum Category { get; set; } = StorageCategoryEnum.Other;

        /// <summary>
        /// Tables in the group; at most 64.
        /// </summary>
        public List<string> Tables { get; set; } = new List<string>();

        /// <summary>
        /// Rows.
        /// </summary>
        public long Rows { get; set; } = 0;

        /// <summary>
        /// Bytes, indexes included.
        /// </summary>
        public long Bytes { get; set; } = 0;

        /// <summary>
        /// Bytes per row, indexes included; the sizing figure when the group is empty.
        /// </summary>
        public long BytesPerRow { get; set; } = 0;

        /// <summary>
        /// Rows added per day at the current rate.
        /// </summary>
        public long RowsPerDay { get; set; } = 0;

        /// <summary>
        /// Bytes added per day at the current rate.
        /// </summary>
        public long GrowthBytesPerDay { get; set; } = 0;

        /// <summary>
        /// The history's or slow requests' retention in days (0 keeps rows until deleted); null for the bucketed groups
        /// and <c>Other</c>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? RetentionDays { get; set; } = null;

        /// <summary>
        /// Row cap (<c>RequestHistory.MaxRecords</c> above 0); null when none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? MaxRows { get; set; } = null;

        /// <summary>
        /// Rows at steady state.
        /// </summary>
        public long ProjectedRows { get; set; } = 0;

        /// <summary>
        /// Bytes at steady state.
        /// </summary>
        public long ProjectedBytes { get; set; } = 0;

        /// <summary>
        /// True when the group grows without a limit; the projection is then its size after 365 more days.
        /// </summary>
        public bool Unbounded { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsStorageGroup()
        {
        }

        #endregion
    }
}
