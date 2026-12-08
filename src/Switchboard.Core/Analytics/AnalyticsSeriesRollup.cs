#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// The accumulated records of one series over a period: the count, byte sums, and the six histograms. Merging two
    /// rollups adds their counts and buckets, so a merged percentile is exact to the bucket.
    /// </summary>
    public sealed class AnalyticsSeriesRollup
    {
        #region Public-Members

        /// <summary>
        /// Series key.
        /// </summary>
        public AnalyticsSeriesKey Key { get; set; }

        /// <summary>
        /// Number of records.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Request body bytes (HTTP), or bytes client to origin (TCP).
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response body bytes (HTTP), or bytes origin to client (TCP).
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// Total time, microseconds.
        /// </summary>
        public AnalyticsHistogram Total { get; set; } = new AnalyticsHistogram();

        /// <summary>
        /// Time to first byte, microseconds.
        /// </summary>
        public AnalyticsHistogram Ttfb { get; set; } = new AnalyticsHistogram();

        /// <summary>
        /// Origin time, microseconds.
        /// </summary>
        public AnalyticsHistogram Origin { get; set; } = new AnalyticsHistogram();

        /// <summary>
        /// Gateway overhead, microseconds.
        /// </summary>
        public AnalyticsHistogram Overhead { get; set; } = new AnalyticsHistogram();

        /// <summary>
        /// Request size, bytes.
        /// </summary>
        public AnalyticsSizeHistogram RequestSize { get; set; } = new AnalyticsSizeHistogram();

        /// <summary>
        /// Response size, bytes.
        /// </summary>
        public AnalyticsSizeHistogram ResponseSize { get; set; } = new AnalyticsSizeHistogram();

        /// <summary>
        /// The most requests (or TCP connections) in flight at once in the series' scope (listener and endpoint, or
        /// listener and TCP endpoint), counted on start and end; merging keeps the higher. 0 when not counted.
        /// </summary>
        public long PeakConcurrent { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty rollup.
        /// </summary>
        public AnalyticsSeriesRollup()
        {
        }

        /// <summary>
        /// Instantiate an empty rollup for a key.
        /// </summary>
        /// <param name="key">Series key.</param>
        public AnalyticsSeriesRollup(AnalyticsSeriesKey key)
        {
            Key = key;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add another rollup's counts and buckets to this one. The key is not changed.
        /// </summary>
        /// <param name="other">Rollup to add.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="other"/> is null.</exception>
        public void Merge(AnalyticsSeriesRollup other)
        {
            ArgumentNullException.ThrowIfNull(other);
            Count += other.Count;
            BytesIn += other.BytesIn;
            BytesOut += other.BytesOut;
            Total.Merge(other.Total);
            Ttfb.Merge(other.Ttfb);
            Origin.Merge(other.Origin);
            Overhead.Merge(other.Overhead);
            RequestSize.Merge(other.RequestSize);
            ResponseSize.Merge(other.ResponseSize);
            if (other.PeakConcurrent > PeakConcurrent) PeakConcurrent = other.PeakConcurrent;
        }

        /// <summary>
        /// A deep copy.
        /// </summary>
        /// <returns>Copy.</returns>
        public AnalyticsSeriesRollup Clone()
        {
            AnalyticsSeriesRollup copy = new AnalyticsSeriesRollup(Key);
            copy.Merge(this);
            return copy;
        }

        #endregion
    }
}
