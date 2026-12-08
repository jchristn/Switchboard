#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Response of <c>GET /analytics/gauges</c>.
    /// </summary>
    public class AnalyticsGaugesResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// As requested.
        /// </summary>
        public AnalyticsDimensionEnum GroupBy { get; set; } = AnalyticsDimensionEnum.None;

        /// <summary>
        /// As requested.
        /// </summary>
        public int Top { get; set; } = 10;

        /// <summary>
        /// Groups across all requested gauges before top dropped any.
        /// </summary>
        public int GroupCount { get; set; } = 0;

        /// <summary>
        /// Series, at most top per gauge.
        /// </summary>
        public List<AnalyticsGaugeSeries> Series { get; set; } = new List<AnalyticsGaugeSeries>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsGaugesResponse()
        {
        }

        #endregion
    }
}
