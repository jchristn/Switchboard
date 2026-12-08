namespace Test.Benchmark.Load
{
    /// <summary>
    /// One completed request in a failover run.
    /// </summary>
    public class TimelineEntry
    {
        /// <summary>
        /// Completion time, milliseconds since the run started.
        /// </summary>
        public double AtMs { get; set; } = 0;

        /// <summary>
        /// Latency in milliseconds.
        /// </summary>
        public double LatencyMs { get; set; } = 0;

        /// <summary>
        /// Null on success, else the failure kind.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// Stub that answered, or null.
        /// </summary>
        public string? StubId { get; set; } = null;

        /// <summary>
        /// Exception message for transport and IO failures, or null.
        /// </summary>
        public string? Detail { get; set; } = null;
    }
}
