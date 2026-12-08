#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Latency percentiles in milliseconds from a mergeable histogram (ANALYTICS.md, Percentiles and their accuracy). A field the request did not ask for is null.
    /// </summary>
    public class LatencySummary
    {
        #region Public-Members

        /// <summary>
        /// Samples in the histogram.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// 50th percentile, ms.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P50 { get; set; } = null;

        /// <summary>
        /// 95th percentile, ms.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P95 { get; set; } = null;

        /// <summary>
        /// 99th percentile, ms.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P99 { get; set; } = null;

        /// <summary>
        /// 99.9th percentile, ms.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P999 { get; set; } = null;

        /// <summary>
        /// Exact mean, ms.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Avg { get; set; } = null;

        /// <summary>
        /// Exact maximum, ms.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? Max { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LatencySummary()
        {
        }

        #endregion
    }
}
