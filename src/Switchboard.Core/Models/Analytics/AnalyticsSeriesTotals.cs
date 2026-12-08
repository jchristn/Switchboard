#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The whole window of an analytics series, all groups.
    /// </summary>
    public class AnalyticsSeriesTotals
    {
        #region Public-Members

        /// <summary>
        /// Requests or connections.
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
        /// 0 to 1.
        /// </summary>
        public double ErrorRate { get; set; } = 0;

        /// <summary>
        /// The busiest bucket's requests per second; null when nothing was counted.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? PeakRequestsPerSecond { get; set; } = null;

        /// <summary>
        /// Start of the busiest bucket; null when nothing was counted.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? PeakBucketStartUtc { get; set; } = null;

        /// <summary>
        /// Request body bytes.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response body bytes.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// With metric=latency.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public LatencySummary? Latency { get; set; } = null;

        /// <summary>
        /// With metric=concurrency: exact peak; null when not recorded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? PeakConcurrent { get; set; } = null;

        /// <summary>
        /// With metric=concurrency.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? AverageConcurrent { get; set; } = null;

        /// <summary>
        /// With metric=counter.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? CounterValue { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSeriesTotals()
        {
        }

        #endregion
    }
}
