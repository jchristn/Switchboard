#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Something the daemon drains at shutdown, such as a TCP listener and its connections. At shutdown, after the
    /// readiness grace period, the daemon calls <see cref="StopAccepting"/> on every HTTP listener and every registered
    /// drainable, then waits for all of them together (<see cref="WaitForIdleAsync"/>) up to
    /// <c>Shutdown.DrainTimeoutMs</c>. Register with <c>SwitchboardDaemon.Drainables</c>.
    /// </summary>
    /// <remarks>Implementations must be thread safe: <see cref="ActiveCount"/> is read while traffic runs, and the
    /// methods are called from the shutdown thread.</remarks>
    public interface IDrainable
    {
        /// <summary>
        /// A short name for logs, for example <c>tcp listener 'resp'</c>. Never null.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Requests or connections in flight right now.
        /// </summary>
        int ActiveCount { get; }

        /// <summary>
        /// Stop accepting new requests or connections; work in flight keeps running. Called once per shutdown; must not
        /// throw.
        /// </summary>
        void StopAccepting();

        /// <summary>
        /// Wait until nothing is in flight, or until the timeout passes. Implementations may close what is left when the
        /// timeout passes.
        /// </summary>
        /// <param name="timeout">Longest wait; zero or less means do not wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when idle; false when the timeout passed first.</returns>
        Task<bool> WaitForIdleAsync(TimeSpan timeout, CancellationToken token = default);
    }
}
