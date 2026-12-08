#nullable enable

namespace Switchboard.Core.Analytics
{
    /// <summary>
    /// One stripe of a series: <c>int</c> bucket counts of the total, first byte, origin, and overhead latency
    /// histograms and of the request and response size histograms in one array, and <c>long</c> totals in another.
    /// Updated with <c>Interlocked</c> by the recorder and drained with <c>Interlocked.Exchange</c>. A record sets
    /// <see cref="Dirty"/> after its updates, so a drain that clears it first reads every finished record.
    /// </summary>
    internal sealed class AnalyticsStripe
    {
        #region Internal-Members

        internal const int TotalOffset = 0;
        internal const int TtfbOffset = TotalOffset + AnalyticsHistogram.Buckets;
        internal const int OriginOffset = TtfbOffset + AnalyticsHistogram.Buckets;
        internal const int OverheadOffset = OriginOffset + AnalyticsHistogram.Buckets;
        internal const int RequestSizeOffset = OverheadOffset + AnalyticsHistogram.Buckets;
        internal const int ResponseSizeOffset = RequestSizeOffset + AnalyticsSizeHistogram.Buckets;
        internal const int BucketCells = ResponseSizeOffset + AnalyticsSizeHistogram.Buckets;

        internal const int CountCell = 0;
        internal const int BytesInCell = 1;
        internal const int BytesOutCell = 2;
        internal const int TotalSumCell = 3;
        internal const int TotalMaxCell = 4;
        internal const int TtfbSumCell = 5;
        internal const int TtfbMaxCell = 6;
        internal const int OriginSumCell = 7;
        internal const int OriginMaxCell = 8;
        internal const int OverheadSumCell = 9;
        internal const int OverheadMaxCell = 10;
        internal const int RequestSizeSumCell = 11;
        internal const int RequestSizeMaxCell = 12;
        internal const int ResponseSizeSumCell = 13;
        internal const int ResponseSizeMaxCell = 14;
        internal const int TotalCells = 15;

        /// <summary>
        /// Estimated heap bytes of one stripe: the object, the bucket array, and the totals array (about 9.4 KB).
        /// </summary>
        internal const long EstimatedBytes = 40 + (24 + 4L * BucketCells) + (24 + 8L * TotalCells);

        internal readonly int[] Buckets = new int[BucketCells];
        internal readonly long[] Totals = new long[TotalCells];
        internal int Dirty = 0;

        #endregion
    }
}
