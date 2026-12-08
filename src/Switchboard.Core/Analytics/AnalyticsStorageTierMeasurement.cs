#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// One tier of one bucketed analytics table, as measured for <c>GET /analytics/storage</c>.
    /// </summary>
    public sealed class AnalyticsStorageTierMeasurement
    {
        #region Public-Members

        /// <summary>
        /// Tier: 1, 15, 60, or 360 minutes.
        /// </summary>
        public int BucketMinutes { get; set; } = 1;

        /// <summary>
        /// Rows stored.
        /// </summary>
        public long Rows { get; set; } = 0;

        /// <summary>
        /// Bytes stored (estimated on SQLite).
        /// </summary>
        public long Bytes { get; set; } = 0;

        /// <summary>
        /// Bytes per row, indexes included.
        /// </summary>
        public double BytesPerRow { get; set; } = 0;

        /// <summary>
        /// Rows per bucket in the recent buckets.
        /// </summary>
        public double RowsPerBucket { get; set; } = 0;

        /// <summary>
        /// Share (0 to 1) of the recent rows that hold client values (dimension counts only).
        /// </summary>
        public double ClientShare { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsStorageTierMeasurement()
        {
        }

        #endregion
    }
}
