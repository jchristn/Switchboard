namespace Test.Benchmark.Load
{
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// What the connection scenarios do on a freshly opened connection. <see cref="HttpGetExchange"/> sends one HTTP/1.1
    /// request. A TCP echo exchange (write N seeded bytes, read them back, compare checksums) implements the same
    /// interface for the TCP proxy scenarios (V7_PLAN.md T3), so the connect runner measures connection setup, connections
    /// per second, and memory per held connection for TCP without other changes.
    /// </summary>
    public interface IConnectionExchange
    {
        /// <summary>
        /// Run the exchange on an open connection.
        /// </summary>
        /// <param name="stream">Connection stream.</param>
        /// <param name="keepOpen">True when the connection stays open afterwards (held-connection measurement).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Null on success, else the failure kind.</returns>
        Task<string?> ExchangeAsync(Stream stream, bool keepOpen, CancellationToken token);
    }
}
