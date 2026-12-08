#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A named event counter (ANALYTICS.md, Counters).
    /// </summary>
    public class AnalyticsCounterDefinition
    {
        #region Public-Members

        /// <summary>
        /// Counter name.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Dimensions it is kept by (instance always).
        /// </summary>
        public List<AnalyticsDimensionEnum> Dimensions { get; set; } = new List<AnalyticsDimensionEnum>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsCounterDefinition()
        {
        }

        #endregion
    }
}
