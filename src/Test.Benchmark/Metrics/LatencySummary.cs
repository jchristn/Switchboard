namespace Test.Benchmark.Metrics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Latency and throughput for one measured window. Percentiles use the nearest-rank method over successful
    /// operations only; errors are counted separately and never enter throughput.
    /// </summary>
    public class LatencySummary
    {
        #region Public-Members

        /// <summary>
        /// Successful operations.
        /// </summary>
        public long Succeeded { get; set; } = 0;

        /// <summary>
        /// Failed operations (errors, wrong status, wrong route, bad payload, open-loop sends dropped at the outstanding cap).
        /// </summary>
        public long Failed { get; set; } = 0;

        /// <summary>
        /// Measured seconds: from the start of the window to the end of the drain.
        /// </summary>
        public double DurationSeconds { get; set; } = 0;

        /// <summary>
        /// Successful operations per second over <see cref="DurationSeconds"/>.
        /// </summary>
        public double PerSecond { get; set; } = 0;

        /// <summary>
        /// Error rate: failed divided by all operations.
        /// </summary>
        public double ErrorRate { get; set; } = 0;

        /// <summary>
        /// Mean latency in milliseconds.
        /// </summary>
        public double MeanMs { get; set; } = 0;

        /// <summary>
        /// Median latency in milliseconds.
        /// </summary>
        public double P50Ms { get; set; } = 0;

        /// <summary>
        /// 90th percentile latency in milliseconds.
        /// </summary>
        public double P90Ms { get; set; } = 0;

        /// <summary>
        /// 95th percentile latency in milliseconds.
        /// </summary>
        public double P95Ms { get; set; } = 0;

        /// <summary>
        /// 99th percentile latency in milliseconds.
        /// </summary>
        public double P99Ms { get; set; } = 0;

        /// <summary>
        /// Maximum latency in milliseconds.
        /// </summary>
        public double MaxMs { get; set; } = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Summarize samples.
        /// </summary>
        /// <param name="samplesMs">Latencies of successful operations, in milliseconds. Sorted in place.</param>
        /// <param name="failed">Failed operations.</param>
        /// <param name="durationSeconds">Measured seconds.</param>
        /// <returns>Summary. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="samplesMs"/> is null.</exception>
        public static LatencySummary From(List<double> samplesMs, long failed, double durationSeconds)
        {
            if (samplesMs == null) throw new ArgumentNullException(nameof(samplesMs));
            samplesMs.Sort();
            LatencySummary s = new LatencySummary();
            s.Succeeded = samplesMs.Count;
            s.Failed = failed;
            s.DurationSeconds = durationSeconds;
            s.PerSecond = durationSeconds > 0 ? samplesMs.Count / durationSeconds : 0;
            long total = samplesMs.Count + failed;
            s.ErrorRate = total > 0 ? (double)failed / total : 0;
            if (samplesMs.Count == 0) return s;

            double sum = 0;
            foreach (double v in samplesMs) sum += v;
            s.MeanMs = sum / samplesMs.Count;
            s.P50Ms = Percentile(samplesMs, 50);
            s.P90Ms = Percentile(samplesMs, 90);
            s.P95Ms = Percentile(samplesMs, 95);
            s.P99Ms = Percentile(samplesMs, 99);
            s.MaxMs = samplesMs[samplesMs.Count - 1];
            return s;
        }

        /// <summary>
        /// Nearest-rank percentile of sorted samples.
        /// </summary>
        /// <param name="sorted">Samples in ascending order. Must not be empty.</param>
        /// <param name="percentile">Percentile, 0 to 100.</param>
        /// <returns>Value.</returns>
        public static double Percentile(List<double> sorted, double percentile)
        {
            int rank = (int)Math.Ceiling(percentile / 100.0 * sorted.Count);
            if (rank < 1) rank = 1;
            if (rank > sorted.Count) rank = sorted.Count;
            return sorted[rank - 1];
        }

        #endregion
    }
}
