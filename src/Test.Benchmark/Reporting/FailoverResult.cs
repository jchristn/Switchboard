namespace Test.Benchmark.Reporting
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One failover scenario: steady load on a route, one origin stopped mid-run, then restarted.
    /// </summary>
    public class FailoverResult
    {
        /// <summary>
        /// Scenario name (<c>retry</c> or <c>noretry</c>). Never null.
        /// </summary>
        public string Scenario { get; set; } = "";

        /// <summary>
        /// Endpoint <c>MaxRetries</c> on the route.
        /// </summary>
        public int MaxRetries { get; set; } = 0;

        /// <summary>
        /// Closed-loop workers.
        /// </summary>
        public int Concurrency { get; set; } = 0;

        /// <summary>
        /// Origin that was stopped. Never null.
        /// </summary>
        public string StoppedOrigin { get; set; } = "";

        /// <summary>
        /// Requests completed before the stop.
        /// </summary>
        public long RequestsBeforeStop { get; set; } = 0;

        /// <summary>
        /// Requests completed between the stop and the restart.
        /// </summary>
        public long RequestsWhileStopped { get; set; } = 0;

        /// <summary>
        /// Failed requests between the stop and the restart.
        /// </summary>
        public long ErrorsWhileStopped { get; set; } = 0;

        /// <summary>
        /// Milliseconds from the stop to the last client-visible error: the failover time as a client sees it.
        /// 0 when no request failed.
        /// </summary>
        public double FailoverMs { get; set; } = 0;

        /// <summary>
        /// Responses served by the stopped origin after the stop (should be 0).
        /// </summary>
        public long ServedByStoppedOrigin { get; set; } = 0;

        /// <summary>
        /// p99 latency before the stop, milliseconds.
        /// </summary>
        public double SteadyP99Ms { get; set; } = 0;

        /// <summary>
        /// p99 latency of successful requests while the origin was stopped, milliseconds.
        /// </summary>
        public double StoppedP99Ms { get; set; } = 0;

        /// <summary>
        /// Maximum latency while the origin was stopped, milliseconds.
        /// </summary>
        public double StoppedMaxMs { get; set; } = 0;

        /// <summary>
        /// Milliseconds from the restart to the first response from the restarted origin; -1 when it never returned
        /// within the recovery window.
        /// </summary>
        public double RecoveryMs { get; set; } = -1;

        /// <summary>
        /// When each error while stopped happened, milliseconds after the stop, with its kind (first 500). Never null.
        /// </summary>
        public List<string> ErrorTimeline { get; set; } = new List<string>();

        /// <summary>
        /// Failures by kind while stopped. Never null.
        /// </summary>
        public SortedDictionary<string, long> Errors { get; set; } = new SortedDictionary<string, long>(StringComparer.Ordinal);
    }
}
