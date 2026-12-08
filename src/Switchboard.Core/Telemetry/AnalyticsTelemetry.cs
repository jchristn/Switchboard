#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using Switchboard.Core.Analytics;

    /// <summary>
    /// Instruments about analytics itself (ANALYTICS.md, Analytics, Grafana, and OpenTelemetry): the recorder's series
    /// count and overflow, the stored bytes of the analytics tables, flushes and their duration, gauge sampler runs, and
    /// slow requests dropped. Uses the process-wide <see cref="SwitchboardTelemetry.Meter"/>. No instrument here has a
    /// per-request label; the only label is <c>outcome</c> (<c>success</c> or <c>failure</c>). Recording is best-effort
    /// and never throws. Thread-safe.
    /// </summary>
    public static class AnalyticsTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_analytics_flushes_total</c>,
        /// <c>switchboard_analytics_flush_duration_seconds</c>, and <c>switchboard_analytics_sampler_runs_total</c>.
        /// </summary>
        public static class Outcome
        {
            /// <summary>Every write succeeded.</summary>
            public const string Success = "success";
            /// <summary>A write failed; what it held is kept for the next one.</summary>
            public const string Failure = "failure";
        }

        #endregion

        #region Private-Members

        private static readonly Counter<long> _FlushesTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_analytics_flushes_total", "{flush}", "Analytics flushes (recorder to database), by outcome (success, failure).");
        private static readonly Histogram<double> _FlushDurationSeconds = SwitchboardTelemetry.Meter.CreateHistogram<double>(
            "switchboard_analytics_flush_duration_seconds", "s", "Duration of analytics flushes in seconds, by outcome (success, failure).");
        private static readonly Counter<long> _SamplerRunsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_analytics_sampler_runs_total", "{run}", "Analytics gauge sampler runs, by outcome of the sample write (success, failure).");

        private static AnalyticsFlushService? _Flush = null;

        #endregion

        #region Constructors-and-Factories

        static AnalyticsTelemetry()
        {
            SwitchboardTelemetry.Meter.CreateObservableGauge<long>(
                "switchboard_analytics_series", ObserveSeries, "{series}", "Series the analytics recorder holds (MaxSeries caps them).");
            SwitchboardTelemetry.Meter.CreateObservableCounter<long>(
                "switchboard_analytics_overflow_total", ObserveOverflow, "{series}", "Series, setup keys, and counter keys folded into (other) because Analytics.MaxSeries was reached, since start.");
            SwitchboardTelemetry.Meter.CreateObservableGauge<long>(
                "switchboard_analytics_stored_bytes", ObserveStoredBytes, "By", "Approximate bytes of the analytics tables and their indexes, measured at start and after each prune (every ten minutes); absent when the database cannot report it.");
            SwitchboardTelemetry.Meter.CreateObservableGauge<long>(
                "switchboard_analytics_recorder_bytes", ObserveRecorderBytes, "By", "Estimated heap bytes held by the analytics recorder's series stripes.");
            SwitchboardTelemetry.Meter.CreateObservableCounter<long>(
                "switchboard_analytics_slow_requests_dropped_total", ObserveSlowDropped, "{request}", "Slow requests not stored because Analytics.SlowRequestMaxPerMinute was reached or the ring was full, since start.");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set the flush service (and through it the recorder) reported by the observable instruments. Null reports
        /// nothing.
        /// </summary>
        /// <param name="flush">Flush service; may be null.</param>
        public static void SetSource(AnalyticsFlushService? flush)
        {
            _Flush = flush;
        }

        /// <summary>
        /// Stop reporting a flush service, when it is the one reported. Another one set since is left in place.
        /// </summary>
        /// <param name="flush">Flush service; null does nothing.</param>
        public static void ClearSource(AnalyticsFlushService? flush)
        {
            if (flush == null) return;
            System.Threading.Interlocked.CompareExchange(ref _Flush, null, flush);
        }

        /// <summary>
        /// Record one flush: the counter and the duration histogram.
        /// </summary>
        /// <param name="success">True when every write of the flush succeeded.</param>
        /// <param name="seconds">Duration in seconds.</param>
        public static void RecordFlush(bool success, double seconds)
        {
            try
            {
                KeyValuePair<string, object?> outcome = new KeyValuePair<string, object?>("outcome", success ? Outcome.Success : Outcome.Failure);
                _FlushesTotal.Add(1, outcome);
                _FlushDurationSeconds.Record(seconds, outcome);
            }
            catch (Exception)
            {
                // Instrumentation never affects analytics.
            }
        }

        /// <summary>
        /// Record one gauge sampler run.
        /// </summary>
        /// <param name="success">True when the sample write succeeded.</param>
        public static void RecordSamplerRun(bool success)
        {
            try
            {
                _SamplerRunsTotal.Add(1, new KeyValuePair<string, object?>("outcome", success ? Outcome.Success : Outcome.Failure));
            }
            catch (Exception)
            {
            }
        }

        #endregion

        #region Private-Methods

        private static IEnumerable<Measurement<long>> ObserveSeries()
        {
            AnalyticsFlushService? flush = _Flush;
            if (flush == null) yield break;
            yield return new Measurement<long>(flush.Recorder.SeriesCount);
        }

        private static IEnumerable<Measurement<long>> ObserveOverflow()
        {
            AnalyticsFlushService? flush = _Flush;
            if (flush == null) yield break;
            yield return new Measurement<long>(flush.Recorder.OverflowedSeries);
        }

        private static IEnumerable<Measurement<long>> ObserveStoredBytes()
        {
            AnalyticsFlushService? flush = _Flush;
            if (flush == null) yield break;
            long? bytes = flush.StoredBytes;
            if (bytes == null) yield break;
            yield return new Measurement<long>(bytes.Value);
        }

        private static IEnumerable<Measurement<long>> ObserveRecorderBytes()
        {
            AnalyticsFlushService? flush = _Flush;
            if (flush == null) yield break;
            yield return new Measurement<long>(flush.Recorder.EstimatedBytes);
        }

        private static IEnumerable<Measurement<long>> ObserveSlowDropped()
        {
            AnalyticsFlushService? flush = _Flush;
            if (flush == null) yield break;
            yield return new Measurement<long>(flush.Recorder.SlowRequests.Dropped);
        }

        #endregion
    }
}
