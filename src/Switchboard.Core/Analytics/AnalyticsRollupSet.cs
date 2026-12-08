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
        /// Dimension counts by key: requests, and requests by status class.
        /// </summary>
        public Dictionary<AnalyticsCounterKey, AnalyticsDimensionCount> Dimensions { get; } = new Dictionary<AnalyticsCounterKey, AnalyticsDimensionCount>();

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
        /// <param name="count">Requests.</param>
        /// <param name="success">Successful requests; 0 by default.</param>
        /// <param name="clientError">Client errors; 0 by default.</param>
        /// <param name="serverError">Server errors; 0 by default.</param>
        public void AddDimension(AnalyticsCounterKey key, long count, long success = 0, long clientError = 0, long serverError = 0)
        {
            if (!Dimensions.TryGetValue(key, out AnalyticsDimensionCount? current))
            {
                current = new AnalyticsDimensionCount();
                Dimensions[key] = current;
            }
            current.Add(count, success, clientError, serverError);
        }

        /// <summary>
        /// Add to a dimension count (the argument is copied, never kept).
        /// </summary>
        /// <param name="key">Dimension key.</param>
        /// <param name="value">Counts to add.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="value"/> is null.</exception>
        public void AddDimension(AnalyticsCounterKey key, AnalyticsDimensionCount value)
        {
            ArgumentNullException.ThrowIfNull(value);
            AddDimension(key, value.Count, value.SuccessCount, value.ClientErrorCount, value.ServerErrorCount);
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
            foreach (KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount> kvp in other.Dimensions) AddDimension(kvp.Key, kvp.Value);
        }

        /// <summary>
        /// Keep at most <see cref="AnalyticsDimensionKinds.Cap"/> values per dimension kind, listener, endpoint, TCP
        /// endpoint, and origin: the highest counts stay (ties by value, ordinal), the rest are added to
        /// <c>(other)</c> with their status counts, so the counts still add up. A stored bucket is capped before it is
        /// written.
        /// </summary>
        /// <returns>Number of values folded into <c>(other)</c>.</returns>
        public int CapDimensions()
        {
            Dictionary<AnalyticsCounterKey, List<KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount>>> groups = new Dictionary<AnalyticsCounterKey, List<KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount>>>();
            foreach (KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount> kvp in Dimensions)
            {
                AnalyticsCounterKey k = kvp.Key;
                AnalyticsCounterKey group = new AnalyticsCounterKey(k.Name, k.Listener, k.Endpoint, k.TcpEndpoint, k.Origin, null);
                if (!groups.TryGetValue(group, out List<KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount>>? list))
                {
                    list = new List<KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount>>();
                    groups[group] = list;
                }
                list.Add(kvp);
            }

            int folded = 0;
            foreach (KeyValuePair<AnalyticsCounterKey, List<KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount>>> group in groups)
            {
                int cap = AnalyticsDimensionKinds.Cap(group.Key.Name);
                List<KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount>> values = group.Value;
                int named = 0;
                foreach (KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount> v in values)
                {
                    if (!String.Equals(v.Key.Value, AnalyticsSeriesKey.Other, StringComparison.Ordinal)) named++;
                }
                if (named <= cap) continue;

                values.Sort((a, b) => a.Value.Count != b.Value.Count ? b.Value.Count.CompareTo(a.Value.Count) : String.CompareOrdinal(a.Key.Value, b.Key.Value));
                AnalyticsDimensionCount moved = new AnalyticsDimensionCount();
                int kept = 0;
                foreach (KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount> v in values)
                {
                    if (String.Equals(v.Key.Value, AnalyticsSeriesKey.Other, StringComparison.Ordinal)) continue;
                    if (kept < cap)
                    {
                        kept++;
                        continue;
                    }
                    Dimensions.Remove(v.Key);
                    moved.Add(v.Value);
                    folded++;
                }
                AnalyticsCounterKey g = group.Key;
                AddDimension(new AnalyticsCounterKey(g.Name, g.Listener, g.Endpoint, g.TcpEndpoint, g.Origin, AnalyticsSeriesKey.Other), moved);
            }
            return folded;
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
