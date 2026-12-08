namespace Test.Benchmark.Metrics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Collects latencies of successful operations and counts failures by kind. Thread safe.
    /// </summary>
    public class LatencyRecorder
    {
        #region Public-Members

        /// <summary>
        /// Also told about every send and completion, for a per-second timeline; null for none. Set before the window
        /// starts.
        /// </summary>
        public ITimelineSink? Timeline { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly List<double> _Samples = new List<double>();
        private readonly SortedDictionary<string, long> _Errors = new SortedDictionary<string, long>(StringComparer.Ordinal);
        private long _Failed = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a success.
        /// </summary>
        /// <param name="latencyMs">Latency in milliseconds.</param>
        public void Success(double latencyMs)
        {
            lock (_Lock)
            {
                _Samples.Add(latencyMs);
            }
            Timeline?.OnSuccess(latencyMs);
        }

        /// <summary>
        /// Record a send (open loop), for the timeline only.
        /// </summary>
        public void Sent()
        {
            Timeline?.OnSent();
        }

        /// <summary>
        /// Record a failure.
        /// </summary>
        /// <param name="kind">Failure kind, for example <c>status-502</c> or <c>misroute</c>.</param>
        public void Failure(string kind)
        {
            lock (_Lock)
            {
                _Failed++;
                _Errors.TryGetValue(kind, out long count);
                _Errors[kind] = count + 1;
            }
            Timeline?.OnFailure(kind);
        }

        /// <summary>
        /// Summarize everything recorded.
        /// </summary>
        /// <param name="durationSeconds">Measured seconds.</param>
        /// <returns>Summary. Never null.</returns>
        public LatencySummary Summarize(double durationSeconds)
        {
            lock (_Lock)
            {
                return LatencySummary.From(new List<double>(_Samples), _Failed, durationSeconds);
            }
        }

        /// <summary>
        /// Failure counts by kind.
        /// </summary>
        /// <returns>Copy of the counts. Never null.</returns>
        public SortedDictionary<string, long> ErrorsByKind()
        {
            lock (_Lock)
            {
                return new SortedDictionary<string, long>(_Errors, StringComparer.Ordinal);
            }
        }

        #endregion
    }
}
