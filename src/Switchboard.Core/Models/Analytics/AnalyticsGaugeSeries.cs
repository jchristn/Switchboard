#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One gauge over time, for one group (ANALYTICS.md, <c>GET /analytics/gauges</c>). Not thread-safe.
    /// </summary>
    public class AnalyticsGaugeSeries
    {
        #region Public-Members

        /// <summary>
        /// Gauge name.
        /// </summary>
        public string Gauge
        {
            get => _Gauge;
            set => _Gauge = value ?? "";
        }

        /// <summary>
        /// The dimension of the group; null when ungrouped, and when the gauge does not have the requested dimension
        /// (it then comes back as one series).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public AnalyticsDimensionEnum? Dimension { get; set; } = null;

        /// <summary>
        /// The group's value; null when <see cref="Dimension"/> is null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Value { get; set; } = null;

        /// <summary>
        /// Who samples the gauge.
        /// </summary>
        public GaugeScopeEnum Scope { get; set; } = GaugeScopeEnum.Instance;

        /// <summary>
        /// Level or delta.
        /// </summary>
        public GaugeKindEnum Kind { get; set; } = GaugeKindEnum.Level;

        /// <summary>
        /// Unit of the values.
        /// </summary>
        public AnalyticsUnitEnum Unit { get; set; } = AnalyticsUnitEnum.Count;

        /// <summary>
        /// One point per bucket, oldest first, every bucket of the window present.
        /// </summary>
        public List<AnalyticsGaugePoint> Points
        {
            get => _Points;
            set => _Points = value ?? new List<AnalyticsGaugePoint>();
        }

        #endregion

        #region Private-Members

        private string _Gauge = "";
        private List<AnalyticsGaugePoint> _Points = new List<AnalyticsGaugePoint>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty series.
        /// </summary>
        public AnalyticsGaugeSeries()
        {
        }

        #endregion
    }
}
