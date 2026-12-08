#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The window fields every windowed analytics response starts with (series, breakdown, histogram, gauges, catalog).
    /// </summary>
    public class AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// Aligned window start, UTC.
        /// </summary>
        [JsonPropertyOrder(-1)]
        public DateTime FromUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Aligned window end (the end of the last bucket), UTC.
        /// </summary>
        [JsonPropertyOrder(-1)]
        public DateTime ToUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Bucket width in seconds.
        /// </summary>
        [JsonPropertyOrder(-1)]
        public int BucketSeconds { get; set; } = 60;

        /// <summary>
        /// Bucket width in minutes.
        /// </summary>
        [JsonPropertyOrder(-1)]
        public int BucketMinutes { get; set; } = 1;

        /// <summary>
        /// Tier.
        /// </summary>
        [JsonPropertyOrder(-1)]
        public AnalyticsResolutionEnum Resolution { get; set; } = AnalyticsResolutionEnum.Minute;

        /// <summary>
        /// Some data may be missing: an instance in the window has not flushed for more than two flush intervals, or the window starts before the tier's retention.
        /// </summary>
        [JsonPropertyOrder(-1)]
        public bool Partial { get; set; } = false;

        /// <summary>
        /// Every instance with rows in the window, by identifier, at most 100.
        /// </summary>
        [JsonPropertyOrder(-1)]
        public List<AnalyticsInstanceStatus> Instances { get; set; } = new List<AnalyticsInstanceStatus>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsWindowResponse()
        {
        }

        #endregion
    }
}
