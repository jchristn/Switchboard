#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Threading;

    /// <summary>
    /// The recording handle of one series, resolved once per request or connection through
    /// <see cref="AnalyticsRecorder.Resolve"/>. Recording picks the stripe of the current processor (allocated on its
    /// first use) and updates it with interlocked adds; it allocates nothing once the stripe exists.
    /// </summary>
    public sealed class AnalyticsSeriesHandle
    {
        #region Public-Members

        /// <summary>
        /// Series key.
        /// </summary>
        public AnalyticsSeriesKey Key { get; }

        /// <summary>
        /// The live rate of the series' listener (F5), counted with every record; null when none is kept.
        /// </summary>
        public AnalyticsLiveRate? Live { get; internal set; } = null;

        #endregion

        #region Private-Members

        private readonly AnalyticsStripe?[] _Stripes;
        private readonly int _Mask;
        private long _Peak = 0;

        #endregion

        #region Constructors-and-Factories

        internal AnalyticsSeriesHandle(AnalyticsSeriesKey key, int stripes)
        {
            Key = key;
            _Stripes = new AnalyticsStripe?[stripes];
            _Mask = stripes - 1;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record one request or connection. Values below 0 mean "not measured" for the origin and overhead times,
        /// which are then left out of their histograms; the total and first byte times and the sizes are clamped to 0.
        /// </summary>
        /// <param name="totalUs">Total time, microseconds.</param>
        /// <param name="ttfbUs">Time to first byte, microseconds.</param>
        /// <param name="originUs">Origin time, microseconds, or -1.</param>
        /// <param name="overheadUs">Gateway overhead, microseconds, or -1.</param>
        /// <param name="bytesIn">Bytes in.</param>
        /// <param name="bytesOut">Bytes out.</param>
        public void Record(long totalUs, long ttfbUs, long originUs, long overheadUs, long bytesIn, long bytesOut)
        {
            AnalyticsStripe stripe = GetStripe();
            int[] b = stripe.Buckets;
            long[] t = stripe.Totals;

            if (totalUs < 0) totalUs = 0;
            if (ttfbUs < 0) ttfbUs = 0;
            if (bytesIn < 0) bytesIn = 0;
            if (bytesOut < 0) bytesOut = 0;

            Interlocked.Increment(ref b[AnalyticsStripe.TotalOffset + AnalyticsHistogram.GetBucketIndex(totalUs)]);
            Interlocked.Add(ref t[AnalyticsStripe.TotalSumCell], totalUs);
            AnalyticsBucketHistogram.UpdateMax(ref t[AnalyticsStripe.TotalMaxCell], totalUs);

            Interlocked.Increment(ref b[AnalyticsStripe.TtfbOffset + AnalyticsHistogram.GetBucketIndex(ttfbUs)]);
            Interlocked.Add(ref t[AnalyticsStripe.TtfbSumCell], ttfbUs);
            AnalyticsBucketHistogram.UpdateMax(ref t[AnalyticsStripe.TtfbMaxCell], ttfbUs);

            if (originUs >= 0)
            {
                Interlocked.Increment(ref b[AnalyticsStripe.OriginOffset + AnalyticsHistogram.GetBucketIndex(originUs)]);
                Interlocked.Add(ref t[AnalyticsStripe.OriginSumCell], originUs);
                AnalyticsBucketHistogram.UpdateMax(ref t[AnalyticsStripe.OriginMaxCell], originUs);
            }

            if (overheadUs >= 0)
            {
                Interlocked.Increment(ref b[AnalyticsStripe.OverheadOffset + AnalyticsHistogram.GetBucketIndex(overheadUs)]);
                Interlocked.Add(ref t[AnalyticsStripe.OverheadSumCell], overheadUs);
                AnalyticsBucketHistogram.UpdateMax(ref t[AnalyticsStripe.OverheadMaxCell], overheadUs);
            }

            Interlocked.Increment(ref b[AnalyticsStripe.RequestSizeOffset + AnalyticsSizeHistogram.GetBucketIndex(bytesIn)]);
            Interlocked.Add(ref t[AnalyticsStripe.RequestSizeSumCell], bytesIn);
            AnalyticsBucketHistogram.UpdateMax(ref t[AnalyticsStripe.RequestSizeMaxCell], bytesIn);
            Interlocked.Increment(ref b[AnalyticsStripe.ResponseSizeOffset + AnalyticsSizeHistogram.GetBucketIndex(bytesOut)]);
            Interlocked.Add(ref t[AnalyticsStripe.ResponseSizeSumCell], bytesOut);
            AnalyticsBucketHistogram.UpdateMax(ref t[AnalyticsStripe.ResponseSizeMaxCell], bytesOut);

            Interlocked.Add(ref t[AnalyticsStripe.BytesInCell], bytesIn);
            Interlocked.Add(ref t[AnalyticsStripe.BytesOutCell], bytesOut);
            Interlocked.Increment(ref t[AnalyticsStripe.CountCell]);
            Volatile.Write(ref stripe.Dirty, 1);
            Live?.Add();
        }

        /// <summary>
        /// Record one request or connection with the number in flight in its scope (listener and endpoint, or listener
        /// and TCP endpoint) when it started, itself included; the series keeps the highest per bucket
        /// (<see cref="AnalyticsSeriesRollup.PeakConcurrent"/>).
        /// </summary>
        /// <param name="totalUs">Total time, microseconds.</param>
        /// <param name="ttfbUs">Time to first byte, microseconds.</param>
        /// <param name="originUs">Origin time, microseconds; below 0 when no origin answered.</param>
        /// <param name="overheadUs">Overhead, microseconds; below 0 when not measured.</param>
        /// <param name="bytesIn">Request body bytes.</param>
        /// <param name="bytesOut">Response body bytes.</param>
        /// <param name="concurrent">In flight at start; 0 when not counted.</param>
        public void Record(long totalUs, long ttfbUs, long originUs, long overheadUs, long bytesIn, long bytesOut, long concurrent)
        {
            if (concurrent > 0) AnalyticsBucketHistogram.UpdateMax(ref _Peak, concurrent);
            Record(totalUs, ttfbUs, originUs, overheadUs, bytesIn, bytesOut);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Number of stripes allocated so far.
        /// </summary>
        internal int AllocatedStripes
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _Stripes.Length; i++) if (Volatile.Read(ref _Stripes[i]) != null) n++;
                return n;
            }
        }

        /// <summary>
        /// Read the stripes into a rollup. With <paramref name="reset"/> the cells are exchanged with 0 (a drain);
        /// without, they are only read (a snapshot of what has not been drained).
        /// </summary>
        /// <param name="reset">True to drain.</param>
        /// <returns>The rollup, or null when nothing was recorded.</returns>
        internal AnalyticsSeriesRollup? Collect(bool reset)
        {
            AnalyticsSeriesRollup? rollup = null;
            for (int s = 0; s < _Stripes.Length; s++)
            {
                AnalyticsStripe? stripe = Volatile.Read(ref _Stripes[s]);
                if (stripe == null) continue;
                if (reset)
                {
                    if (Interlocked.Exchange(ref stripe.Dirty, 0) == 0) continue;
                }
                else if (Volatile.Read(ref stripe.Totals[AnalyticsStripe.CountCell]) == 0 && Volatile.Read(ref stripe.Dirty) == 0)
                {
                    continue;
                }

                if (rollup == null) rollup = new AnalyticsSeriesRollup(Key);
                long[] t = stripe.Totals;
                int[] b = stripe.Buckets;
                rollup.Count += Take(ref t[AnalyticsStripe.CountCell], reset);
                rollup.BytesIn += Take(ref t[AnalyticsStripe.BytesInCell], reset);
                rollup.BytesOut += Take(ref t[AnalyticsStripe.BytesOutCell], reset);
                CollectHistogram(rollup.Total, b, AnalyticsStripe.TotalOffset, AnalyticsHistogram.Buckets, t, AnalyticsStripe.TotalSumCell, AnalyticsStripe.TotalMaxCell, reset);
                CollectHistogram(rollup.Ttfb, b, AnalyticsStripe.TtfbOffset, AnalyticsHistogram.Buckets, t, AnalyticsStripe.TtfbSumCell, AnalyticsStripe.TtfbMaxCell, reset);
                CollectHistogram(rollup.Origin, b, AnalyticsStripe.OriginOffset, AnalyticsHistogram.Buckets, t, AnalyticsStripe.OriginSumCell, AnalyticsStripe.OriginMaxCell, reset);
                CollectHistogram(rollup.Overhead, b, AnalyticsStripe.OverheadOffset, AnalyticsHistogram.Buckets, t, AnalyticsStripe.OverheadSumCell, AnalyticsStripe.OverheadMaxCell, reset);
                CollectHistogram(rollup.RequestSize, b, AnalyticsStripe.RequestSizeOffset, AnalyticsSizeHistogram.Buckets, t, AnalyticsStripe.RequestSizeSumCell, AnalyticsStripe.RequestSizeMaxCell, reset);
                CollectHistogram(rollup.ResponseSize, b, AnalyticsStripe.ResponseSizeOffset, AnalyticsSizeHistogram.Buckets, t, AnalyticsStripe.ResponseSizeSumCell, AnalyticsStripe.ResponseSizeMaxCell, reset);
            }

            if (rollup != null && rollup.Count == 0 && rollup.Total.Count == 0) return null;
            if (rollup != null) rollup.PeakConcurrent = reset ? Interlocked.Exchange(ref _Peak, 0) : Interlocked.Read(ref _Peak);
            return rollup;
        }

        internal static long Take(ref long cell, bool reset)
        {
            return reset ? Interlocked.Exchange(ref cell, 0) : Volatile.Read(ref cell);
        }

        internal static void CollectHistogram(AnalyticsBucketHistogram target, int[] buckets, int offset, int count, long[] totals, int sumCell, int maxCell, bool reset)
        {
            for (int i = 0; i < count; i++)
            {
                int value = reset ? Interlocked.Exchange(ref buckets[offset + i], 0) : Volatile.Read(ref buckets[offset + i]);
                if (value != 0) target.AddBucket(i, value);
            }
            long sum = Take(ref totals[sumCell], reset);
            long max = Take(ref totals[maxCell], reset);
            target.AddTotals(sum, max);
        }

        #endregion

        #region Private-Methods

        private AnalyticsStripe GetStripe()
        {
            int index = Thread.GetCurrentProcessorId() & _Mask;
            AnalyticsStripe? stripe = Volatile.Read(ref _Stripes[index]);
            if (stripe != null) return stripe;
            AnalyticsStripe created = new AnalyticsStripe();
            AnalyticsStripe? existing = Interlocked.CompareExchange(ref _Stripes[index], created, null);
            return existing ?? created;
        }

        #endregion
    }
}
