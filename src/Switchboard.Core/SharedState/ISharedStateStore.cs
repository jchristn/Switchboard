#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A key-value store for state that Switchboard instances share: rate limit counters and learned affinity. Every
    /// operation is atomic on its own, and every value expires after the time-to-live it was written with.
    /// Implementations are thread-safe. Unlike the response cache store, a failed operation throws
    /// <see cref="SharedStateStoreException"/>, so callers can apply their own fallback.
    /// </summary>
    public interface ISharedStateStore : IDisposable
    {
        /// <summary>
        /// Store name for telemetry, logs, and the management API: <c>memory</c>, <c>redis</c>, or <c>pepperx</c>.
        /// Never null.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// True when the store keeps state that other Switchboard instances can see (Redis, PepperX); false for the
        /// memory store.
        /// </summary>
        bool IsShared { get; }

        /// <summary>
        /// Health signal: true when the store can serve operations now. The memory store is always available; a remote
        /// store is available while its connection is open.
        /// </summary>
        bool IsAvailable { get; }

        /// <summary>
        /// Check that the store answers, opening a connection when none is open.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the store answered.</returns>
        Task<bool> PingAsync(CancellationToken token = default);

        /// <summary>
        /// Read a value.
        /// </summary>
        /// <param name="key">Key. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value, or null when absent or expired.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        /// <exception cref="SharedStateStoreException">Thrown when the store cannot be reached or the command fails.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        Task<string?> GetAsync(string key, CancellationToken token = default);

        /// <summary>
        /// Write a value, replacing any existing one and its time-to-live.
        /// </summary>
        /// <param name="key">Key. Cannot be null.</param>
        /// <param name="value">Value. Cannot be null.</param>
        /// <param name="timeToLive">Time until the value expires; must be positive.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key or value is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when timeToLive is not positive.</exception>
        /// <exception cref="SharedStateStoreException">Thrown when the store cannot be reached or the command fails.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default);

        /// <summary>
        /// Write a value only when the key does not exist (or has expired).
        /// </summary>
        /// <param name="key">Key. Cannot be null.</param>
        /// <param name="value">Value. Cannot be null.</param>
        /// <param name="timeToLive">Time until the value expires; must be positive.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when written; false when the key already held a value.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key or value is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when timeToLive is not positive.</exception>
        /// <exception cref="SharedStateStoreException">Thrown when the store cannot be reached or the command fails.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default);

        /// <summary>
        /// Add to a counter and return the new value. A counter that does not exist starts at zero and gets the
        /// time-to-live; later increments keep the expiry set when it was created, so a counter covers one fixed span
        /// of time.
        /// </summary>
        /// <param name="key">Key. Cannot be null.</param>
        /// <param name="amount">Amount to add; may be negative.</param>
        /// <param name="timeToLive">Time-to-live given to a new counter; must be positive.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The counter's value after the increment.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when timeToLive is not positive.</exception>
        /// <exception cref="SharedStateStoreException">Thrown when the store cannot be reached, the command fails, or the key holds a value that is not an integer.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default);

        /// <summary>
        /// Delete a value.
        /// </summary>
        /// <param name="key">Key. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a value was deleted; false when there was none.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        /// <exception cref="SharedStateStoreException">Thrown when the store cannot be reached or the command fails.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        Task<bool> DeleteAsync(string key, CancellationToken token = default);
    }
}
