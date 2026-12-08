#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;

    /// <summary>
    /// One tier of the bucketed analytics groups together in <c>GET /analytics/storage</c>.
    /// </summary>
    public class AnalyticsStorageTier
    {
        #region Public-Members

        /// <summary>
        /// Tier.
        /// </summary>
        public AnalyticsResolutionEnum Resolution { get; set; } = AnalyticsResolutionEnum.Minute;

        /// <summary>
        /// Bucket width in minutes.
        /// </summary>
        public int BucketMinutes { get; set; } = 1;

        /// <summary>
        /// The tier's retention in hours.
        /// </summary>
        public int RetentionHours { get; set; } = 0;

        /// <summary>
        /// Rows stored now.
        /// </summary>
        public long Rows { get; set; } = 0;

        /// <summary>
        /// Bytes stored now.
        /// </summary>
        public long Bytes { get; set; } = 0;

        /// <summary>
        /// Rows one bucket holds at the current rate.
        /// </summary>
        public double RowsPerBucket { get; set; } = 0;

        /// <summary>
        /// Bytes one bucket holds at the current rate.
        /// </summary>
        public long BytesPerBucket { get; set; } = 0;

        /// <summary>
        /// Rows at steady state: rows per bucket times the buckets the tier keeps.
        /// </summary>
        public long ProjectedRows { get; set; } = 0;

        /// <summary>
        /// Bytes at steady state.
        /// </summary>
        public long ProjectedBytes { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsStorageTier()
        {
        }

        #endregion
    }
}
