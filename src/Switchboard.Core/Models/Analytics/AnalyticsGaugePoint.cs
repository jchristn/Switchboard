#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One bucket of a gauge series (ANALYTICS.md, <c>GET /analytics/gauges</c>): the readings folded into the bucket.
    /// A bucket with no reading is a gap (<see cref="SampleCount"/> 0, every value null), not a zero. Not thread-safe.
    /// </summary>
    public class AnalyticsGaugePoint
    {
        #region Public-Members

        /// <summary>
        /// Bucket start, UTC.
        /// </summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// The bucket is still filling.
        /// </summary>
        public bool Open { get; set; } = false;

        /// <summary>
        /// The last reading in the bucket; null when <see cref="SampleCount"/> is 0.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Last { get; set; } = null;

        /// <summary>
        /// The lowest reading in the bucket; null when <see cref="SampleCount"/> is 0.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Min { get; set; } = null;

        /// <summary>
        /// The highest reading in the bucket; null when <see cref="SampleCount"/> is 0.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Max { get; set; } = null;

        /// <summary>
        /// <see cref="Sum"/> divided by <see cref="SampleCount"/>; null when <see cref="SampleCount"/> is 0. For a 0 or 1
        /// gauge it is the share of samples in that state.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Average { get; set; } = null;

        /// <summary>
        /// Sum of the readings (for a delta gauge, the bucket's total); null when <see cref="SampleCount"/> is 0.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Sum { get; set; } = null;

        /// <summary>
        /// Readings in the bucket. Minimum 0.
        /// </summary>
        public long SampleCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty point.
        /// </summary>
        public AnalyticsGaugePoint()
        {
        }

        #endregion
    }
}
