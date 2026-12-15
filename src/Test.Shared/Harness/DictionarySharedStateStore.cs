#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.SharedState;

    /// <summary>
    /// A shared state store as a host application would supply it (7.2.0, <c>SwitchboardHostOptions.SharedStateStore</c>):
    /// an in-process dictionary with expiry that reports <see cref="IsShared"/> true, so several daemons in one process can
    /// stand in for several replicas on one shared store. It counts the operations it served, can be told to fail every
    /// call (with an exception that is not a <see cref="SharedStateStoreException"/>, as a host client would throw), to
    /// report itself unavailable, to delay every call, or to never complete, and it records whether it was disposed.
    /// Thread-safe.
    /// </summary>
    public sealed class DictionarySharedStateStore : ISharedStateStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name { get; set; } = "dictionary";

        /// <inheritdoc />
        public bool IsShared { get; set; } = true;

        /// <inheritdoc />
        public bool IsAvailable => Available && !Fail;

        /// <summary>
        /// False to report the store unavailable (<see cref="IsAvailable"/>) while operations still work. Default true.
        /// </summary>
        public bool Available
        {
            get => Volatile.Read(ref _Available) != 0;
            set => Volatile.Write(ref _Available, value ? 1 : 0);
        }

        /// <summary>
        /// True to make every operation throw <see cref="InvalidOperationException"/>.
        /// </summary>
        public bool Fail
        {
            get => Volatile.Read(ref _Fail) != 0;
            set => Volatile.Write(ref _Fail, value ? 1 : 0);
        }

        /// <summary>
        /// True to make every operation return a task that never completes, ignoring its cancellation token.
        /// </summary>
        public bool Hang
        {
            get => Volatile.Read(ref _Hang) != 0;
            set => Volatile.Write(ref _Hang, value ? 1 : 0);
        }

        /// <summary>
        /// Delay before every operation, in milliseconds; the delay honors the operation's token. Default 0.
        /// </summary>
        public int DelayMs
        {
            get => Volatile.Read(ref _DelayMs);
            set => Volatile.Write(ref _DelayMs, Math.Max(0, value));
        }

        /// <summary>
        /// Runs at the start of every <see cref="DeleteAsync"/>, before the value is removed. Null (the default) runs nothing.
        /// </summary>
        public Func<Task>? BeforeDelete { get; set; } = null;

        /// <summary>
        /// Operations attempted, including failed ones and pings.
        /// </summary>
        public int Operations => Volatile.Read(ref _Operations);

        /// <summary>
        /// <see cref="GetAsync"/> calls.
        /// </summary>
        public int Gets => Volatile.Read(ref _Gets);

        /// <summary>
        /// <see cref="SetAsync"/> calls.
        /// </summary>
        public int Sets => Volatile.Read(ref _Sets);

        /// <summary>
        /// <see cref="RefreshAsync"/> calls.
        /// </summary>
        public int Refreshes => Volatile.Read(ref _Refreshes);

        /// <summary>
        /// <see cref="IncrementAsync"/> calls.
        /// </summary>
        public int Increments => Volatile.Read(ref _Increments);

        /// <summary>
        /// <see cref="DeleteAsync"/> calls.
        /// </summary>
        public int Deletes => Volatile.Read(ref _Deletes);

        /// <summary>
        /// Times <see cref="Dispose"/> was called.
        /// </summary>
        public int DisposeCount => Volatile.Read(ref _DisposeCount);

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<string, Entry> _Entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly Func<DateTime> _Clock;
        private int _Available = 1;
        private int _Fail;
        private int _Hang;
        private int _DelayMs;
        private int _Operations;
        private int _Gets;
        private int _Sets;
        private int _Refreshes;
        private int _Increments;
        private int _Deletes;
        private int _DisposeCount;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="clock">UTC clock for expiry; null uses the system clock.</param>
        public DictionarySharedStateStore(Func<DateTime>? clock = null)
        {
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Unexpired keys that start with a prefix (for example <c>aff|</c> for learned affinity).
        /// </summary>
        /// <param name="prefix">Key prefix.</param>
        /// <returns>The count.</returns>
        public int CountKeys(string prefix)
        {
            long now = _Clock().Ticks;
            lock (_Lock)
            {
                return _Entries.Count(e => e.Key.StartsWith(prefix, StringComparison.Ordinal) && e.Value.ExpiresTicks > now);
            }
        }

        /// <summary>
        /// Remove every entry.
        /// </summary>
        public void Clear()
        {
            lock (_Lock) _Entries.Clear();
        }

        /// <inheritdoc />
        public async Task<bool> PingAsync(CancellationToken token = default)
        {
            await BeginAsync(token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<string?> GetAsync(string key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            Interlocked.Increment(ref _Gets);
            await BeginAsync(token).ConfigureAwait(false);
            lock (_Lock)
            {
                return TryRead(key, out Entry? entry) ? entry!.Value : null;
            }
        }

        /// <inheritdoc />
        public async Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            Interlocked.Increment(ref _Sets);
            await BeginAsync(token).ConfigureAwait(false);
            lock (_Lock)
            {
                _Entries[key] = new Entry(value, _Clock().Add(timeToLive).Ticks);
            }
        }

        /// <inheritdoc />
        public async Task<bool> RefreshAsync(string key, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            Interlocked.Increment(ref _Refreshes);
            await BeginAsync(token).ConfigureAwait(false);
            lock (_Lock)
            {
                if (!TryRead(key, out Entry? entry)) return false;
                _Entries[key] = new Entry(entry!.Value, _Clock().Add(timeToLive).Ticks);
                return true;
            }
        }

        /// <inheritdoc />
        public async Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            await BeginAsync(token).ConfigureAwait(false);
            lock (_Lock)
            {
                if (TryRead(key, out _)) return false;
                _Entries[key] = new Entry(value, _Clock().Add(timeToLive).Ticks);
                return true;
            }
        }

        /// <inheritdoc />
        public async Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            Interlocked.Increment(ref _Increments);
            await BeginAsync(token).ConfigureAwait(false);
            lock (_Lock)
            {
                long current = 0;
                long expires = _Clock().Add(timeToLive).Ticks;
                if (TryRead(key, out Entry? entry))
                {
                    if (!Int64.TryParse(entry!.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out current))
                        throw new InvalidOperationException("not an integer");
                    expires = entry.ExpiresTicks;
                }
                long next = current + amount;
                _Entries[key] = new Entry(next.ToString(CultureInfo.InvariantCulture), expires);
                return next;
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            Interlocked.Increment(ref _Deletes);
            await BeginAsync(token).ConfigureAwait(false);
            Func<Task>? before = BeforeDelete;
            if (before != null) await before().ConfigureAwait(false);
            lock (_Lock)
            {
                bool existed = TryRead(key, out _);
                _Entries.Remove(key);
                return existed;
            }
        }

        /// <summary>
        /// Count the call; the store keeps working, so a test can tell whether the daemon disposed it.
        /// </summary>
        public void Dispose()
        {
            Interlocked.Increment(ref _DisposeCount);
        }

        #endregion

        #region Private-Methods

        private async Task BeginAsync(CancellationToken token)
        {
            Interlocked.Increment(ref _Operations);
            if (Hang) await new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously).Task.ConfigureAwait(false);
            int delay = DelayMs;
            if (delay > 0) await Task.Delay(delay, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (Fail) throw new InvalidOperationException("the dictionary store is failing on purpose (key material must not leak: secret-key)");
        }

        private bool TryRead(string key, out Entry? entry)
        {
            if (_Entries.TryGetValue(key, out entry))
            {
                if (entry.ExpiresTicks > _Clock().Ticks) return true;
                _Entries.Remove(key);
            }
            entry = null;
            return false;
        }

        #endregion

        #region Private-Classes

        private sealed class Entry
        {
            public string Value { get; }

            public long ExpiresTicks { get; }

            public Entry(string value, long expiresTicks)
            {
                Value = value;
                ExpiresTicks = expiresTicks;
            }
        }

        #endregion
    }
}
