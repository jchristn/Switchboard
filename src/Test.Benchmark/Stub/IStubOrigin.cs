namespace Test.Benchmark.Stub
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A stub origin the harness hosts in-process. Implemented by <see cref="HttpStubOrigin"/>; a TCP echo stub for the
    /// TCP scenarios (V7_PLAN.md T3) implements the same interface, so <see cref="StubFarm"/> and the failover runner
    /// can start, stop, and restart it without change.
    /// </summary>
    public interface IStubOrigin : IAsyncDisposable
    {
        /// <summary>
        /// Origin identifier. Never null.
        /// </summary>
        string Id { get; }

        /// <summary>
        /// Group identifier. Never null.
        /// </summary>
        string GroupId { get; }

        /// <summary>
        /// Loopback port.
        /// </summary>
        int Port { get; }

        /// <summary>
        /// True while the stub accepts connections.
        /// </summary>
        bool IsRunning { get; }

        /// <summary>
        /// Requests (or connections, for a TCP stub) served since construction.
        /// </summary>
        long Served { get; }

        /// <summary>
        /// Start listening. Idempotent.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task StartAsync(CancellationToken token);

        /// <summary>
        /// Stop listening and close open connections, as a crashed or stopped origin would. Idempotent. The stub can be
        /// started again on the same port.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task StopAsync(CancellationToken token);
    }
}
