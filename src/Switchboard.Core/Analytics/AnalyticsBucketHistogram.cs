#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Threading;

    /// <summary>
    /// Base of the analytics histograms: a fixed array of bucket counts plus an exact count, sum, and maximum.
    /// Derived types define the bucket layout. Merging is element-wise addition, so it is associative and
    /// commutative, and merging the histograms of disjoint sets of values equals the histogram of their union.
    /// <see cref="Record(long)"/> is thread safe and allocates nothing; reads and merges taken while other
    /// threads record are not a consistent snapshot.
    /// </summary>
    public abstract class AnalyticsBucketHistogram
    {
        #region Public-Members

        /// <summary>
        /// Number of buckets in this histogram's layout.
        /// </summary>
        public int BucketCount
        {
            get
            {
                return _Counts.Length;
            }
        }

        /// <summary>
        /// Number of values recorded.
        /// </summary>
        public long Count
        {
            get
            {
                return Volatile.Read(ref _Count);
            }
        }

        /// <summary>
        /// Exact sum of the values recorded.
        /// </summary>
        public long Sum
        {
            get
            {
                return Volatile.Read(ref _Sum);
            }
        }

        /// <summary>
        /// Exact largest value recorded, or 0 when empty. Values beyond the last bucket's range are clamped into
        /// that bucket but not here.
        /// </summary>
        public long Max
        {
            get
            {
                return Volatile.Read(ref _Max);
            }
        }

        /// <summary>
        /// Exact average of the values recorded, or 0 when empty.
        /// </summary>
        public double Average
        {
            get
            {
                long count = Count;
                if (count == 0) return 0;
                return (double)Sum / count;
            }
        }

        /// <summary>
        /// Median (50th percentile), or 0 when empty.
        /// </summary>
        public double P50
        {
            get
            {
                return GetPercentile(50);
            }
        }

        /// <summary>
        /// 95th percentile, or 0 when empty.
        /// </summary>
        public double P95
        {
            get
            {
                return GetPercentile(95);
            }
        }

        /// <summary>
        /// 99th percentile, or 0 when empty.
        /// </summary>
        public double P99
        {
            get
            {
                return GetPercentile(99);
            }
        }

        /// <summary>
        /// 99.9th percentile, or 0 when empty.
        /// </summary>
        public double P999
        {
            get
            {
                return GetPercentile(99.9);
            }
        }

        #endregion

        #region Private-Members

        private readonly long[] _Counts;
        private long _Count = 0;
        private long _Sum = 0;
        private long _Max = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty histogram.
        /// </summary>
        /// <param name="bucketCount">Number of buckets in the derived layout.</param>
        protected AnalyticsBucketHistogram(int bucketCount)
        {
            if (bucketCount < 1) throw new ArgumentOutOfRangeException(nameof(bucketCount));
            _Counts = new long[bucketCount];
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Bucket index for a value in this histogram's layout. Negative values map to bucket 0; values beyond
        /// the last bucket's range map to the last bucket.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Bucket index.</returns>
        public abstract int GetIndex(long value);

        /// <summary>
        /// Smallest value that maps to a bucket.
        /// </summary>
        /// <param name="index">Bucket index.</param>
        /// <returns>Inclusive lower bound.</returns>
        public abstract long GetLowerBound(int index);

        /// <summary>
        /// Largest value that maps to a bucket (inclusive). The last bucket also holds every larger value.
        /// </summary>
        /// <param name="index">Bucket index.</param>
        /// <returns>Inclusive upper bound.</returns>
        public abstract long GetUpperBound(int index);

        /// <summary>
        /// Record one value. Thread safe and allocation free. Negative values are recorded as 0.
        /// </summary>
        /// <param name="value">Value.</param>
        public void Record(long value)
        {
            RecordCount(value, 1);
        }

        /// <summary>
        /// Record a value several times. Thread safe and allocation free. Negative values are recorded as 0.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="count">Number of occurrences; nothing is recorded when not positive.</param>
        public void RecordCount(long value, long count)
        {
            if (count <= 0) return;
            if (value < 0) value = 0;
            Interlocked.Add(ref _Counts[GetIndex(value)], count);
            Interlocked.Add(ref _Sum, value * count);
            UpdateMax(ref _Max, value);
            Interlocked.Add(ref _Count, count);
        }

        /// <summary>
        /// Number of values in a bucket.
        /// </summary>
        /// <param name="index">Bucket index.</param>
        /// <returns>Count.</returns>
        public long GetBucketCount(int index)
        {
            return Volatile.Read(ref _Counts[index]);
        }

        /// <summary>
        /// Midpoint of a bucket: the value reported for every value in it.
        /// </summary>
        /// <param name="index">Bucket index.</param>
        /// <returns>Midpoint.</returns>
        public double GetMidpoint(int index)
        {
            long lower = GetLowerBound(index);
            long upper = GetUpperBound(index);
            return lower + (upper - lower) / 2.0;
        }

        /// <summary>
        /// Value at a percentile, using the nearest-rank definition: the bucket holding the value of rank
        /// <c>ceil(p / 100 * Count)</c> is found and its midpoint reported, capped at <see cref="Max"/>.
        /// </summary>
        /// <param name="percentile">Percentile, 0 to 100.</param>
        /// <returns>Value, or 0 when empty.</returns>
        public double GetPercentile(double percentile)
        {
            if (Double.IsNaN(percentile)) throw new ArgumentOutOfRangeException(nameof(percentile));
            percentile = Math.Clamp(percentile, 0, 100);

            long total = 0;
            for (int i = 0; i < _Counts.Length; i++) total += Volatile.Read(ref _Counts[i]);
            if (total == 0) return 0;

            long rank = (long)Math.Ceiling(percentile / 100.0 * total);
            if (rank < 1) rank = 1;
            if (rank > total) rank = total;

            long cumulative = 0;
            int last = _Counts.Length - 1;
            for (int i = 0; i < _Counts.Length; i++)
            {
                cumulative += Volatile.Read(ref _Counts[i]);
                if (cumulative >= rank)
                {
                    last = i;
                    break;
                }
            }

            double value = GetMidpoint(last);
            long max = Max;
            if (max > 0 && value > max) value = max;
            return value;
        }

        /// <summary>
        /// Add another histogram's counts, sum, and maximum into this one.
        /// </summary>
        /// <param name="other">Histogram of the same type.</param>
        public void Merge(AnalyticsBucketHistogram other)
        {
            ArgumentNullException.ThrowIfNull(other);
            if (other.GetType() != GetType() || other._Counts.Length != _Counts.Length)
                throw new ArgumentException("Histograms of different layouts cannot be merged.", nameof(other));

            long added = 0;
            for (int i = 0; i < _Counts.Length; i++)
            {
                long c = Volatile.Read(ref other._Counts[i]);
                if (c == 0) continue;
                Interlocked.Add(ref _Counts[i], c);
                added += c;
            }

            Interlocked.Add(ref _Sum, other.Sum);
            UpdateMax(ref _Max, other.Max);
            Interlocked.Add(ref _Count, added);
        }

        /// <summary>
        /// Clear every bucket, the count, the sum, and the maximum.
        /// </summary>
        public void Reset()
        {
            for (int i = 0; i < _Counts.Length; i++) Volatile.Write(ref _Counts[i], 0);
            Volatile.Write(ref _Sum, 0);
            Volatile.Write(ref _Max, 0);
            Volatile.Write(ref _Count, 0);
        }

        /// <summary>
        /// True when another histogram has the same layout, bucket counts, count, sum, and maximum.
        /// </summary>
        /// <param name="other">Histogram to compare.</param>
        /// <returns>True when equal.</returns>
        public bool ContentEquals(AnalyticsBucketHistogram? other)
        {
            if (other == null) return false;
            if (other.GetType() != GetType() || other._Counts.Length != _Counts.Length) return false;
            if (other.Count != Count || other.Sum != Sum || other.Max != Max) return false;
            for (int i = 0; i < _Counts.Length; i++)
            {
                if (Volatile.Read(ref _Counts[i]) != Volatile.Read(ref other._Counts[i])) return false;
            }
            return true;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add a drained count to one bucket (also raises <see cref="Count"/>).
        /// </summary>
        /// <param name="index">Bucket index.</param>
        /// <param name="count">Count to add.</param>
        internal void AddBucket(int index, long count)
        {
            if (count == 0) return;
            Interlocked.Add(ref _Counts[index], count);
            Interlocked.Add(ref _Count, count);
        }

        /// <summary>
        /// Add to the sum and raise the maximum, without touching buckets.
        /// </summary>
        /// <param name="sum">Sum to add.</param>
        /// <param name="max">Candidate maximum.</param>
        internal void AddTotals(long sum, long max)
        {
            Interlocked.Add(ref _Sum, sum);
            UpdateMax(ref _Max, max);
        }

        /// <summary>
        /// Raise a maximum cell to a value without a lock.
        /// </summary>
        /// <param name="cell">Cell holding the maximum.</param>
        /// <param name="value">Candidate.</param>
        internal static void UpdateMax(ref long cell, long value)
        {
            long current = Volatile.Read(ref cell);
            while (value > current)
            {
                long seen = Interlocked.CompareExchange(ref cell, value, current);
                if (seen == current) return;
                current = seen;
            }
        }

        #endregion
    }
}
