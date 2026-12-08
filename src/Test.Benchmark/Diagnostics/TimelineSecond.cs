namespace Test.Benchmark.Diagnostics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One second of a load level, from four vantage points: the load client, the gateway (polled over its liveness
    /// route and management API), the stub origins (including the gateway's health checks as they arrived), and the
    /// harness process itself. Null means not measured in that second. Not thread safe; <see cref="LevelMonitor"/>
    /// updates it under its lock.
    /// </summary>
    public class TimelineSecond
    {
        #region Public-Members

        /// <summary>
        /// Start of the second (UTC).
        /// </summary>
        public DateTime Utc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// <c>warmup</c> or <c>measured</c>. Never null.
        /// </summary>
        public string Phase { get; set; } = "warmup";

        /// <summary>
        /// Client: sends scheduled (open loop only, including those dropped at the in-flight cap; 0 in closed loop).
        /// </summary>
        public long Sent { get; set; } = 0;

        /// <summary>
        /// Client: operations that completed successfully.
        /// </summary>
        public long Ok { get; set; } = 0;

        /// <summary>
        /// Client: operations that failed.
        /// </summary>
        public long Failed { get; set; } = 0;

        /// <summary>
        /// Client: failures by kind. Never null.
        /// </summary>
        public SortedDictionary<string, long> Errors { get; set; } = new SortedDictionary<string, long>(StringComparer.Ordinal);

        /// <summary>
        /// Client: operations in flight at the end of the second (open loop only).
        /// </summary>
        public long? InFlight { get; set; } = null;

        /// <summary>
        /// Client: slowest successful operation completed in the second, milliseconds.
        /// </summary>
        public double ClientMaxMs { get; set; } = 0;

        /// <summary>
        /// Gateway: liveness probes (<c>GET /_sb/health</c> on the first HTTP listener) started in the second.
        /// </summary>
        public int LivenessProbes { get; set; } = 0;

        /// <summary>
        /// Gateway: liveness probes that failed or timed out.
        /// </summary>
        public int LivenessFailed { get; set; } = 0;

        /// <summary>
        /// Gateway: slowest liveness probe, milliseconds.
        /// </summary>
        public double? LivenessMaxMs { get; set; } = null;

        /// <summary>
        /// Gateway: <c>ActiveRequests</c> from <c>GET /_sb/v1.0/analytics/live</c> (HTTP requests in flight plus open TCP
        /// connections).
        /// </summary>
        public long? GatewayActiveRequests { get; set; } = null;

        /// <summary>
        /// Gateway: <c>OpenConnections</c> from <c>GET /_sb/v1.0/analytics/live</c>.
        /// </summary>
        public long? GatewayOpenConnections { get; set; } = null;

        /// <summary>
        /// Gateway: milliseconds the <c>analytics/live</c> call took.
        /// </summary>
        public double? ManagementMs { get; set; } = null;

        /// <summary>
        /// Gateway: HTTP origins reported unhealthy by <c>GET /_sb/v1.0/origins/health</c>.
        /// </summary>
        public int? UnhealthyOrigins { get; set; } = null;

        /// <summary>
        /// Gateway: health checks of HTTP origins recorded as passed in the second.
        /// </summary>
        public int GatewayChecksOk { get; set; } = 0;

        /// <summary>
        /// Gateway: health checks of HTTP origins recorded as failed in the second.
        /// </summary>
        public int GatewayChecksFailed { get; set; } = 0;

        /// <summary>
        /// Gateway: failed checks with no stub arrival in the 1.5 s before them (the probe never reached the stub).
        /// </summary>
        public int ChecksFailedWithoutArrival { get; set; } = 0;

        /// <summary>
        /// Health probe latency: the largest milliseconds from a stub arrival to the gateway recording that check, over
        /// the checks recorded in the second.
        /// </summary>
        public double? MaxArrivalToRecordedMs { get; set; } = null;

        /// <summary>
        /// Stubs: HTTP origins that received at least one health check in the second.
        /// </summary>
        public int ProbedOrigins { get; set; } = 0;

        /// <summary>
        /// Stubs: HTTP origins in the topology.
        /// </summary>
        public int TotalOrigins { get; set; } = 0;

        /// <summary>
        /// Stubs: longest time without a health check on any origin, milliseconds, as of each arrival and of the end of the
        /// second. About 1,000 while the gateway checks every second.
        /// </summary>
        public double? MaxProbeGapMs { get; set; } = null;

        /// <summary>
        /// Stubs: requests served (all origins, health checks included).
        /// </summary>
        public long StubRequests { get; set; } = 0;

        /// <summary>
        /// Stubs: slowest handler, milliseconds.
        /// </summary>
        public double StubMaxHandleMs { get; set; } = 0;

        /// <summary>
        /// Harness: garbage collection pause time in the second, milliseconds (<c>GC.GetTotalPauseDuration</c> delta).
        /// </summary>
        public double? HarnessGcPauseMs { get; set; } = null;

        /// <summary>
        /// Harness: generation 2 collections in the second.
        /// </summary>
        public int? HarnessGen2 { get; set; } = null;

        /// <summary>
        /// Harness: largest thread pool queue length seen (sampled every 100 ms).
        /// </summary>
        public long? ThreadPoolQueueMax { get; set; } = null;

        /// <summary>
        /// Harness: thread pool threads.
        /// </summary>
        public int? ThreadPoolThreads { get; set; } = null;

        /// <summary>
        /// Harness: how late the 100 ms monitor tick ran at worst, milliseconds. A stalled harness shows here.
        /// </summary>
        public double? TickLagMaxMs { get; set; } = null;

        /// <summary>
        /// Harness: process CPU in the second, percent of one core.
        /// </summary>
        public double? HarnessCpuPercent { get; set; } = null;

        /// <summary>
        /// Server: Switchboard process CPU in the second, percent of one core.
        /// </summary>
        public double? ServerCpuPercent { get; set; } = null;

        /// <summary>
        /// Server: Switchboard process threads.
        /// </summary>
        public int? ServerThreads { get; set; } = null;

        #endregion
    }
}
