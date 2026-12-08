#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// A bounded heavy-hitter counter (Space-Saving, as PepperX's <c>SpaceSavingSketch</c>) over string values: it keeps
    /// at most <see cref="Capacity"/> values; a new value past the capacity replaces the smallest one and inherits its
    /// count, so the counts of the kept values always add up to <see cref="TotalCount"/> and a value's count
    /// overestimates by at most the count it inherited. Each value also keeps its requests by status class; a replacing
    /// value inherits those of the value it replaces too, so they add up the same way. Used for hosts and client
    /// identities (ANALYTICS.md, Privacy). Offering a value already kept allocates nothing. Thread-safe (one lock).
    /// </summary>
    public sealed class AnalyticsSketch
    {
        #region Public-Members

        /// <summary>
        /// Most values kept.
        /// </summary>
        public int Capacity { get; }

        /// <summary>
        /// Values counted since creation (a drain does not reset it).
        /// </summary>
        public long TotalCount
        {
            get
            {
                lock (_Lock)
                {
                    return _TotalCount;
                }
            }
        }

        /// <summary>
        /// Number of values kept.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_Lock)
                {
                    return _Entries.Count;
                }
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<string, long[]> _Entries;
        private long _TotalCount = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="capacity">Most values kept, 1 to 100000.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="capacity"/> is out of range.</exception>
        public AnalyticsSketch(int capacity)
        {
            if (capacity < 1 || capacity > 100000) throw new ArgumentOutOfRangeException(nameof(capacity));
            Capacity = capacity;
            _Entries = new Dictionary<string, long[]>(capacity, StringComparer.Ordinal);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count a value.
        /// </summary>
        /// <param name="value">Value; null or empty is ignored.</param>
        /// <param name="statusClass">Status class of the requests counted.</param>
        /// <param name="count">Amount, at least 1.</param>
        public void Offer(string? value, StatusClassEnum statusClass, long count = 1)
        {
            if (String.IsNullOrEmpty(value) || count < 1) return;
            int slot = Slot(statusClass);
            lock (_Lock)
            {
                _TotalCount += count;
                if (_Entries.TryGetValue(value, out long[]? cell))
                {
                    cell[0] += count;
                    cell[slot] += count;
                    return;
                }
                if (_Entries.Count < Capacity)
                {
                    cell = new long[4];
                    cell[0] = count;
                    cell[slot] = count;
                    _Entries[value] = cell;
                    return;
                }

                string? minKey = null;
                long minCount = Int64.MaxValue;
                foreach (KeyValuePair<string, long[]> kvp in _Entries)
                {
                    if (kvp.Value[0] < minCount || (kvp.Value[0] == minCount && String.CompareOrdinal(kvp.Key, minKey) > 0))
                    {
                        minCount = kvp.Value[0];
                        minKey = kvp.Key;
                    }
                }
                long[] inherited = _Entries[minKey!];
                _Entries.Remove(minKey!);
                inherited[0] += count;
                inherited[slot] += count;
                _Entries[value] = inherited;
            }
        }

        /// <summary>
        /// The kept values and their counts, highest first (ties by value, ordinal).
        /// </summary>
        /// <returns>Values and counts.</returns>
        public List<KeyValuePair<string, AnalyticsDimensionCount>> Top()
        {
            List<KeyValuePair<string, AnalyticsDimensionCount>> result = new List<KeyValuePair<string, AnalyticsDimensionCount>>();
            lock (_Lock)
            {
                foreach (KeyValuePair<string, long[]> kvp in _Entries) result.Add(Entry(kvp));
            }
            result.Sort(Compare);
            return result;
        }

        /// <summary>
        /// The kept values and their counts, highest first, and start over empty.
        /// </summary>
        /// <returns>Values and counts.</returns>
        public List<KeyValuePair<string, AnalyticsDimensionCount>> Drain()
        {
            List<KeyValuePair<string, AnalyticsDimensionCount>> result = new List<KeyValuePair<string, AnalyticsDimensionCount>>();
            lock (_Lock)
            {
                foreach (KeyValuePair<string, long[]> kvp in _Entries) result.Add(Entry(kvp));
                _Entries.Clear();
            }
            result.Sort(Compare);
            return result;
        }

        #endregion

        #region Private-Methods

        private static int Slot(StatusClassEnum statusClass)
        {
            switch (statusClass)
            {
                case StatusClassEnum.Success: return 1;
                case StatusClassEnum.ClientError: return 2;
                default: return 3;
            }
        }

        private static KeyValuePair<string, AnalyticsDimensionCount> Entry(KeyValuePair<string, long[]> kvp)
        {
            long[] c = kvp.Value;
            return new KeyValuePair<string, AnalyticsDimensionCount>(kvp.Key, new AnalyticsDimensionCount(c[0], c[1], c[2], c[3]));
        }

        private static int Compare(KeyValuePair<string, AnalyticsDimensionCount> a, KeyValuePair<string, AnalyticsDimensionCount> b)
        {
            return a.Value.Count != b.Value.Count ? b.Value.Count.CompareTo(a.Value.Count) : String.CompareOrdinal(a.Key, b.Key);
        }

        #endregion
    }
}
