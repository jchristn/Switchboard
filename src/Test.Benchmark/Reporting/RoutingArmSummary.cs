namespace Test.Benchmark.Reporting
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Routing and integrity results for one arm.
    /// </summary>
    public class RoutingArmSummary
    {
        /// <summary>
        /// Arm name. Never null.
        /// </summary>
        public string Arm { get; set; } = "";

        /// <summary>
        /// Probe executions (probes times repeats).
        /// </summary>
        public int Executions { get; set; } = 0;

        /// <summary>
        /// Executions that passed every check.
        /// </summary>
        public int Passed { get; set; } = 0;

        /// <summary>
        /// Correct-route rate over every execution (negative probes included): errors count as wrong routes.
        /// </summary>
        public double CorrectRouteRate { get; set; } = 0;

        /// <summary>
        /// Executions with a payload check.
        /// </summary>
        public int IntegrityChecked { get; set; } = 0;

        /// <summary>
        /// Payload integrity rate over executions with a payload check: errors count as failures.
        /// </summary>
        public double IntegrityRate { get; set; } = 0;

        /// <summary>
        /// Origins that answered at least one probe, out of <see cref="OriginsExpected"/>.
        /// </summary>
        public int OriginsSeen { get; set; } = 0;

        /// <summary>
        /// Origins in the topology.
        /// </summary>
        public int OriginsExpected { get; set; } = 0;

        /// <summary>
        /// Pass rate per probe type. Never null.
        /// </summary>
        public SortedDictionary<string, RateTally> ByType { get; set; } = new SortedDictionary<string, RateTally>(StringComparer.Ordinal);

        /// <summary>
        /// Pass rate per category (listener). Never null.
        /// </summary>
        public SortedDictionary<string, RateTally> ByCategory { get; set; } = new SortedDictionary<string, RateTally>(StringComparer.Ordinal);
    }
}
