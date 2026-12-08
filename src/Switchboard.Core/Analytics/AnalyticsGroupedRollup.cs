#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// One bucket of one group of a grouped read: the series rollups of every instance whose key has the group's value,
    /// merged.
    /// </summary>
    public sealed class AnalyticsGroupedRollup
    {
        #region Public-Members

        /// <summary>
        /// Bucket start, UTC.
        /// </summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Group value; <c>(none)</c> when the dimension does not apply, and empty when not grouped.
        /// </summary>
        public string Group { get; set; } = "";

        /// <summary>
        /// The merged rollup. Its key is the key of the first series merged.
        /// </summary>
        public AnalyticsSeriesRollup Rollup { get; set; } = new AnalyticsSeriesRollup();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsGroupedRollup()
        {
        }

        #endregion
    }
}
