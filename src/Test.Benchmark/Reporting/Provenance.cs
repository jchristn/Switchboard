namespace Test.Benchmark.Reporting
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What produced a report: code, machine, data, and every option (BENCHMARKING.md, Reports and Provenance).
    /// </summary>
    public class Provenance
    {
        /// <summary>
        /// Start time, UTC.
        /// </summary>
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Base URL of the first Switchboard listener, or <c>(direct only)</c>. Never null.
        /// </summary>
        public string SutUrl { get; set; } = "";

        /// <summary>
        /// Product commit, with <c>-dirty</c> when the working tree has any change, including untracked files. Never null.
        /// </summary>
        public string ProductCommit { get; set; } = "unknown";

        /// <summary>
        /// Paths reported by <c>git status --porcelain</c> (at most 20), so a reader can see what made the tree dirty. Never null.
        /// </summary>
        public List<string> DirtyPaths { get; set; } = new List<string>();

        /// <summary>
        /// SHA-256 of the Switchboard.Server.dll that ran, which identifies the build even when the tree is dirty. Never null.
        /// </summary>
        public string ServerAssemblySha256 { get; set; } = "";

        /// <summary>
        /// SHA-256 of the Switchboard.Core.dll next to the server assembly. Never null.
        /// </summary>
        public string CoreAssemblySha256 { get; set; } = "";

        /// <summary>
        /// Server assembly path relative to the repository root. Never null.
        /// </summary>
        public string ServerAssembly { get; set; } = "";

        /// <summary>
        /// The hook arm the server ran with (<c>--hooks</c>): <c>off</c> for <c>Switchboard.Server</c>, otherwise the
        /// benchmark host's arm. Empty in reports written before 7.1.0. Never null.
        /// </summary>
        public string Hooks { get; set; } = "";

        /// <summary>
        /// Harness version. Never null.
        /// </summary>
        public string HarnessVersion { get; set; } = "";

        /// <summary>
        /// Harness commit, recorded separately from the product commit (the same repository today). Never null.
        /// </summary>
        public string HarnessCommit { get; set; } = "unknown";

        /// <summary>
        /// Machine name, or <c>(scrubbed)</c> in committed baselines. Never null.
        /// </summary>
        public string MachineName { get; set; } = "";

        /// <summary>
        /// Stable machine fingerprint (truncated SHA-256 of the machine name, CPU, and core count), kept in scrubbed
        /// reports so latency comparisons can check that both runs came from the same machine. Never null.
        /// </summary>
        public string MachineId { get; set; } = "";

        /// <summary>
        /// Operating system description. Never null.
        /// </summary>
        public string OperatingSystem { get; set; } = "";

        /// <summary>
        /// CPU model. Never null.
        /// </summary>
        public string Cpu { get; set; } = "";

        /// <summary>
        /// Logical processors.
        /// </summary>
        public int CoreCount { get; set; } = 0;

        /// <summary>
        /// Physical memory visible to the runtime, bytes.
        /// </summary>
        public long MemoryBytes { get; set; } = 0;

        /// <summary>
        /// .NET runtime description. Never null.
        /// </summary>
        public string Runtime { get; set; } = "";

        /// <summary>
        /// Dataset (topology) name. Never null.
        /// </summary>
        public string Dataset { get; set; } = "";

        /// <summary>
        /// SHA-256 of the topology. Never null.
        /// </summary>
        public string DatasetSha256 { get; set; } = "";

        /// <summary>
        /// HTTP client settings. Never null.
        /// </summary>
        public string HttpClient { get; set; } = "";

        /// <summary>
        /// The complete command line. Never null.
        /// </summary>
        public string CommandLine { get; set; } = "";

        /// <summary>
        /// Every option value the run used, including defaults. Never null.
        /// </summary>
        public SortedDictionary<string, string> Options { get; set; } = new SortedDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Anything else the machine was doing that could affect numbers, as given by <c>--environment-note</c>. Never null.
        /// </summary>
        public string EnvironmentNote { get; set; } = "";
    }
}
