#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Response of <c>GET /analytics/storage</c> (ANALYTICS.md): how much database Switchboard uses per table group, how
    /// fast it grows, where it settles at the configured retention, and tips to reduce it.
    /// </summary>
    public class AnalyticsStorageResponse
    {
        #region Public-Members

        /// <summary>
        /// When the row counts and sizes were measured, UTC.
        /// </summary>
        public DateTime MeasuredUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// How long the measurement took, in milliseconds.
        /// </summary>
        public long MeasureMs { get; set; } = 0;

        /// <summary>
        /// <c>Sqlite</c> or <c>Postgres</c>.
        /// </summary>
        public string DatabaseType { get; set; } = "Sqlite";

        /// <summary>
        /// Size of the whole database: SQLite page count times page size, PostgreSQL <c>pg_database_size</c>.
        /// </summary>
        public long DatabaseBytes { get; set; } = 0;

        /// <summary>
        /// SQLite: free pages inside the file. Null on PostgreSQL.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? UnusedBytes { get; set; } = null;

        /// <summary>
        /// Free space available on the volume holding the SQLite file; null when it cannot be read.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? FreeDiskBytes { get; set; } = null;

        /// <summary>
        /// Size of the volume holding the SQLite file; null when it cannot be read.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? DiskBytes { get; set; } = null;

        /// <summary>
        /// True when the bytes per group are estimated (SQLite without <c>dbstat</c>).
        /// </summary>
        public bool Estimated { get; set; } = false;

        /// <summary>
        /// Rows in every table.
        /// </summary>
        public long Rows { get; set; } = 0;

        /// <summary>
        /// Bytes added per day at the current rate, every group together.
        /// </summary>
        public long GrowthBytesPerDay { get; set; } = 0;

        /// <summary>
        /// Steady-state size of the whole database at the configured retention: the groups' projections summed.
        /// </summary>
        public long ProjectedBytes { get; set; } = 0;

        /// <summary>
        /// True when some group grows without a limit; its projection is its size after 365 more days.
        /// </summary>
        public bool Unbounded { get; set; } = false;

        /// <summary>
        /// Series this instance holds in memory now.
        /// </summary>
        public int ActiveSeries { get; set; } = 0;

        /// <summary>
        /// <c>Analytics.MaxSeries</c>.
        /// </summary>
        public int MaxSeries { get; set; } = 0;

        /// <summary>
        /// <c>Analytics.CaptureClients</c>.
        /// </summary>
        public bool CaptureClients { get; set; } = true;

        /// <summary>
        /// Conditions worth attention; at most 4.
        /// One of each at most: <c>ProjectedExceedsFreeDisk</c> or <c>ProjectedNearFreeDisk</c>, <c>UnboundedGrowth</c>, and
        /// <c>LowFreeDisk</c>.
        /// </summary>
        public List<StorageWarningEnum> Warnings { get; set; } = new List<StorageWarningEnum>();

        /// <summary>
        /// The bucketed analytics groups together per tier, finest first; always four.
        /// </summary>
        public List<AnalyticsStorageTier> Tiers { get; set; } = new List<AnalyticsStorageTier>();

        /// <summary>
        /// Table groups; at most 10.
        /// </summary>
        public List<AnalyticsStorageGroup> Groups { get; set; } = new List<AnalyticsStorageGroup>();

        /// <summary>
        /// Ways to reduce storage, largest saving first; at most 12.
        /// </summary>
        public List<AnalyticsStorageTip> Tips { get; set; } = new List<AnalyticsStorageTip>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsStorageResponse()
        {
        }

        #endregion
    }
}
