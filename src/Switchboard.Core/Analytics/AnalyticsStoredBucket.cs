#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// The rows of one tier, bucket, and instance in the analytics tables: what the instance recorded in that bucket.
    /// An instance writes its own buckets whole, replacing the rows it wrote before.
    /// </summary>
    public sealed class AnalyticsStoredBucket
    {
        #region Public-Members

        /// <summary>
        /// Tier: the bucket width in minutes (1, 15, 60, or 360).
        /// </summary>
        public int BucketMinutes { get; set; } = 1;

        /// <summary>
        /// Bucket start, UTC, aligned to the tier.
        /// </summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Instance that wrote the rows.
        /// </summary>
        public string InstanceId { get; set; } = "";

        /// <summary>
        /// The rollups.
        /// </summary>
        public AnalyticsRollupSet Rollups
        {
            get { return _Rollups; }
            set { _Rollups = value ?? new AnalyticsRollupSet(); }
        }

        #endregion

        #region Private-Members

        private AnalyticsRollupSet _Rollups = new AnalyticsRollupSet();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty bucket.
        /// </summary>
        public AnalyticsStoredBucket()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="bucketMinutes">Tier.</param>
        /// <param name="bucketStartUtc">Bucket start, UTC.</param>
        /// <param name="instanceId">Instance identifier.</param>
        /// <param name="rollups">Rollups; null for an empty set.</param>
        public AnalyticsStoredBucket(int bucketMinutes, DateTime bucketStartUtc, string instanceId, AnalyticsRollupSet? rollups)
        {
            BucketMinutes = bucketMinutes;
            BucketStartUtc = bucketStartUtc;
            InstanceId = instanceId ?? "";
            Rollups = rollups ?? new AnalyticsRollupSet();
        }

        #endregion
    }
}
