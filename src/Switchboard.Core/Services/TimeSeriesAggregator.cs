#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Aggregates request history (or management history) rows into fixed-width, zero-filled time buckets one row at a time, so a time series
    /// can be built while streaming pages from the database without holding every row of the range in memory.
    /// Not thread-safe; use one instance per aggregation.
    /// </summary>
    public class TimeSeriesAggregator
    {
        #region Public-Members

        /// <summary>
        /// Maximum number of buckets one time series may contain. A range and interval that would produce more is
        /// rejected by the management API with 400.
        /// </summary>
        public const int MaxBuckets = 1000;

        /// <summary>
        /// Inclusive window start (UTC).
        /// </summary>
        public DateTime StartUtc { get; }

        /// <summary>
        /// Exclusive window end (UTC).
        /// </summary>
        public DateTime EndUtc { get; }

        /// <summary>
        /// Bucket width in minutes.
        /// </summary>
        public int IntervalMinutes { get; }

        /// <summary>
        /// Number of buckets in the window.
        /// </summary>
        public int BucketCount
        {
            get => _Buckets.Count;
        }

        #endregion

        #region Private-Members

        private readonly long _IntervalTicks;
        private readonly List<TimeSeriesBucket> _Buckets;
        private readonly double[] _DurationSums;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an aggregator. The bucket count is not capped here; callers enforce <see cref="MaxBuckets"/>
        /// with <see cref="CountBuckets"/> before aggregating.
        /// </summary>
        /// <param name="startUtc">Inclusive window start (UTC).</param>
        /// <param name="endUtc">Exclusive window end (UTC).</param>
        /// <param name="intervalMinutes">Bucket width in minutes. Values below 1 are treated as 1.</param>
        public TimeSeriesAggregator(DateTime startUtc, DateTime endUtc, int intervalMinutes)
        {
            if (intervalMinutes < 1) intervalMinutes = 1;
            StartUtc = startUtc;
            EndUtc = endUtc;
            IntervalMinutes = intervalMinutes;
            _IntervalTicks = TimeSpan.FromMinutes(intervalMinutes).Ticks;

            int bucketCount = (int)Math.Min(Int32.MaxValue, CountBuckets(startUtc, endUtc, intervalMinutes));
            _Buckets = new List<TimeSeriesBucket>(bucketCount);
            _DurationSums = new double[bucketCount];
            for (int i = 0; i < bucketCount; i++)
            {
                TimeSeriesBucket bucket = new TimeSeriesBucket();
                bucket.BucketStartUtc = startUtc.AddTicks(_IntervalTicks * i);
                _Buckets.Add(bucket);
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Number of buckets a window and interval produce (at least 1).
        /// </summary>
        /// <param name="startUtc">Inclusive window start (UTC).</param>
        /// <param name="endUtc">Exclusive window end (UTC).</param>
        /// <param name="intervalMinutes">Bucket width in minutes. Values below 1 are treated as 1.</param>
        /// <returns>Bucket count.</returns>
        public static long CountBuckets(DateTime startUtc, DateTime endUtc, int intervalMinutes)
        {
            if (intervalMinutes < 1) intervalMinutes = 1;
            long intervalTicks = TimeSpan.FromMinutes(intervalMinutes).Ticks;
            long totalTicks = endUtc.Ticks - startUtc.Ticks;
            long count = totalTicks <= 0 ? 1 : (totalTicks + intervalTicks - 1) / intervalTicks;
            return count < 1 ? 1 : count;
        }

        /// <summary>
        /// Add one row. Rows outside the window are ignored. Timestamps are normalized to UTC.
        /// </summary>
        /// <param name="row">Request history row; null is ignored.</param>
        public void Add(RequestHistory? row)
        {
            if (row == null) return;
            Add(row.TimestampUtc, row.Success, row.DurationMs);
        }

        /// <summary>
        /// Add one management history row. Rows outside the window are ignored. Timestamps are normalized to UTC.
        /// </summary>
        /// <param name="row">Management history row; null is ignored.</param>
        public void Add(ManagementHistoryRecord? row)
        {
            if (row == null) return;
            Add(row.TimestampUtc, row.Success, row.DurationMs);
        }

        /// <summary>
        /// Add one request. Requests outside the window are ignored. Timestamps are normalized to UTC.
        /// </summary>
        /// <param name="timestamp">When the request was received.</param>
        /// <param name="success">True when the request succeeded (2xx or 3xx).</param>
        /// <param name="durationMs">Request duration in milliseconds.</param>
        public void Add(DateTime timestamp, bool success, double durationMs)
        {
            DateTime ts = timestamp;
            if (ts.Kind == DateTimeKind.Local) ts = ts.ToUniversalTime();
            else if (ts.Kind == DateTimeKind.Unspecified) ts = DateTime.SpecifyKind(ts, DateTimeKind.Utc);

            if (ts < StartUtc || ts >= EndUtc) return;

            long index = (ts.Ticks - StartUtc.Ticks) / _IntervalTicks;
            if (index < 0 || index >= _Buckets.Count) return;

            TimeSeriesBucket bucket = _Buckets[(int)index];
            bucket.Total += 1;
            if (success) bucket.Success += 1;
            else bucket.Failure += 1;
            _DurationSums[index] += durationMs;
        }

        /// <summary>
        /// Add the totals of one bucket counted by the database (requests, successes, and summed duration). An index
        /// outside the window is ignored; counts below 0 are treated as 0.
        /// </summary>
        /// <param name="index">Bucket index from the window start (0-based).</param>
        /// <param name="total">Requests in the bucket.</param>
        /// <param name="success">Successful requests in the bucket.</param>
        /// <param name="durationSumMs">Summed request duration in milliseconds.</param>
        public void AddBucket(long index, long total, long success, double durationSumMs)
        {
            if (index < 0 || index >= _Buckets.Count || total <= 0) return;
            if (success < 0) success = 0;
            if (success > total) success = total;

            TimeSeriesBucket bucket = _Buckets[(int)index];
            bucket.Total += total;
            bucket.Success += success;
            bucket.Failure += total - success;
            _DurationSums[index] += durationSumMs;
        }

        /// <summary>
        /// Finish the aggregation: compute averages and return the ordered buckets.
        /// </summary>
        /// <returns>Buckets covering the window; empty buckets are zero-filled.</returns>
        public List<TimeSeriesBucket> Build()
        {
            for (int i = 0; i < _Buckets.Count; i++)
            {
                if (_Buckets[i].Total > 0)
                    _Buckets[i].AvgDurationMs = Math.Round(_DurationSums[i] / _Buckets[i].Total, 2);
                else
                    _Buckets[i].AvgDurationMs = 0;
            }

            return _Buckets;
        }

        #endregion
    }
}
