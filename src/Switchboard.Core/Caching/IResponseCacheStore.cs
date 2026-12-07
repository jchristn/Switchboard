#nullable enable

namespace Switchboard.Core.Caching
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A key-value store for cached responses. Values expire on their own after the time-to-live given on write.
    /// Implementations never throw for store failures: a failed read is a miss and a failed write is skipped.
    /// </summary>
    public interface IResponseCacheStore : IDisposable
    {
        /// <summary>
        /// Store name for telemetry and the management API (<c>memory</c>, <c>pepperx</c>).
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Read a value.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value, or null when absent, expired, or unreadable.</returns>
        Task<byte[]?> GetAsync(string key, CancellationToken token = default);

        /// <summary>
        /// Write a value, replacing any existing one.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="value">Value.</param>
        /// <param name="timeToLive">Time until the value expires; must be positive.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when written.</returns>
        Task<bool> SetAsync(string key, byte[] value, TimeSpan timeToLive, CancellationToken token = default);

        /// <summary>
        /// Delete every value whose key starts with a prefix.
        /// </summary>
        /// <param name="prefix">Key prefix; empty deletes everything.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of values deleted.</returns>
        /// <exception cref="ResponseCacheStoreException">Thrown when the store cannot be reached or fails part way.</exception>
        Task<int> DeleteByPrefixAsync(string prefix, CancellationToken token = default);

        /// <summary>
        /// Values currently held, or null when the store cannot tell.
        /// </summary>
        long? EntryCount { get; }

        /// <summary>
        /// Bytes currently held, or null when the store cannot tell.
        /// </summary>
        long? ByteCount { get; }
    }
}
