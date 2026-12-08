#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The definition of one gauge (ANALYTICS.md, Gauges): its name, the dimensions it is sampled by, its scope, kind,
    /// and unit. The fixed list is <c>AnalyticsGaugeNames.Definitions</c>; the catalog returns it. Not thread-safe to
    /// change.
    /// </summary>
    public class AnalyticsGaugeDefinition
    {
        #region Public-Members

        /// <summary>
        /// Gauge name, as written in ANALYTICS.md (for example <c>ConnectionsOpen</c>).
        /// </summary>
        public string Name
        {
            get => _Name;
            set => _Name = value ?? "";
        }

        /// <summary>
        /// The dimensions the gauge is sampled by, in order. Empty for a gauge with no dimension.
        /// </summary>
        public List<AnalyticsDimensionEnum> Dimensions
        {
            get => _Dimensions;
            set => _Dimensions = value ?? new List<AnalyticsDimensionEnum>();
        }

        /// <summary>
        /// Who samples the gauge.
        /// </summary>
        public GaugeScopeEnum Scope { get; set; } = GaugeScopeEnum.Instance;

        /// <summary>
        /// Whether a reading is a level or a change since the previous sample.
        /// </summary>
        public GaugeKindEnum Kind { get; set; } = GaugeKindEnum.Level;

        /// <summary>
        /// Unit of the values.
        /// </summary>
        public AnalyticsUnitEnum Unit { get; set; } = AnalyticsUnitEnum.Count;

        #endregion

        #region Private-Members

        private string _Name = "";
        private List<AnalyticsDimensionEnum> _Dimensions = new List<AnalyticsDimensionEnum>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty definition.
        /// </summary>
        public AnalyticsGaugeDefinition()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Gauge name.</param>
        /// <param name="scope">Scope.</param>
        /// <param name="kind">Kind.</param>
        /// <param name="unit">Unit.</param>
        /// <param name="dimensions">Dimensions, in order; may be empty.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="name"/> is null.</exception>
        public AnalyticsGaugeDefinition(string name, GaugeScopeEnum scope, GaugeKindEnum kind, AnalyticsUnitEnum unit, params AnalyticsDimensionEnum[] dimensions)
        {
            _Name = name ?? throw new ArgumentNullException(nameof(name));
            Scope = scope;
            Kind = kind;
            Unit = unit;
            _Dimensions = new List<AnalyticsDimensionEnum>(dimensions ?? Array.Empty<AnalyticsDimensionEnum>());
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the gauge is sampled by a dimension.
        /// </summary>
        /// <param name="dimension">Dimension.</param>
        /// <returns>True when it is.</returns>
        public bool Has(AnalyticsDimensionEnum dimension)
        {
            return _Dimensions.Contains(dimension);
        }

        #endregion
    }
}
