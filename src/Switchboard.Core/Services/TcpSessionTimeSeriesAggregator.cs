#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Aggregates TCP session history rows into fixed-width, zero-filled time buckets one row at a time, as
    /// <see cref="TimeSeriesAggregator"/> does for request history. Counts, bytes, durations, connect latency, and outcome
    /// counts go to the bucket the session closed in. Concurrency (peak and average open connections) counts every
    /// stored session over the time it was open, clipped to the window. Memory is bounded by the bucket count (60 slots
    /// per bucket for the peak). Not thread-safe; use one instance per aggregation.
    /// </summary>
    public class TcpSessionTimeSeriesAggregator
    {
        #region Public-Members

        /// <summary>
        /// Slots per bucket used to measure the peak number of open connections. Value is 60.
        /// </summary>
        public const int SlotsPerBucket = 60;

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
        private readonly long _SlotTicks;
        private readonly List<TcpSessionTimeSeriesBucket> _Buckets;
        private readonly double[] _DurationSums;
        private readonly double[] _LatencySums;
        private readonly long[] _LatencyCounts;
        private readonly long[] _SlotDeltas;
        private readonly long[] _FullBucketDeltas;
        private readonly long[] _PartialTicks;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an aggregator. The bucket count is not capped here; callers enforce
        /// <see cref="TimeSeriesAggregator.MaxBuckets"/> with <see cref="TimeSeriesAggregator.CountBuckets"/> first.
        /// </summary>
        /// <param name="startUtc">Inclusive window start (UTC).</param>
        /// <param name="endUtc">Exclusive window end (UTC).</param>
        /// <param name="intervalMinutes">Bucket width in minutes. Values below 1 are treated as 1.</param>
        public TcpSessionTimeSeriesAggregator(DateTime startUtc, DateTime endUtc, int intervalMinutes)
        {
            if (intervalMinutes < 1) intervalMinutes = 1;
            StartUtc = Utc(startUtc);
            EndUtc = Utc(endUtc);
            IntervalMinutes = intervalMinutes;
            _IntervalTicks = TimeSpan.FromMinutes(intervalMinutes).Ticks;
            _SlotTicks = _IntervalTicks / SlotsPerBucket;

            int bucketCount = (int)Math.Min(Int32.MaxValue / SlotsPerBucket - 1, TimeSeriesAggregator.CountBuckets(StartUtc, EndUtc, intervalMinutes));
            _Buckets = new List<TcpSessionTimeSeriesBucket>(bucketCount);
            _DurationSums = new double[bucketCount];
            _LatencySums = new double[bucketCount];
            _LatencyCounts = new long[bucketCount];
            _SlotDeltas = new long[bucketCount * SlotsPerBucket + 1];
            _FullBucketDeltas = new long[bucketCount + 1];
            _PartialTicks = new long[bucketCount];
            for (int i = 0; i < bucketCount; i++)
            {
                TcpSessionTimeSeriesBucket bucket = new TcpSessionTimeSeriesBucket();
                bucket.BucketStartUtc = StartUtc.AddTicks(_IntervalTicks * i);
                _Buckets.Add(bucket);
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add one closed session. A session that closed outside the window adds nothing to the counts but still adds
        /// its open time inside the window to the concurrency figures. Timestamps are normalized to UTC.
        /// </summary>
        /// <param name="row">Session; null is ignored.</param>
        public void Add(TcpSessionRecord? row)
        {
            if (row == null) return;

            AddOpenInterval(row.ConnectedUtc, row.ClosedUtc);

            DateTime closed = Utc(row.ClosedUtc);
            if (closed < StartUtc || closed >= EndUtc) return;
            long index = (closed.Ticks - StartUtc.Ticks) / _IntervalTicks;
            if (index < 0 || index >= _Buckets.Count) return;

            TcpSessionTimeSeriesBucket bucket = _Buckets[(int)index];
            bucket.Total += 1;
            if (TcpCloseReasons.IsFailure(row.Outcome)) bucket.Failure += 1;
            else bucket.Success += 1;
            switch (row.Outcome)
            {
                case TcpOutcomeEnum.Clean: bucket.Clean += 1; break;
                case TcpOutcomeEnum.DialFailure: bucket.DialFailure += 1; break;
                case TcpOutcomeEnum.ResetOrTimeout: bucket.ResetOrTimeout += 1; break;
                case TcpOutcomeEnum.Rejected: bucket.Rejected += 1; break;
                case TcpOutcomeEnum.Drained: bucket.Drained += 1; break;
            }
            bucket.BytesIn += Math.Max(0, row.BytesFromClient);
            bucket.BytesOut += Math.Max(0, row.BytesToClient);
            _DurationSums[index] += Math.Max(0, row.DurationMs);
            if (row.ConnectLatencyMs.HasValue)
            {
                _LatencySums[index] += row.ConnectLatencyMs.Value;
                _LatencyCounts[index] += 1;
            }
        }

        /// <summary>
        /// Add the sessions that closed in one bucket, as counted by the database. Equivalent to calling
        /// <see cref="Add(TcpSessionRecord?)"/> for each of them, except for the open-interval part, which is added by
        /// <see cref="AddOpenInterval"/>. An index outside the window is ignored.
        /// </summary>
        /// <param name="index">Bucket index of the close time from the window start (0-based).</param>
        /// <param name="outcomes">Sessions per outcome group. Cannot be null.</param>
        /// <param name="bytesIn">Summed bytes from clients (negative values counted as 0 per session).</param>
        /// <param name="bytesOut">Summed bytes to clients (negative values counted as 0 per session).</param>
        /// <param name="durationSumMs">Summed duration in milliseconds (negative values counted as 0 per session).</param>
        /// <param name="latencySumMs">Summed connect latency of the sessions that have one, in milliseconds.</param>
        /// <param name="latencyCount">Sessions that have a connect latency.</param>
        /// <exception cref="ArgumentNullException">Thrown when outcomes is null.</exception>
        public void AddClosedBucket(long index, IReadOnlyDictionary<TcpOutcomeEnum, long> outcomes, long bytesIn, long bytesOut, double durationSumMs, double latencySumMs, long latencyCount)
        {
            ArgumentNullException.ThrowIfNull(outcomes);
            if (index < 0 || index >= _Buckets.Count) return;

            TcpSessionTimeSeriesBucket bucket = _Buckets[(int)index];
            long total = 0;
            foreach (KeyValuePair<TcpOutcomeEnum, long> outcome in outcomes)
            {
                long count = outcome.Value;
                if (count <= 0) continue;
                total += count;
                if (TcpCloseReasons.IsFailure(outcome.Key)) bucket.Failure += count;
                else bucket.Success += count;
                switch (outcome.Key)
                {
                    case TcpOutcomeEnum.Clean: bucket.Clean += count; break;
                    case TcpOutcomeEnum.DialFailure: bucket.DialFailure += count; break;
                    case TcpOutcomeEnum.ResetOrTimeout: bucket.ResetOrTimeout += count; break;
                    case TcpOutcomeEnum.Rejected: bucket.Rejected += count; break;
                    case TcpOutcomeEnum.Drained: bucket.Drained += count; break;
                }
            }
            if (total == 0) return;

            bucket.Total += total;
            bucket.BytesIn += Math.Max(0, bytesIn);
            bucket.BytesOut += Math.Max(0, bytesOut);
            _DurationSums[index] += Math.Max(0, durationSumMs);
            if (latencyCount > 0)
            {
                _LatencySums[index] += latencySumMs;
                _LatencyCounts[index] += latencyCount;
            }
        }

        /// <summary>
        /// Add one session's open interval (from its connect time to its close time, clipped to the window) to the
        /// peak and average open connections. Equivalent to the open-interval part of <see cref="Add(TcpSessionRecord?)"/>.
        /// A connect time after the close time is treated as the close time. Timestamps are normalized to UTC.
        /// </summary>
        /// <param name="connectedUtc">When the session was accepted.</param>
        /// <param name="closedUtc">When the session closed.</param>
        public void AddOpenInterval(DateTime connectedUtc, DateTime closedUtc)
        {
            DateTime closed = Utc(closedUtc);
            DateTime connected = Utc(connectedUtc);
            if (connected > closed) connected = closed;
            AddInterval(connected, closed);
        }

        /// <summary>
        /// Finish the aggregation: compute averages and peaks and return the ordered buckets.
        /// </summary>
        /// <returns>Buckets covering the window; empty buckets are zero-filled.</returns>
        public List<TcpSessionTimeSeriesBucket> Build()
        {
            long open = 0;
            long fullBuckets = 0;
            for (int i = 0; i < _Buckets.Count; i++)
            {
                TcpSessionTimeSeriesBucket bucket = _Buckets[i];
                long peak = 0;
                for (int s = 0; s < SlotsPerBucket; s++)
                {
                    open += _SlotDeltas[i * SlotsPerBucket + s];
                    if (open > peak) peak = open;
                }
                bucket.PeakActiveConnections = peak;

                fullBuckets += _FullBucketDeltas[i];
                double activeTicks = (double)fullBuckets * _IntervalTicks + _PartialTicks[i];
                bucket.AvgActiveConnections = Math.Round(activeTicks / _IntervalTicks, 2);

                bucket.AvgDurationMs = bucket.Total > 0 ? Math.Round(_DurationSums[i] / bucket.Total, 2) : 0;
                bucket.AvgConnectLatencyMs = _LatencyCounts[i] > 0 ? Math.Round(_LatencySums[i] / _LatencyCounts[i], 3) : 0;
            }

            return _Buckets;
        }

        #endregion

        #region Private-Methods

        private static DateTime Utc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            if (value.Kind == DateTimeKind.Unspecified) return DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return value;
        }

        // Count an open interval [from, to] in the slot deltas (peak) and in the active time per bucket (average). A
        // zero-length interval counts in the slot it falls in and adds no active time.
        private void AddInterval(DateTime from, DateTime to)
        {
            long windowStart = StartUtc.Ticks;
            long windowEnd = windowStart + _IntervalTicks * _Buckets.Count;
            long a = Math.Max(from.Ticks, windowStart);
            long b = Math.Min(to.Ticks, windowEnd);
            if (a > b || a >= windowEnd || b < windowStart) return;

            long lastTick = b > a ? b - 1 : a;
            long firstSlot = (a - windowStart) / _SlotTicks;
            long lastSlot = Math.Min((lastTick - windowStart) / _SlotTicks, (long)_Buckets.Count * SlotsPerBucket - 1);
            _SlotDeltas[firstSlot] += 1;
            _SlotDeltas[lastSlot + 1] -= 1;

            if (b <= a) return;
            long firstBucket = (a - windowStart) / _IntervalTicks;
            long lastBucket = (lastTick - windowStart) / _IntervalTicks;
            if (firstBucket == lastBucket)
            {
                _PartialTicks[firstBucket] += b - a;
                return;
            }

            _PartialTicks[firstBucket] += windowStart + (firstBucket + 1) * _IntervalTicks - a;
            _PartialTicks[lastBucket] += b - (windowStart + lastBucket * _IntervalTicks);
            if (lastBucket - firstBucket > 1)
            {
                _FullBucketDeltas[firstBucket + 1] += 1;
                _FullBucketDeltas[lastBucket] -= 1;
            }
        }

        #endregion
    }
}
