#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Numerics;

    /// <summary>
    /// Log-linear latency histogram over microseconds: the HDR layout with 4 significant bits. Values 0 to 15
    /// have one bucket each; every power of two from 2^4 to 2^37 is split into 16 equal sub-buckets, giving
    /// 560 buckets that cover 0 to 2^38 - 1 microseconds (about 76 hours, so the 2^37 microsecond (38 hour)
    /// octave is the last full one). Larger values are clamped into the last bucket; the sum and maximum stay
    /// exact. A percentile reports its bucket's midpoint, so its relative error is below 1/32 (3.2%).
    /// </summary>
    public sealed class AnalyticsHistogram : AnalyticsBucketHistogram
    {
        #region Public-Members

        /// <summary>
        /// Number of buckets: 16 linear buckets plus 34 octaves of 16 sub-buckets.
        /// </summary>
        public const int Buckets = 560;

        /// <summary>
        /// Number of sub-buckets per power of two.
        /// </summary>
        public const int SubBuckets = 16;

        /// <summary>
        /// Largest value with its own bucket range, in microseconds (2^38 - 1). Larger values are clamped into the
        /// last bucket.
        /// </summary>
        public const long MaxTrackedValue = (1L << 38) - 1;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty latency histogram.
        /// </summary>
        public AnalyticsHistogram()
            : base(Buckets)
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Bucket index of a value in microseconds. Integer only: <see cref="BitOperations.Log2(ulong)"/> and a
        /// shift.
        /// </summary>
        /// <param name="valueUs">Value in microseconds; negative maps to 0, beyond <see cref="MaxTrackedValue"/> to the last bucket.</param>
        /// <returns>Bucket index, 0 to 559.</returns>
        public static int GetBucketIndex(long valueUs)
        {
            if (valueUs < SubBuckets)
            {
                if (valueUs < 0) return 0;
                return (int)valueUs;
            }
            if (valueUs > MaxTrackedValue) return Buckets - 1;
            int log2 = BitOperations.Log2((ulong)valueUs);
            int sub = (int)(valueUs >> (log2 - 4)) & (SubBuckets - 1);
            return ((log2 - 3) << 4) + sub;
        }

        /// <summary>
        /// Smallest value in microseconds that maps to a bucket.
        /// </summary>
        /// <param name="index">Bucket index.</param>
        /// <returns>Inclusive lower bound.</returns>
        public static long GetBucketLowerBound(int index)
        {
            if (index < 0 || index >= Buckets) throw new ArgumentOutOfRangeException(nameof(index));
            if (index < SubBuckets) return index;
            int log2 = (index >> 4) + 3;
            long sub = index & (SubBuckets - 1);
            return (1L << log2) + (sub << (log2 - 4));
        }

        /// <summary>
        /// Largest value in microseconds that maps to a bucket (inclusive). The last bucket also holds every larger
        /// value.
        /// </summary>
        /// <param name="index">Bucket index.</param>
        /// <returns>Inclusive upper bound.</returns>
        public static long GetBucketUpperBound(int index)
        {
            if (index < 0 || index >= Buckets) throw new ArgumentOutOfRangeException(nameof(index));
            if (index < SubBuckets) return index;
            int log2 = (index >> 4) + 3;
            return GetBucketLowerBound(index) + (1L << (log2 - 4)) - 1;
        }

        /// <inheritdoc />
        public override int GetIndex(long value)
        {
            return GetBucketIndex(value);
        }

        /// <inheritdoc />
        public override long GetLowerBound(int index)
        {
            return GetBucketLowerBound(index);
        }

        /// <inheritdoc />
        public override long GetUpperBound(int index)
        {
            return GetBucketUpperBound(index);
        }

        /// <summary>
        /// Copy the histogram.
        /// </summary>
        /// <returns>A copy.</returns>
        public AnalyticsHistogram Clone()
        {
            AnalyticsHistogram copy = new AnalyticsHistogram();
            copy.Merge(this);
            return copy;
        }

        #endregion
    }
}
