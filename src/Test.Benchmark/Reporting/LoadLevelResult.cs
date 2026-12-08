namespace Test.Benchmark.Reporting
{
    using System;
    using System.Collections.Generic;
    using Test.Benchmark.Diagnostics;
    using Test.Benchmark.Metrics;

    /// <summary>
    /// One load level: an arm, a loop mode, and a concurrency (closed loop) or arrival rate (open loop).
    /// </summary>
    public class LoadLevelResult
    {
        /// <summary>
        /// Arm name. Never null.
        /// </summary>
        public string Arm { get; set; } = "";

        /// <summary>
        /// <c>closed</c> or <c>open</c>. Never null.
        /// </summary>
        public string Mode { get; set; } = "";

        /// <summary>
        /// Concurrency (closed) or requests per second offered (open).
        /// </summary>
        public int Level { get; set; } = 0;

        /// <summary>
        /// Stable key for pairing levels across reports: <c>{arm}/{mode}/{level}</c>. Never null.
        /// </summary>
        public string Key
        {
            get { return Arm + "/" + Mode + "/" + Level; }
        }

        /// <summary>
        /// Latency and throughput. Latency is measured from the actual send in closed loop and from the scheduled send
        /// in open loop. Never null.
        /// </summary>
        public LatencySummary Summary { get; set; } = new LatencySummary();

        /// <summary>
        /// Failures by kind. Never null.
        /// </summary>
        public SortedDictionary<string, long> Errors { get; set; } = new SortedDictionary<string, long>(StringComparer.Ordinal);

        /// <summary>
        /// Server resident memory at the start of the measured window, bytes (0 for the direct arm).
        /// </summary>
        public long ServerMemoryStartBytes { get; set; } = 0;

        /// <summary>
        /// Peak server resident memory during warmup and the measured window, bytes (0 for the direct arm).
        /// </summary>
        public long ServerMemoryPeakBytes { get; set; } = 0;

        /// <summary>
        /// For a level with errors (and <c>--diagnostics</c> on): the seconds around the failure, from 10 s before the
        /// first error to 5 s after the last, at most 60. Empty otherwise. Never null.
        /// </summary>
        public List<TimelineSecond> Timeline { get; set; } = new List<TimelineSecond>();

        /// <summary>
        /// For a level with errors: which side the timeline points at (<see cref="StallIndicators"/>). Empty otherwise.
        /// Never null.
        /// </summary>
        public List<string> Indicators { get; set; } = new List<string>();

        /// <summary>
        /// For a level with errors: the evidence folder, relative to the repository root, or null.
        /// </summary>
        public string? EvidenceDirectory { get; set; } = null;
    }
}
