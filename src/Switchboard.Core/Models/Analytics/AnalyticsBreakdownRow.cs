#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One row of <c>GET /analytics/breakdown</c>.
    /// </summary>
    public class AnalyticsBreakdownRow
    {
        #region Public-Members

        /// <summary>
        /// The group value; null for <c>(other)</c>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Value { get; set; } = null;

        /// <summary>
        /// The <c>(other)</c> row.
        /// </summary>
        public bool Other { get; set; } = false;

        /// <summary>
        /// Requests or connections (setups for a setup kind).
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Count / TotalCount * 100.
        /// </summary>
        public double SharePercent { get; set; } = 0;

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
        /// Request body bytes.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response body bytes.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// Exact average request body size.
        /// </summary>
        public double RequestBytesAvg { get; set; } = 0;

        /// <summary>
        /// 95th percentile request body size (power-of-two bucket upper bound).
        /// </summary>
        public long RequestBytesP95 { get; set; } = 0;

        /// <summary>
        /// Exact average response body size.
        /// </summary>
        public double ResponseBytesAvg { get; set; } = 0;

        /// <summary>
        /// 95th percentile response body size (power-of-two bucket upper bound).
        /// </summary>
        public long ResponseBytesP95 { get; set; } = 0;

        /// <summary>
        /// Total time, all six fields.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public LatencySummary? Total { get; set; } = null;

        /// <summary>
        /// Time to first byte, all six fields.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public LatencySummary? Ttfb { get; set; } = null;

        /// <summary>
        /// Origin time, all six fields.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public LatencySummary? Origin { get; set; } = null;

        /// <summary>
        /// The kind named by latency.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public LatencySummary? Latency { get; set; } = null;

        /// <summary>
        /// As in series.
        /// </summary>
        public bool SetupMeasured { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsBreakdownRow()
        {
        }

        #endregion
    }
}
