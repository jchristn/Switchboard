namespace Test.Benchmark.Reporting
{
    /// <summary>
    /// One compared metric.
    /// </summary>
    public class ComparisonRow
    {
        /// <summary>
        /// What is compared (probe, level, arm, or scenario key). Never null.
        /// </summary>
        public string Key { get; set; } = "";

        /// <summary>
        /// Metric name. Never null.
        /// </summary>
        public string Metric { get; set; } = "";

        /// <summary>
        /// Baseline value. Never null.
        /// </summary>
        public string Baseline { get; set; } = "";

        /// <summary>
        /// Candidate value. Never null.
        /// </summary>
        public string Candidate { get; set; } = "";

        /// <summary>
        /// Relative or absolute change, formatted. Never null.
        /// </summary>
        public string Delta { get; set; } = "";

        /// <summary>
        /// True when this row is a regression.
        /// </summary>
        public bool Regression { get; set; } = false;

        /// <summary>
        /// Why the row is or is not gated. Never null.
        /// </summary>
        public string Note { get; set; } = "";
    }
}
