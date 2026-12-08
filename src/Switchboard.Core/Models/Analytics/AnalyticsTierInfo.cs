#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A rollup tier in the catalog.
    /// </summary>
    public class AnalyticsTierInfo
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
        /// Bucket width in seconds.
        /// </summary>
        public int BucketSeconds { get; set; } = 60;

        /// <summary>
        /// Retention in hours.
        /// </summary>
        public int RetentionHours { get; set; } = 26;

        /// <summary>
        /// Oldest stored bucket; null when none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? OldestBucketUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsTierInfo()
        {
        }

        #endregion
    }
}
