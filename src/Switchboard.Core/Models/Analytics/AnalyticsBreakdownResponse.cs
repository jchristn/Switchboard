#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Response of <c>GET /analytics/breakdown</c>.
    /// </summary>
    public class AnalyticsBreakdownResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// As requested.
        /// </summary>
        public AnalyticsDimensionEnum GroupBy { get; set; } = AnalyticsDimensionEnum.Endpoint;

        /// <summary>
        /// As requested.
        /// </summary>
        public AnalyticsOrderByEnum OrderBy { get; set; } = AnalyticsOrderByEnum.Count;

        /// <summary>
        /// The latency kind of Latency and of percentile ordering.
        /// </summary>
        public LatencyKindEnum Latency { get; set; } = LatencyKindEnum.Total;

        /// <summary>
        /// As requested.
        /// </summary>
        public int Top { get; set; } = 20;

        /// <summary>
        /// False for clientIp, userAgent, and credential while CaptureClients is off (no rows then).
        /// </summary>
        public bool Applicable { get; set; } = true;

        /// <summary>
        /// True for host, clientIp, userAgent, and credential (sketch counts).
        /// </summary>
        public bool Estimated { get; set; } = false;

        /// <summary>
        /// Requests or connections in the window matching the filters.
        /// </summary>
        public long TotalCount { get; set; } = 0;

        /// <summary>
        /// Distinct groups before <c>(other)</c>.
        /// </summary>
        public int GroupCount { get; set; } = 0;

        /// <summary>
        /// Rows in order, <c>(other)</c> last; at most 51.
        /// </summary>
        public List<AnalyticsBreakdownRow> Rows { get; set; } = new List<AnalyticsBreakdownRow>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsBreakdownResponse()
        {
        }

        #endregion
    }
}
