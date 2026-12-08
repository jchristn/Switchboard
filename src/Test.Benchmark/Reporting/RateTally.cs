namespace Test.Benchmark.Reporting
{
    /// <summary>
    /// Passed out of total, for one breakdown row.
    /// </summary>
    public class RateTally
    {
        /// <summary>
        /// Executions.
        /// </summary>
        public int Total { get; set; } = 0;

        /// <summary>
        /// Executions that passed.
        /// </summary>
        public int Passed { get; set; } = 0;

        /// <summary>
        /// Passed divided by total; 0 when there were none.
        /// </summary>
        public double Rate
        {
            get { return Total > 0 ? (double)Passed / Total : 0; }
        }
    }
}
