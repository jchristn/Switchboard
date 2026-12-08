#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One bucket of a gauge series. A bucket with no reading is a gap: SampleCount 0 and null values.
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
        /// Last reading.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Last { get; set; } = null;

        /// <summary>
        /// Smallest reading.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Min { get; set; } = null;

        /// <summary>
        /// Largest reading.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Max { get; set; } = null;

        /// <summary>
        /// Sum / SampleCount.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Average { get; set; } = null;

        /// <summary>
        /// Sum of the readings.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Sum { get; set; } = null;

        /// <summary>
        /// Readings in the bucket.
        /// </summary>
        public long SampleCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsGaugePoint()
        {
        }

        #endregion
    }
}
