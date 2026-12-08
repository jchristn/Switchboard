namespace Test.Benchmark.Load
{
    /// <summary>
    /// The outcome of one load request.
    /// </summary>
    public class LoadResponse
    {
        /// <summary>
        /// Null on success, else the failure kind (<c>status-502</c>, <c>misroute</c>, <c>short-body</c>, <c>transport</c>,
        /// <c>io</c>, <c>timeout</c>).
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// Stub origin that answered, or null.
        /// </summary>
        public string? StubId { get; set; } = null;

        /// <summary>
        /// Exception message for transport and IO failures, or null.
        /// </summary>
        public string? Detail { get; set; } = null;
    }
}
