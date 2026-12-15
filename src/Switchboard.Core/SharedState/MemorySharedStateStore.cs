#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Shared state kept in this process. Nothing is shared with other Switchboard instances, and everything is lost
    /// on restart, which is correct for a single instance. Expired values are removed when read and when the store is
    /// full; when a write would pass <see cref="MaxEntries"/>, expired values go first, then the tenth of the values
    /// closest to expiry. Operations complete synchronously and never fail. Thread-safe.
    /// </summary>
    public sealed class MemorySharedStateStore : ISharedStateStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => "memory";

        /// <inheritdoc />
        public bool IsShared => false;

        /// <inheritdoc />
        public bool IsAvailable => Volatile.Read(ref _Disposed) == 0;

        /// <summary>
        /// Most values held.
        /// </summary>
        public int MaxEntries { get; }

        /// <summary>
        /// Values currently held, including expired values not yet removed.
        /// </summary>
        public int Count
        {
            get { lock (_Lock) return _Map.Count; }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<string, Slot> _Map = new Dictionary<string, Slot>(StringComparer.Ordinal);
        private readonly Func<DateTime> _Clock;
        private int _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxEntries">Most values held; at least 1.</param>
        /// <param name="clock">UTC clock, for tests; null uses <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when maxEntries is less than 1.</exception>
        public MemorySharedStateStore(int maxEntries, Func<DateTime>? clock = null)
        {
            if (maxEntries < 1) throw new ArgumentOutOfRangeException(nameof(maxEntries));
            MaxEntries = maxEntries;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<bool> PingAsync(CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(IsAvailable);
        }

        /// <inheritdoc />
        public Task<string?> GetAsync(string key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            token.ThrowIfCancellationRequested();
            DateTime now = _Clock();
            lock (_Lock)
            {
                if (!_Map.TryGetValue(key, out Slot? slot)) return Task.FromResult<string?>(null);
                if (slot.ExpiresUtc <= now)
                {
                    _Map.Remove(key);
                    return Task.FromResult<string?>(null);
                }
                return Task.FromResult<string?>(slot.Value);
            }
        }

        /// <inheritdoc />
        public Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            CheckTimeToLive(timeToLive);
            token.ThrowIfCancellationRequested();
            DateTime now = _Clock();
            lock (_Lock)
            {
                Put(key, value, now + timeToLive, now);
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> RefreshAsync(string key, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            CheckTimeToLive(timeToLive);
            token.ThrowIfCancellationRequested();
            DateTime now = _Clock();
            lock (_Lock)
            {
                if (!_Map.TryGetValue(key, out Slot? slot) || slot.ExpiresUtc <= now) return Task.FromResult(false);
                Put(key, slot.Value, now + timeToLive, now);
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            CheckTimeToLive(timeToLive);
            token.ThrowIfCancellationRequested();
            DateTime now = _Clock();
            lock (_Lock)
            {
                if (_Map.TryGetValue(key, out Slot? slot) && slot.ExpiresUtc > now) return Task.FromResult(false);
                Put(key, value, now + timeToLive, now);
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            CheckTimeToLive(timeToLive);
            token.ThrowIfCancellationRequested();
            DateTime now = _Clock();
            lock (_Lock)
            {
                if (_Map.TryGetValue(key, out Slot? slot) && slot.ExpiresUtc > now)
                {
                    if (!Int64.TryParse(slot.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long current))
                        throw new SharedStateStoreException(Name, "incr", "The value is not an integer.");
                    long next = unchecked(current + amount);
                    slot.Value = next.ToString(CultureInfo.InvariantCulture);
                    return Task.FromResult(next);
                }

                Put(key, amount.ToString(CultureInfo.InvariantCulture), now + timeToLive, now);
                return Task.FromResult(amount);
            }
        }

        /// <inheritdoc />
        public Task<bool> DeleteAsync(string key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            token.ThrowIfCancellationRequested();
            DateTime now = _Clock();
            lock (_Lock)
            {
                if (!_Map.TryGetValue(key, out Slot? slot)) return Task.FromResult(false);
                _Map.Remove(key);
                return Task.FromResult(slot.ExpiresUtc > now);
            }
        }

        /// <summary>
        /// Remove every value. Safe to call more than once.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            lock (_Lock) _Map.Clear();
        }

        #endregion

        #region Private-Methods

        private static void CheckTimeToLive(TimeSpan timeToLive)
        {
            if (timeToLive <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeToLive), "The time-to-live must be positive.");
        }

        // Caller holds _Lock.
        private void Put(string key, string value, DateTime expiresUtc, DateTime now)
        {
            if (_Map.TryGetValue(key, out Slot? existing))
            {
                existing.Value = value;
                existing.ExpiresUtc = expiresUtc;
                return;
            }

            if (_Map.Count >= MaxEntries) Evict(now);
            _Map[key] = new Slot(value, expiresUtc);
        }

        // Caller holds _Lock.
        private void Evict(DateTime now)
        {
            List<string> expired = _Map.Where(kvp => kvp.Value.ExpiresUtc <= now).Select(kvp => kvp.Key).ToList();
            foreach (string key in expired) _Map.Remove(key);
            if (_Map.Count < MaxEntries) return;

            List<string> soonest = _Map.OrderBy(kvp => kvp.Value.ExpiresUtc).Take(_Map.Count / 10 + 1).Select(kvp => kvp.Key).ToList();
            foreach (string key in soonest) _Map.Remove(key);
        }

        private sealed class Slot
        {
            public string Value;
            public DateTime ExpiresUtc;

            public Slot(string value, DateTime expiresUtc)
            {
                Value = value;
                ExpiresUtc = expiresUtc;
            }
        }

        #endregion
    }
}
