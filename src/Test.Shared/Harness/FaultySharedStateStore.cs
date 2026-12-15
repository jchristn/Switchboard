#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.SharedState;

    /// <summary>
    /// A shared state store for tests: a <see cref="MemorySharedStateStore"/> that can be told to fail every operation
    /// (as an unreachable server would), and that counts the operations it served. Several limiters or services may use
    /// one instance to stand in for several Switchboard instances on one shared store. Thread-safe.
    /// </summary>
    public sealed class FaultySharedStateStore : ISharedStateStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => "faulty";

        /// <inheritdoc />
        public bool IsShared => true;

        /// <inheritdoc />
        public bool IsAvailable => !Fail;

        /// <summary>
        /// True to make every operation throw <see cref="SharedStateStoreException"/>.
        /// </summary>
        public bool Fail
        {
            get => Volatile.Read(ref _Fail) != 0;
            set => Volatile.Write(ref _Fail, value ? 1 : 0);
        }

        /// <summary>
        /// When set, <see cref="RefreshAsync"/> waits for this task before it reaches the store, so a test can let another
        /// operation overtake a refresh. Null (the default) holds nothing.
        /// </summary>
        public Task? HoldRefresh { get; set; } = null;

        /// <summary>
        /// Operations attempted, including failed ones.
        /// </summary>
        public int Operations => Volatile.Read(ref _Operations);

        /// <summary>
        /// The memory store behind this one. Never null.
        /// </summary>
        public MemorySharedStateStore Inner => _Inner;

        #endregion

        #region Private-Members

        private readonly MemorySharedStateStore _Inner;
        private int _Fail;
        private int _Operations;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="clock">UTC clock; null uses the system clock.</param>
        public FaultySharedStateStore(Func<DateTime>? clock = null)
        {
            _Inner = new MemorySharedStateStore(100000, clock);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<bool> PingAsync(CancellationToken token = default)
        {
            Interlocked.Increment(ref _Operations);
            return Task.FromResult(!Fail);
        }

        /// <inheritdoc />
        public Task<string?> GetAsync(string key, CancellationToken token = default)
        {
            Gate("get");
            return _Inner.GetAsync(key, token);
        }

        /// <inheritdoc />
        public Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            Gate("set");
            return _Inner.SetAsync(key, value, timeToLive, token);
        }

        /// <inheritdoc />
        public async Task<bool> RefreshAsync(string key, TimeSpan timeToLive, CancellationToken token = default)
        {
            Gate("expire");
            Task? hold = HoldRefresh;
            if (hold != null) await hold.WaitAsync(token).ConfigureAwait(false);
            return await _Inner.RefreshAsync(key, timeToLive, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            Gate("setnx");
            return _Inner.SetIfAbsentAsync(key, value, timeToLive, token);
        }

        /// <inheritdoc />
        public Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default)
        {
            Gate("incr");
            return _Inner.IncrementAsync(key, amount, timeToLive, token);
        }

        /// <inheritdoc />
        public Task<bool> DeleteAsync(string key, CancellationToken token = default)
        {
            Gate("del");
            return _Inner.DeleteAsync(key, token);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Inner.Dispose();
        }

        #endregion

        #region Private-Methods

        private void Gate(string operation)
        {
            Interlocked.Increment(ref _Operations);
            if (Fail) throw new SharedStateStoreException(Name, operation, "The faulty store is failing on purpose.");
        }

        #endregion
    }
}
