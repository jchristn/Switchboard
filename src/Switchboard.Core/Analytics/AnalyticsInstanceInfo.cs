#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// An instance that writes analytics to the database (<c>analytics_instances</c>), with its last flush. An instance
    /// is alive when it flushed within the last two of its flush intervals.
    /// </summary>
    public sealed class AnalyticsInstanceInfo
    {
        #region Public-Members

        /// <summary>
        /// Instance identifier.
        /// </summary>
        public string InstanceId { get; set; } = "";

        /// <summary>
        /// Last successful flush, UTC.
        /// </summary>
        public DateTime LastFlushUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// The instance's Switchboard version.
        /// </summary>
        public string? Version { get; set; } = null;

        /// <summary>
        /// The instance's flush interval in seconds.
        /// </summary>
        public int FlushIntervalSeconds { get; set; } = 15;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsInstanceInfo()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the instance flushed within the last two flush intervals.
        /// </summary>
        /// <param name="nowUtc">Current time, UTC.</param>
        /// <returns>True when alive.</returns>
        public bool IsAlive(DateTime nowUtc)
        {
            return nowUtc - LastFlushUtc <= TimeSpan.FromSeconds(2.0 * Math.Max(1, FlushIntervalSeconds));
        }

        #endregion
    }
}
