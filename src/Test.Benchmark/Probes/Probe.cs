namespace Test.Benchmark.Probes
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// One measured operation with a known correct outcome.
    /// </summary>
    public class Probe
    {
        /// <summary>
        /// Stable identifier, unique in the probe set. Never null.
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// What makes the probe hard, for breakdowns (for example <c>upload-large-chunked</c>). Never null.
        /// </summary>
        public string Type { get; set; } = "";

        /// <summary>
        /// Domain area: the listener the probe is sent to. Never null.
        /// </summary>
        public string Category { get; set; } = "";

        /// <summary>
        /// What the probe does.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter<ProbeKindEnum>))]
        public ProbeKindEnum Kind { get; set; } = ProbeKindEnum.Route;

        /// <summary>
        /// Listener the probe is sent to. Never null.
        /// </summary>
        public string ListenerId { get; set; } = "";

        /// <summary>
        /// First path segment. Never null.
        /// </summary>
        public string Prefix { get; set; } = "";

        /// <summary>
        /// Group that must answer, or null for a negative probe.
        /// </summary>
        public string? ExpectedGroup { get; set; } = null;

        /// <summary>
        /// True for a negative probe: the correct outcome is that no origin is reached.
        /// </summary>
        public bool Negative { get; set; } = false;

        /// <summary>
        /// Payload size in bytes (download, upload, echo).
        /// </summary>
        public long Size { get; set; } = 0;

        /// <summary>
        /// True to send or request the payload without a Content-Length (chunked).
        /// </summary>
        public bool Chunked { get; set; } = false;

        /// <summary>
        /// Payload seed, derived from the identifier with FNV-1a.
        /// </summary>
        public ulong Seed { get; set; } = 0;
    }
}
