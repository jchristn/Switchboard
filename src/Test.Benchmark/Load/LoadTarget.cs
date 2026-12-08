namespace Test.Benchmark.Load
{
    /// <summary>
    /// One URL in a load mix, with what a correct response looks like.
    /// </summary>
    public class LoadTarget
    {
        /// <summary>
        /// Absolute URL. Never null.
        /// </summary>
        public string Url { get; set; } = "";

        /// <summary>
        /// Group that must answer. Never null.
        /// </summary>
        public string ExpectedGroup { get; set; } = "";

        /// <summary>
        /// Body length a correct response has.
        /// </summary>
        public long ExpectedBytes { get; set; } = 0;
    }
}
