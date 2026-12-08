namespace Test.Benchmark.Reporting
{
    using System.Collections.Generic;
    using Test.Benchmark.Probes;

    /// <summary>
    /// A report. One class for every kind; the lists that do not apply to a kind stay empty.
    /// </summary>
    public class BenchReport
    {
        /// <summary>
        /// Report kind: <c>routing</c>, <c>load</c>, <c>connect</c>, <c>failover</c>, or <c>drain</c>. Never null.
        /// </summary>
        public string Kind { get; set; } = "";

        /// <summary>
        /// Dataset (topology) name. Never null.
        /// </summary>
        public string Dataset { get; set; } = "";

        /// <summary>
        /// Run label (<c>--label</c>), or empty. Never null.
        /// </summary>
        public string Label { get; set; } = "";

        /// <summary>
        /// Provenance. Never null.
        /// </summary>
        public Provenance Provenance { get; set; } = new Provenance();

        /// <summary>
        /// True when the stack did not come up fully; the results are not comparable.
        /// </summary>
        public bool Incomplete { get; set; } = false;

        /// <summary>
        /// Why the run is incomplete, or null.
        /// </summary>
        public string? IncompleteReason { get; set; } = null;

        /// <summary>
        /// True when every correctness check passed (routing) or no request failed (other kinds).
        /// </summary>
        public bool Passed { get; set; } = false;

        /// <summary>
        /// Milliseconds from starting the server to every listener answering readiness.
        /// </summary>
        public double ServerReadyMs { get; set; } = 0;

        /// <summary>
        /// Server resident memory after startup and warmup checks, before measurement, bytes.
        /// </summary>
        public long ServerIdleBytes { get; set; } = 0;

        /// <summary>
        /// Notes for the reader. Never null.
        /// </summary>
        public List<string> Notes { get; set; } = new List<string>();

        /// <summary>
        /// Routing summaries per arm. Never null.
        /// </summary>
        public List<RoutingArmSummary> Routing { get; set; } = new List<RoutingArmSummary>();

        /// <summary>
        /// Every probe outcome. Never null.
        /// </summary>
        public List<ProbeOutcome> Probes { get; set; } = new List<ProbeOutcome>();

        /// <summary>
        /// Load levels. Never null.
        /// </summary>
        public List<LoadLevelResult> Load { get; set; } = new List<LoadLevelResult>();

        /// <summary>
        /// Connection results per arm. Never null.
        /// </summary>
        public List<ConnectResult> Connect { get; set; } = new List<ConnectResult>();

        /// <summary>
        /// Failover scenarios. Never null.
        /// </summary>
        public List<FailoverResult> Failover { get; set; } = new List<FailoverResult>();

        /// <summary>
        /// Drain scenarios. Never null.
        /// </summary>
        public List<DrainResult> Drain { get; set; } = new List<DrainResult>();
    }
}
