#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// The accumulated connection setups of one setup key over a period: a latency histogram of the measured setups
    /// and the number of setups that could not be measured (HTTP/3 origin connections, <c>SetupMeasured: false</c>).
    /// </summary>
    public sealed class AnalyticsSetupRollup
    {
        #region Public-Members

        /// <summary>
        /// Setup key.
        /// </summary>
        public AnalyticsSetupKey Key { get; set; }

        /// <summary>
        /// Measured setups, microseconds.
        /// </summary>
        public AnalyticsHistogram Histogram { get; set; } = new AnalyticsHistogram();

        /// <summary>
        /// Setups that happened but could not be measured.
        /// </summary>
        public long Unmeasured { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty rollup.
        /// </summary>
        public AnalyticsSetupRollup()
        {
        }

        /// <summary>
        /// Instantiate an empty rollup for a key.
        /// </summary>
        /// <param name="key">Setup key.</param>
        public AnalyticsSetupRollup(AnalyticsSetupKey key)
        {
            Key = key;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add another rollup to this one. The key is not changed.
        /// </summary>
        /// <param name="other">Rollup to add.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="other"/> is null.</exception>
        public void Merge(AnalyticsSetupRollup other)
        {
            ArgumentNullException.ThrowIfNull(other);
            Histogram.Merge(other.Histogram);
            Unmeasured += other.Unmeasured;
        }

        /// <summary>
        /// A deep copy.
        /// </summary>
        /// <returns>Copy.</returns>
        public AnalyticsSetupRollup Clone()
        {
            AnalyticsSetupRollup copy = new AnalyticsSetupRollup(Key);
            copy.Merge(this);
            return copy;
        }

        #endregion
    }
}
