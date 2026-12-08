#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A gauge the sampler records (ANALYTICS.md, Gauges).
    /// </summary>
    public class AnalyticsGaugeDefinition
    {
        #region Public-Members

        /// <summary>
        /// Gauge name.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Dimensions it is kept by (instance always).
        /// </summary>
        public List<AnalyticsDimensionEnum> Dimensions { get; set; } = new List<AnalyticsDimensionEnum>();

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

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsGaugeDefinition()
        {
        }

        #endregion
    }
}
