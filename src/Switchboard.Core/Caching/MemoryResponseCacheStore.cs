#nullable enable

namespace Switchboard.Core.Caching
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An in-process store capped by size. The least recently used values are evicted first when a write would
    /// exceed the cap; expired values are dropped when read and before anything else is evicted. Thread-safe.
    /// </summary>
    public sealed class MemoryResponseCacheStore : IResponseCacheStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => "memory";

        /// <summary>
        /// Most bytes held (values plus keys).
        /// </summary>
        public long MaxBytes { get; }

        /// <inheritdoc />
        public long? EntryCount
        {
            get { lock (_Lock) return _Map.Count; }
        }

        /// <inheritdoc />
        public long? ByteCount
        {
            get { lock (_Lock) return _Bytes; }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<string, LinkedListNode<Slot>> _Map = new Dictionary<string, LinkedListNode<Slot>>(StringComparer.Ordinal);
        private readonly LinkedList<Slot> _Recency = new LinkedList<Slot>();
        private readonly Func<DateTime> _Clock;
        private long _Bytes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxBytes">Most bytes held; at least 1.</param>
        /// <param name="clock">UTC clock, for tests; null uses <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when maxBytes is less than 1.</exception>
        public MemoryResponseCacheStore(long maxBytes, Func<DateTime>? clock = null)
        {
            if (maxBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            MaxBytes = maxBytes;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            if (key == null) return Task.FromResult<byte[]?>(null);
            lock (_Lock)
            {
                if (!_Map.TryGetValue(key, out LinkedListNode<Slot>? node)) return Task.FromResult<byte[]?>(null);
                if (node.Value.ExpiresUtc <= _Clock())
                {
                    Remove(node);
                    return Task.FromResult<byte[]?>(null);
                }

                _Recency.Remove(node);
                _Recency.AddFirst(node);
                return Task.FromResult<byte[]?>(node.Value.Value);
            }
        }

        /// <inheritdoc />
        public Task<bool> SetAsync(string key, byte[] value, TimeSpan timeToLive, CancellationToken token = default)
        {
            if (key == null || value == null || timeToLive <= TimeSpan.Zero) return Task.FromResult(false);
            long size = SizeOf(key, value);
            if (size > MaxBytes) return Task.FromResult(false);

            lock (_Lock)
            {
                if (_Map.TryGetValue(key, out LinkedListNode<Slot>? existing)) Remove(existing);

                if (_Bytes + size > MaxBytes) RemoveExpired();
                while (_Bytes + size > MaxBytes && _Recency.Last != null) Remove(_Recency.Last);

                LinkedListNode<Slot> node = _Recency.AddFirst(new Slot(key, value, _Clock() + timeToLive, size));
                _Map[key] = node;
                _Bytes += size;
            }

            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public Task<int> DeleteByPrefixAsync(string prefix, CancellationToken token = default)
        {
            prefix ??= "";
            int deleted = 0;
            lock (_Lock)
            {
                List<LinkedListNode<Slot>> matches = new List<LinkedListNode<Slot>>();
                foreach (KeyValuePair<string, LinkedListNode<Slot>> kvp in _Map)
                {
                    if (kvp.Key.StartsWith(prefix, StringComparison.Ordinal)) matches.Add(kvp.Value);
                }

                foreach (LinkedListNode<Slot> node in matches)
                {
                    Remove(node);
                    deleted++;
                }
            }

            return Task.FromResult(deleted);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            lock (_Lock)
            {
                _Map.Clear();
                _Recency.Clear();
                _Bytes = 0;
            }
        }

        #endregion

        #region Private-Methods

        private static long SizeOf(string key, byte[] value)
        {
            return value.Length + (key.Length * 2L) + 64;
        }

        private void Remove(LinkedListNode<Slot> node)
        {
            _Recency.Remove(node);
            _Map.Remove(node.Value.Key);
            _Bytes -= node.Value.Size;
        }

        private void RemoveExpired()
        {
            DateTime now = _Clock();
            LinkedListNode<Slot>? node = _Recency.Last;
            while (node != null)
            {
                LinkedListNode<Slot>? previous = node.Previous;
                if (node.Value.ExpiresUtc <= now) Remove(node);
                node = previous;
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Slot
        {
            public Slot(string key, byte[] value, DateTime expiresUtc, long size)
            {
                Key = key;
                Value = value;
                ExpiresUtc = expiresUtc;
                Size = size;
            }

            public string Key { get; }

            public byte[] Value { get; }

            public DateTime ExpiresUtc { get; }

            public long Size { get; }
        }

        #endregion
    }
}
