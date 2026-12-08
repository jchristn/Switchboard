namespace Test.Benchmark.Reporting
{
    using System.Collections.Generic;

    /// <summary>
    /// The result of comparing two reports of the same kind.
    /// </summary>
    public class ComparisonResult
    {
        /// <summary>
        /// Report kind. Never null.
        /// </summary>
        public string Kind { get; set; } = "";

        /// <summary>
        /// Baseline report path, relative to the repository root. Never null.
        /// </summary>
        public string Baseline { get; set; } = "";

        /// <summary>
        /// Candidate report path, relative to the repository root. Never null.
        /// </summary>
        public string Candidate { get; set; } = "";

        /// <summary>
        /// True when both reports came from the same machine (same machine fingerprint).
        /// </summary>
        public bool SameMachine { get; set; } = false;

        /// <summary>
        /// True when latency and throughput were gated (a latency tolerance was given and the machines match).
        /// </summary>
        public bool LatencyGated { get; set; } = false;

        /// <summary>
        /// Latency tolerance used (0.2 is 20%), or 0 when latency was not gated.
        /// </summary>
        public double LatencyTolerance { get; set; } = 0;

        /// <summary>
        /// Items in the baseline missing from the candidate.
        /// </summary>
        public int MissingInCandidate { get; set; } = 0;

        /// <summary>
        /// Items in the candidate missing from the baseline.
        /// </summary>
        public int MissingInBaseline { get; set; } = 0;

        /// <summary>
        /// True when any row regressed, or the item sets differ without <c>--allow-partial</c>.
        /// </summary>
        public bool Regression { get; set; } = false;

        /// <summary>
        /// Rows. Never null.
        /// </summary>
        public List<ComparisonRow> Rows { get; set; } = new List<ComparisonRow>();

        /// <summary>
        /// Notes. Never null.
        /// </summary>
        public List<string> Notes { get; set; } = new List<string>();
    }
}
