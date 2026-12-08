#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Response of <c>GET /analytics/histogram</c>.
    /// </summary>
    public class AnalyticsHistogramResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// The measure.
        /// </summary>
        public HistogramMeasureEnum Measure { get; set; } = HistogramMeasureEnum.Total;

        /// <summary>
        /// Ms for latency, Bytes for sizes.
        /// </summary>
        public AnalyticsUnitEnum Unit { get; set; } = AnalyticsUnitEnum.Ms;

        /// <summary>
        /// Samples.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// For latency measures; null for sizes and when Count is 0.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public LatencySummary? Summary { get; set; } = null;

        /// <summary>
        /// As in series.
        /// </summary>
        public bool SetupMeasured { get; set; } = true;

        /// <summary>
        /// At most 120 bins, ascending.
        /// </summary>
        public List<AnalyticsHistogramBin> Bins { get; set; } = new List<AnalyticsHistogramBin>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsHistogramResponse()
        {
        }

        #endregion
    }
}
