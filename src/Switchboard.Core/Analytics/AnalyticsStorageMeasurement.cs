#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A storage measurement for <c>GET /analytics/storage</c>: the database size, the free disk, and each table group.
    /// Cached by <see cref="AnalyticsStorageService"/>; the response is built from it with the live settings.
    /// </summary>
    public sealed class AnalyticsStorageMeasurement
    {
        #region Public-Members

        /// <summary>
        /// When it was measured, UTC.
        /// </summary>
        public DateTime MeasuredUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// How long it took, in milliseconds.
        /// </summary>
        public long MeasureMs { get; set; } = 0;

        /// <summary>
        /// <c>Sqlite</c> or <c>Postgres</c>.
        /// </summary>
        public string DatabaseType { get; set; } = "Sqlite";

        /// <summary>
        /// Size of the whole database.
        /// </summary>
        public long DatabaseBytes { get; set; } = 0;

        /// <summary>
        /// SQLite free pages; null on PostgreSQL.
        /// </summary>
        public long? UnusedBytes { get; set; } = null;

        /// <summary>
        /// Free space available on the SQLite file's volume; null when unknown.
        /// </summary>
        public long? FreeDiskBytes { get; set; } = null;

        /// <summary>
        /// Size of the SQLite file's volume; null when unknown.
        /// </summary>
        public long? DiskBytes { get; set; } = null;

        /// <summary>
        /// True when the group bytes are estimated.
        /// </summary>
        public bool Estimated { get; set; } = false;

        /// <summary>
        /// Groups, in response order.
        /// </summary>
        public List<AnalyticsStorageGroupMeasurement> Groups { get; set; } = new List<AnalyticsStorageGroupMeasurement>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsStorageMeasurement()
        {
        }

        #endregion
    }
}
