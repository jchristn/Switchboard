#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One bin of <c>GET /analytics/histogram</c>.
    /// </summary>
    public class AnalyticsHistogramBin
    {
        #region Public-Members

        /// <summary>
        /// Inclusive lower bound, in the response's unit.
        /// </summary>
        public double LowerBound { get; set; } = 0;

        /// <summary>
        /// Exclusive upper bound, in the response's unit.
        /// </summary>
        public double UpperBound { get; set; } = 0;

        /// <summary>
        /// Samples in the bin.
        /// </summary>
        public long Count { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsHistogramBin()
        {
        }

        #endregion
    }
}
