namespace Test.Benchmark.Diagnostics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Everything recorded about one load level, written as <c>timeline.json</c> into the evidence folder of a level that
    /// had errors.
    /// </summary>
    public class LevelEvidence
    {
        /// <summary>
        /// Level key, <c>{arm}/{mode}/{level}</c>. Never null.
        /// </summary>
        public string Key { get; set; } = "";

        /// <summary>
        /// When monitoring started, at the start of the warmup (UTC).
        /// </summary>
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the measured window started (UTC), or null when there was no warmup mark.
        /// </summary>
        public DateTime? MeasuredUtc { get; set; } = null;

        /// <summary>
        /// When monitoring stopped (UTC).
        /// </summary>
        public DateTime EndedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Start of the first second with a client error (UTC), or null.
        /// </summary>
        public DateTime? FirstErrorUtc { get; set; } = null;

        /// <summary>
        /// Start of the last second with a client error (UTC), or null.
        /// </summary>
        public DateTime? LastErrorUtc { get; set; } = null;

        /// <summary>
        /// Health check interval and timeout of the bench origins, milliseconds.
        /// </summary>
        public int HealthCheckIntervalMs { get; set; } = 1000;

        /// <summary>
        /// What the timeline points at, in plain words (<see cref="StallIndicators"/>). Never null.
        /// </summary>
        public List<string> Indicators { get; set; } = new List<string>();

        /// <summary>
        /// Every second of the level. Never null.
        /// </summary>
        public List<TimelineSecond> Seconds { get; set; } = new List<TimelineSecond>();

        /// <summary>
        /// Health check probes per origin per second. Never null.
        /// </summary>
        public List<OriginProbeSecond> Origins { get; set; } = new List<OriginProbeSecond>();

        /// <summary>
        /// Every health check arrival at the stubs. Never null.
        /// </summary>
        public List<HealthArrival> HealthArrivals { get; set; } = new List<HealthArrival>();

        /// <summary>
        /// Every health check result the gateway recorded for HTTP origins, matched to arrivals. Never null.
        /// </summary>
        public List<GatewayHealthCheck> GatewayChecks { get; set; } = new List<GatewayHealthCheck>();

        /// <summary>
        /// Problems while collecting (a poll that failed to parse, a file that could not be copied). Never null.
        /// </summary>
        public List<string> CollectionNotes { get; set; } = new List<string>();
    }
}
