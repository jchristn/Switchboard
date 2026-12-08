#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Response of <c>GET /analytics/series</c>.
    /// </summary>
    public class AnalyticsSeriesResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// What was measured.
        /// </summary>
        public AnalyticsMetricEnum Metric { get; set; } = AnalyticsMetricEnum.Requests;

        /// <summary>
        /// The latency kind with metric=latency, otherwise null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public LatencyKindEnum? Latency { get; set; } = null;

        /// <summary>
        /// The percentile fields filled with metric=latency, otherwise null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public List<PercentileEnum>? Percentiles { get; set; } = null;

        /// <summary>
        /// The counter name with metric=counter, otherwise null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Counter { get; set; } = null;

        /// <summary>
        /// As requested.
        /// </summary>
        public AnalyticsDimensionEnum GroupBy { get; set; } = AnalyticsDimensionEnum.None;

        /// <summary>
        /// As requested.
        /// </summary>
        public int Top { get; set; } = 8;

        /// <summary>
        /// Distinct groups in the window before top folded any into <c>(other)</c>.
        /// </summary>
        public int GroupCount { get; set; } = 0;

        /// <summary>
        /// The whole window, all groups.
        /// </summary>
        public AnalyticsSeriesTotals Totals { get; set; } = new AnalyticsSeriesTotals();

        /// <summary>
        /// The groups, ranked, <c>(other)</c> last; at most 51.
        /// </summary>
        public List<AnalyticsSeries> Series { get; set; } = new List<AnalyticsSeries>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSeriesResponse()
        {
        }

        #endregion
    }
}
