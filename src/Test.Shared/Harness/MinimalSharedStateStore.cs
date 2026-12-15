#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.SharedState;

    /// <summary>
    /// A host store written before 7.4.1: it implements every member of <see cref="ISharedStateStore"/> except
    /// <see cref="ISharedStateStore.RefreshAsync"/>, so the interface's default implementation is used. Thread-safe.
    /// </summary>
    public sealed class MinimalSharedStateStore : ISharedStateStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => "minimal";

        /// <inheritdoc />
        public bool IsShared => true;

        /// <inheritdoc />
        public bool IsAvailable => true;

        #endregion

        #region Private-Members

        private readonly MemorySharedStateStore _Inner;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="clock">UTC clock; null uses the system clock.</param>
        public MinimalSharedStateStore(Func<DateTime>? clock = null)
        {
            _Inner = new MemorySharedStateStore(100000, clock);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<bool> PingAsync(CancellationToken token = default) => Task.FromResult(true);

        /// <inheritdoc />
        public Task<string?> GetAsync(string key, CancellationToken token = default) => _Inner.GetAsync(key, token);

        /// <inheritdoc />
        public Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default) => _Inner.SetAsync(key, value, timeToLive, token);

        /// <inheritdoc />
        public Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default) => _Inner.SetIfAbsentAsync(key, value, timeToLive, token);

        /// <inheritdoc />
        public Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default) => _Inner.IncrementAsync(key, amount, timeToLive, token);

        /// <inheritdoc />
        public Task<bool> DeleteAsync(string key, CancellationToken token = default) => _Inner.DeleteAsync(key, token);

        /// <inheritdoc />
        public void Dispose()
        {
            _Inner.Dispose();
        }

        #endregion
    }
}
