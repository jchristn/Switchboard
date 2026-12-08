#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One group of an analytics series.
    /// </summary>
    public class AnalyticsSeries
    {
        #region Public-Members

        /// <summary>
        /// Display name: the group value, <c>(none)</c>, <c>(other)</c>, or <c>All</c> with groupBy=none.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// The grouping dimension; null with groupBy=none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public AnalyticsDimensionEnum? Dimension { get; set; } = null;

        /// <summary>
        /// The group's value as text; null with groupBy=none and for <c>(other)</c>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Value { get; set; } = null;

        /// <summary>
        /// This is the <c>(other)</c> group.
        /// </summary>
        public bool Other { get; set; } = false;

        /// <summary>
        /// False when HTTP/3 origin connections were left out of a setup kind (originDns, originConnect, originTls).
        /// </summary>
        public bool SetupMeasured { get; set; } = true;

        /// <summary>
        /// One per bucket, oldest first, every bucket present.
        /// </summary>
        public List<AnalyticsSeriesPoint> Points { get; set; } = new List<AnalyticsSeriesPoint>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSeries()
        {
        }

        #endregion
    }
}
