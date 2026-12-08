namespace Test.Benchmark.Diagnostics
{
    using System;

    /// <summary>
    /// One health check result as Switchboard recorded it (an entry of <c>History</c> in
    /// <c>GET /_sb/v1.0/origins/health</c>), matched to the stub arrival it most likely belongs to.
    /// </summary>
    public class GatewayHealthCheck
    {
        /// <summary>
        /// Origin identifier. Never null.
        /// </summary>
        public string OriginId { get; set; } = "";

        /// <summary>
        /// When Switchboard recorded the result (UTC): after the probe completed or timed out.
        /// </summary>
        public DateTime AtUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// True when the check passed.
        /// </summary>
        public bool Success { get; set; } = false;

        /// <summary>
        /// The stub arrival matched to this check (the latest one at most 1.5 s before it that no earlier check took), or null when the
        /// probe never reached the stub in that window.
        /// </summary>
        public DateTime? ArrivalUtc { get; set; } = null;

        /// <summary>
        /// Milliseconds from the stub arrival to Switchboard recording the result (the stub's handling, the response's
        /// way back, and the gateway's continuation), or null when unmatched.
        /// </summary>
        public double? ArrivalToRecordedMs { get; set; } = null;
    }
}
