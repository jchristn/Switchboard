namespace Test.Benchmark.Metrics
{
    /// <summary>
    /// Receives every send and completion of a load window as it happens, so they can be counted per second
    /// (<see cref="Test.Benchmark.Diagnostics.LevelMonitor"/>). Implementations must be thread safe and cheap: they are
    /// called on the request path.
    /// </summary>
    public interface ITimelineSink
    {
        /// <summary>
        /// An operation was sent (open loop only).
        /// </summary>
        void OnSent();

        /// <summary>
        /// An operation succeeded.
        /// </summary>
        /// <param name="latencyMs">Latency in milliseconds.</param>
        void OnSuccess(double latencyMs);

        /// <summary>
        /// An operation failed.
        /// </summary>
        /// <param name="kind">Failure kind.</param>
        void OnFailure(string kind);
    }
}
