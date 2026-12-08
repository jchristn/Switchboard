#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A bounded heavy-hitter counter (Space-Saving, as PepperX's <c>SpaceSavingSketch</c>) over string values: it keeps
    /// at most <see cref="Capacity"/> values; a new value past the capacity replaces the smallest one and inherits its
    /// count, so the counts of the kept values always add up to <see cref="TotalCount"/> and a value's count
    /// overestimates by at most the count it inherited. Used for hosts and client identities (ANALYTICS.md, Privacy).
    /// Offering a value already kept allocates nothing. Thread-safe (one lock).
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
        /// <param name="count">Amount, at least 1.</param>
        public void Offer(string? value, long count = 1)
        {
            if (String.IsNullOrEmpty(value) || count < 1) return;
            lock (_Lock)
            {
                _TotalCount += count;
                if (_Entries.TryGetValue(value, out long[]? cell))
                {
                    cell[0] += count;
                    return;
                }
                if (_Entries.Count < Capacity)
                {
                    _Entries[value] = new long[] { count };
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
                _Entries.Remove(minKey!);
                _Entries[value] = new long[] { minCount + count };
            }
        }

        /// <summary>
        /// The kept values and their counts, highest first (ties by value, ordinal).
        /// </summary>
        /// <returns>Values and counts.</returns>
        public List<KeyValuePair<string, long>> Top()
        {
            List<KeyValuePair<string, long>> result = new List<KeyValuePair<string, long>>();
            lock (_Lock)
            {
                foreach (KeyValuePair<string, long[]> kvp in _Entries) result.Add(new KeyValuePair<string, long>(kvp.Key, kvp.Value[0]));
            }
            result.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : String.CompareOrdinal(a.Key, b.Key));
            return result;
        }

        /// <summary>
        /// The kept values and their counts, highest first, and start over empty.
        /// </summary>
        /// <returns>Values and counts.</returns>
        public List<KeyValuePair<string, long>> Drain()
        {
            List<KeyValuePair<string, long>> result = new List<KeyValuePair<string, long>>();
            lock (_Lock)
            {
                foreach (KeyValuePair<string, long[]> kvp in _Entries) result.Add(new KeyValuePair<string, long>(kvp.Key, kvp.Value[0]));
                _Entries.Clear();
            }
            result.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : String.CompareOrdinal(a.Key, b.Key));
            return result;
        }

        #endregion
    }
}
