#nullable enable

namespace Switchboard.Core.Analytics
{
    using System.Threading;

    /// <summary>
    /// The recording handle of one connection setup key. Setups happen once per new connection, not per request, so
    /// the handle is not striped. Recording allocates nothing.
    /// </summary>
    public sealed class AnalyticsSetupHandle
    {
        #region Public-Members

        /// <summary>
        /// Setup key.
        /// </summary>
        public AnalyticsSetupKey Key { get; }

        #endregion

        #region Private-Members

        private const int SumCell = 0;
        private const int MaxCell = 1;
        private const int UnmeasuredCell = 2;

        private readonly int[] _Buckets = new int[AnalyticsHistogram.Buckets];
        private readonly long[] _Totals = new long[3];
        private int _Dirty = 0;

        #endregion

        #region Constructors-and-Factories

        internal AnalyticsSetupHandle(AnalyticsSetupKey key)
        {
            Key = key;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record one measured setup.
        /// </summary>
        /// <param name="micros">Duration, microseconds; below 0 is recorded as 0.</param>
        public void Record(long micros)
        {
            if (micros < 0) micros = 0;
            Interlocked.Increment(ref _Buckets[AnalyticsHistogram.GetBucketIndex(micros)]);
            Interlocked.Add(ref _Totals[SumCell], micros);
            AnalyticsBucketHistogram.UpdateMax(ref _Totals[MaxCell], micros);
            Volatile.Write(ref _Dirty, 1);
        }

        /// <summary>
        /// Count one setup that could not be measured.
        /// </summary>
        public void RecordUnmeasured()
        {
            Interlocked.Increment(ref _Totals[UnmeasuredCell]);
            Volatile.Write(ref _Dirty, 1);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the handle into a rollup, draining it when <paramref name="reset"/> is true.
        /// </summary>
        /// <param name="reset">True to drain.</param>
        /// <returns>The rollup, or null when nothing was recorded.</returns>
        internal AnalyticsSetupRollup? Collect(bool reset)
        {
            if (reset)
            {
                if (Interlocked.Exchange(ref _Dirty, 0) == 0) return null;
            }
            else if (Volatile.Read(ref _Dirty) == 0)
            {
                return null;
            }

            AnalyticsSetupRollup rollup = new AnalyticsSetupRollup(Key);
            AnalyticsSeriesHandle.CollectHistogram(rollup.Histogram, _Buckets, 0, AnalyticsHistogram.Buckets, _Totals, SumCell, MaxCell, reset);
            rollup.Unmeasured = AnalyticsSeriesHandle.Take(ref _Totals[UnmeasuredCell], reset);
            if (rollup.Histogram.Count == 0 && rollup.Unmeasured == 0) return null;
            return rollup;
        }

        #endregion
    }
}
