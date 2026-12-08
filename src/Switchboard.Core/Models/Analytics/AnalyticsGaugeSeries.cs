#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One gauge and group of <c>GET /analytics/gauges</c>.
    /// </summary>
    public class AnalyticsGaugeSeries
    {
        #region Public-Members

        /// <summary>
        /// Gauge name.
        /// </summary>
        public string Gauge { get; set; } = "";

        /// <summary>
        /// The group's dimension; null when ungrouped.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public AnalyticsDimensionEnum? Dimension { get; set; } = null;

        /// <summary>
        /// The group's value; null when ungrouped.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Value { get; set; } = null;

        /// <summary>
        /// Which instance samples it.
        /// </summary>
        public GaugeScopeEnum Scope { get; set; } = GaugeScopeEnum.Instance;

        /// <summary>
        /// Level or Delta.
        /// </summary>
        public GaugeKindEnum Kind { get; set; } = GaugeKindEnum.Level;

        /// <summary>
        /// Unit.
        /// </summary>
        public AnalyticsUnitEnum Unit { get; set; } = AnalyticsUnitEnum.Count;

        /// <summary>
        /// One per bucket, oldest first, every bucket present.
        /// </summary>
        public List<AnalyticsGaugePoint> Points { get; set; } = new List<AnalyticsGaugePoint>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsGaugeSeries()
        {
        }

        #endregion
    }
}
