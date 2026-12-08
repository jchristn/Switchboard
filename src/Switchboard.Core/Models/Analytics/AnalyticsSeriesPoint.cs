#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One bucket of an analytics series.
    /// </summary>
    public class AnalyticsSeriesPoint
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
        /// Requests or connections ended in the bucket (0 for setup kinds and counters).
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Of which succeeded.
        /// </summary>
        public long SuccessCount { get; set; } = 0;

        /// <summary>
        /// Of which were client errors.
        /// </summary>
        public long ClientErrorCount { get; set; } = 0;

        /// <summary>
        /// Of which were server errors.
        /// </summary>
        public long ServerErrorCount { get; set; } = 0;

        /// <summary>
        /// (ClientErrorCount + ServerErrorCount) / Count, 0 to 1.
        /// </summary>
        public double ErrorRate { get; set; } = 0;

        /// <summary>
        /// Count divided by the bucket length (the open bucket by the seconds elapsed).
        /// </summary>
        public double RequestsPerSecond { get; set; } = 0;

        /// <summary>
        /// Request body bytes (TCP: client to origin).
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response body bytes (TCP: origin to client).
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// BytesIn per second.
        /// </summary>
        public double BytesInPerSecond { get; set; } = 0;

        /// <summary>
        /// BytesOut per second.
        /// </summary>
        public double BytesOutPerSecond { get; set; } = 0;

        /// <summary>
        /// With metric=latency; null when the bucket has no samples.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public LatencySummary? Latency { get; set; } = null;

        /// <summary>
        /// With metric=concurrency: exact peak; null when not recorded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? PeakConcurrent { get; set; } = null;

        /// <summary>
        /// With metric=concurrency: request-seconds or connection-seconds divided by the bucket length.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? AverageConcurrent { get; set; } = null;

        /// <summary>
        /// With metric=counter.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? CounterValue { get; set; } = null;

        /// <summary>
        /// With metric=counter: CounterValue per second.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? CounterPerSecond { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSeriesPoint()
        {
        }

        #endregion
    }
}
