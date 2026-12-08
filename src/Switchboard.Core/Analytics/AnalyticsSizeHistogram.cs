#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Numerics;

    /// <summary>
    /// Power-of-two size histogram over bytes: bucket 0 holds 0, bucket <c>i</c> (1 to 40) holds
    /// <c>2^(i-1)</c> to <c>2^i - 1</c>, and bucket 41 holds 2^40 bytes and up: 42 buckets. The sum (total
    /// bytes) and maximum are exact.
    /// </summary>
    public sealed class AnalyticsSizeHistogram : AnalyticsBucketHistogram
    {
        #region Public-Members

        /// <summary>
        /// Number of buckets.
        /// </summary>
        public const int Buckets = 42;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty size histogram.
        /// </summary>
        public AnalyticsSizeHistogram()
            : base(Buckets)
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Bucket index of a size in bytes.
        /// </summary>
        /// <param name="bytes">Size; negative maps to 0, 2^40 and up to the last bucket.</param>
        /// <returns>Bucket index, 0 to 41.</returns>
        public static int GetBucketIndex(long bytes)
        {
            if (bytes <= 0) return 0;
            int index = BitOperations.Log2((ulong)bytes) + 1;
            if (index > Buckets - 1) return Buckets - 1;
            return index;
        }

        /// <summary>
        /// Smallest size in bytes that maps to a bucket.
        /// </summary>
        /// <param name="index">Bucket index.</param>
        /// <returns>Inclusive lower bound.</returns>
        public static long GetBucketLowerBound(int index)
        {
            if (index < 0 || index >= Buckets) throw new ArgumentOutOfRangeException(nameof(index));
            if (index == 0) return 0;
            return 1L << (index - 1);
        }

        /// <summary>
        /// Largest size in bytes that maps to a bucket (inclusive). The last bucket also holds every larger size.
        /// </summary>
        /// <param name="index">Bucket index.</param>
        /// <returns>Inclusive upper bound.</returns>
        public static long GetBucketUpperBound(int index)
        {
            if (index < 0 || index >= Buckets) throw new ArgumentOutOfRangeException(nameof(index));
            if (index == 0) return 0;
            if (index == Buckets - 1) return 1L << (index - 1);
            return (1L << index) - 1;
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
        public AnalyticsSizeHistogram Clone()
        {
            AnalyticsSizeHistogram copy = new AnalyticsSizeHistogram();
            copy.Merge(this);
            return copy;
        }

        #endregion
    }
}
