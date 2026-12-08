#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// One table group as measured for <c>GET /analytics/storage</c>: what is stored and the current rate. The
    /// projection is computed from it with the live settings (<see cref="AnalyticsStorageProjection"/>).
    /// </summary>
    public sealed class AnalyticsStorageGroupMeasurement
    {
        #region Public-Members

        /// <summary>
        /// Group.
        /// </summary>
        public StorageGroupEnum Group { get; set; } = StorageGroupEnum.Other;

        /// <summary>
        /// Tables in the group.
        /// </summary>
        public List<string> Tables { get; set; } = new List<string>();

        /// <summary>
        /// Rows stored.
        /// </summary>
        public long Rows { get; set; } = 0;

        /// <summary>
        /// Bytes stored, indexes included (estimated on SQLite).
        /// </summary>
        public long Bytes { get; set; } = 0;

        /// <summary>
        /// Bytes per row, indexes included; the sizing figure when the group is empty.
        /// </summary>
        public double BytesPerRow { get; set; } = 0;

        /// <summary>
        /// Rows added per day at the current rate (history, slow requests).
        /// </summary>
        public double RowsPerDay { get; set; } = 0;

        /// <summary>
        /// Share (0 to 1) of the last day's rows with a status from 400 to 599 (request history only).
        /// </summary>
        public double ErrorShare { get; set; } = 0;

        /// <summary>
        /// Tiers of a bucketed group, finest first; empty for the others.
        /// </summary>
        public List<AnalyticsStorageTierMeasurement> Tiers { get; set; } = new List<AnalyticsStorageTierMeasurement>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsStorageGroupMeasurement()
        {
        }

        #endregion
    }
}
