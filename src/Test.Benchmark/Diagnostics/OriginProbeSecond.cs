namespace Test.Benchmark.Diagnostics
{
    using System;

    /// <summary>
    /// Health check probes of one HTTP origin in one second: what the stub saw arrive and what the gateway recorded.
    /// </summary>
    public class OriginProbeSecond
    {
        /// <summary>
        /// Origin identifier. Never null.
        /// </summary>
        public string OriginId { get; set; } = "";

        /// <summary>
        /// Start of the second (UTC).
        /// </summary>
        public DateTime Utc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Health checks that arrived at the stub.
        /// </summary>
        public int Arrivals { get; set; } = 0;

        /// <summary>
        /// Longest time without a health check, milliseconds, as of each arrival and of the end of the second; null
        /// before the first arrival.
        /// </summary>
        public double? MaxGapMs { get; set; } = null;

        /// <summary>
        /// Slowest health check handler at the stub, milliseconds.
        /// </summary>
        public double MaxHandleMs { get; set; } = 0;

        /// <summary>
        /// Checks the gateway recorded as passed.
        /// </summary>
        public int GatewayOk { get; set; } = 0;

        /// <summary>
        /// Checks the gateway recorded as failed.
        /// </summary>
        public int GatewayFailed { get; set; } = 0;

        /// <summary>
        /// Failed checks with no stub arrival in the 1.5 s before them.
        /// </summary>
        public int FailedWithoutArrival { get; set; } = 0;

        /// <summary>
        /// Largest milliseconds from a stub arrival to the gateway recording its check.
        /// </summary>
        public double? MaxArrivalToRecordedMs { get; set; } = null;

        /// <summary>
        /// Requests the stub served (all kinds).
        /// </summary>
        public long Requests { get; set; } = 0;

        /// <summary>
        /// Slowest handler at the stub (all kinds), milliseconds.
        /// </summary>
        public double MaxRequestHandleMs { get; set; } = 0;
    }
}
