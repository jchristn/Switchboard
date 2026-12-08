namespace Test.Benchmark.Probes
{
    /// <summary>
    /// The result of one probe execution in one arm.
    /// </summary>
    public class ProbeOutcome
    {
        /// <summary>
        /// Probe identifier. Never null.
        /// </summary>
        public string ProbeId { get; set; } = "";

        /// <summary>
        /// Probe type. Never null.
        /// </summary>
        public string Type { get; set; } = "";

        /// <summary>
        /// Probe category (listener). Never null.
        /// </summary>
        public string Category { get; set; } = "";

        /// <summary>
        /// Arm name (<c>switchboard</c> or <c>direct</c>). Never null.
        /// </summary>
        public string Arm { get; set; } = "";

        /// <summary>
        /// Repeat index, starting at 0.
        /// </summary>
        public int Repeat { get; set; } = 0;

        /// <summary>
        /// HTTP status received, or 0 on a transport error.
        /// </summary>
        public int Status { get; set; } = 0;

        /// <summary>
        /// Stub origin that answered, or null when none did.
        /// </summary>
        public string? StubId { get; set; } = null;

        /// <summary>
        /// True when the right group answered (or, for a negative probe, when no stub was reached).
        /// </summary>
        public bool RouteCorrect { get; set; } = false;

        /// <summary>
        /// True when the probe carries a payload check.
        /// </summary>
        public bool IntegrityChecked { get; set; } = false;

        /// <summary>
        /// True when the payload check passed (also true when there was no payload to check).
        /// </summary>
        public bool IntegrityCorrect { get; set; } = false;

        /// <summary>
        /// True when the probe passed every check.
        /// </summary>
        public bool Passed { get; set; } = false;

        /// <summary>
        /// Bytes of response body received.
        /// </summary>
        public long BytesReceived { get; set; } = 0;

        /// <summary>
        /// Milliseconds from send to the last body byte.
        /// </summary>
        public double LatencyMs { get; set; } = 0;

        /// <summary>
        /// Why the probe failed, or null.
        /// </summary>
        public string? Error { get; set; } = null;
    }
}
