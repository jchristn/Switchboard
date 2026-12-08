#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Everything recorded over a period, by key: series rollups, connection setup rollups, named counters, and
    /// dimension counts. One set is drained from the recorder per flush, and one is stored per tier, bucket, and
    /// instance.
    /// </summary>
    public sealed class AnalyticsRollupSet
    {
        #region Public-Members

        /// <summary>
        /// Series rollups by key.
        /// </summary>
        public Dictionary<AnalyticsSeriesKey, AnalyticsSeriesRollup> Series { get; } = new Dictionary<AnalyticsSeriesKey, AnalyticsSeriesRollup>();

        /// <summary>
        /// Connection setup rollups by key.
        /// </summary>
        public Dictionary<AnalyticsSetupKey, AnalyticsSetupRollup> Setup { get; } = new Dictionary<AnalyticsSetupKey, AnalyticsSetupRollup>();

        /// <summary>
        /// Named counter values by key.
        /// </summary>
        public Dictionary<AnalyticsCounterKey, long> Counters { get; } = new Dictionary<AnalyticsCounterKey, long>();

        /// <summary>
        /// Dimension counts by key.
        /// </summary>
        public Dictionary<AnalyticsCounterKey, long> Dimensions { get; } = new Dictionary<AnalyticsCounterKey, long>();

        /// <summary>
        /// True when nothing is held.
        /// </summary>
        public bool IsEmpty
        {
            get { return Series.Count == 0 && Setup.Count == 0 && Counters.Count == 0 && Dimensions.Count == 0; }
        }

        /// <summary>
        /// Total record count over every series.
        /// </summary>
        public long RecordCount
        {
            get
            {
                long total = 0;
                foreach (AnalyticsSeriesRollup rollup in Series.Values) total += rollup.Count;
                return total;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty set.
        /// </summary>
        public AnalyticsRollupSet()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a series rollup (merged into the one with the same key; the argument is copied, never kept).
        /// </summary>
        /// <param name="rollup">Rollup.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="rollup"/> is null.</exception>
        public void Add(AnalyticsSeriesRollup rollup)
        {
            ArgumentNullException.ThrowIfNull(rollup);
            if (!Series.TryGetValue(rollup.Key, out AnalyticsSeriesRollup? existing))
            {
                existing = new AnalyticsSeriesRollup(rollup.Key);
                Series[rollup.Key] = existing;
            }
            existing.Merge(rollup);
        }

        /// <summary>
        /// Add a setup rollup (merged into the one with the same key; the argument is copied, never kept).
        /// </summary>
        /// <param name="rollup">Rollup.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="rollup"/> is null.</exception>
        public void Add(AnalyticsSetupRollup rollup)
        {
            ArgumentNullException.ThrowIfNull(rollup);
            if (!Setup.TryGetValue(rollup.Key, out AnalyticsSetupRollup? existing))
            {
                existing = new AnalyticsSetupRollup(rollup.Key);
                Setup[rollup.Key] = existing;
            }
            existing.Merge(rollup);
        }

        /// <summary>
        /// Add to a counter.
        /// </summary>
        /// <param name="key">Counter key.</param>
        /// <param name="value">Amount.</param>
        public void AddCounter(AnalyticsCounterKey key, long value)
        {
            Counters.TryGetValue(key, out long current);
            Counters[key] = current + value;
        }

        /// <summary>
        /// Add to a dimension count.
        /// </summary>
        /// <param name="key">Dimension key.</param>
        /// <param name="value">Amount.</param>
        public void AddDimension(AnalyticsCounterKey key, long value)
        {
            Dimensions.TryGetValue(key, out long current);
            Dimensions[key] = current + value;
        }

        /// <summary>
        /// Add everything in another set to this one.
        /// </summary>
        /// <param name="other">Set to add.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="other"/> is null.</exception>
        public void Merge(AnalyticsRollupSet other)
        {
            ArgumentNullException.ThrowIfNull(other);
            foreach (AnalyticsSeriesRollup rollup in other.Series.Values) Add(rollup);
            foreach (AnalyticsSetupRollup rollup in other.Setup.Values) Add(rollup);
            foreach (KeyValuePair<AnalyticsCounterKey, long> kvp in other.Counters) AddCounter(kvp.Key, kvp.Value);
            foreach (KeyValuePair<AnalyticsCounterKey, long> kvp in other.Dimensions) AddDimension(kvp.Key, kvp.Value);
        }

        /// <summary>
        /// A deep copy.
        /// </summary>
        /// <returns>Copy.</returns>
        public AnalyticsRollupSet Clone()
        {
            AnalyticsRollupSet copy = new AnalyticsRollupSet();
            copy.Merge(this);
            return copy;
        }

        #endregion
    }
}
