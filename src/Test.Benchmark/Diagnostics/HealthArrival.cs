namespace Test.Benchmark.Diagnostics
{
    using System;

    /// <summary>
    /// One health check request from Switchboard as a stub origin saw it.
    /// </summary>
    public class HealthArrival
    {
        /// <summary>
        /// Origin (stub) identifier. Never null.
        /// </summary>
        public string OriginId { get; set; } = "";

        /// <summary>
        /// When the stub's handler started (UTC).
        /// </summary>
        public DateTime AtUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Milliseconds the stub's handler took to answer.
        /// </summary>
        public double HandleMs { get; set; } = 0;
    }
}
