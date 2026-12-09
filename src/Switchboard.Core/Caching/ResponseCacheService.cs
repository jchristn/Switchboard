#nullable enable

namespace Switchboard.Core.Caching
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// The response cache: reads and writes entries in the configured store, keyed by URL and the request headers
    /// the response varies on, coalesces concurrent misses, and purges. Each URL has a small "vary" record
    /// (<c>{base}~</c>) naming the request headers that select its entries, and one entry per combination of their
    /// values (<c>{base}#{hash}</c>).
    /// </summary>
    public sealed class ResponseCacheService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The store.
        /// </summary>
        public IResponseCacheStore Store { get; }

        /// <summary>
        /// Requests answered from a fresh entry since startup.
        /// </summary>
        public long Hits => Interlocked.Read(ref _Hits);

        /// <summary>
        /// Requests that found no usable entry since startup.
        /// </summary>
        public long Misses => Interlocked.Read(ref _Misses);

        /// <summary>
        /// Stale entries the origin confirmed with 304 since startup.
        /// </summary>
        public long Revalidations => Interlocked.Read(ref _Revalidations);

        /// <summary>
        /// Requests answered from a stale entry (stale-while-revalidate or stale-if-error) since startup.
        /// </summary>
        public long StaleServed => Interlocked.Read(ref _Stale);

        /// <summary>
        /// Requests on caching endpoints that did not use the cache since startup.
        /// </summary>
        public long Bypasses => Interlocked.Read(ref _Bypasses);

        /// <summary>
        /// Entries written since startup.
        /// </summary>
        public long Stores => Interlocked.Read(ref _Stores);

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _Fills = new ConcurrentDictionary<string, TaskCompletionSource<bool>>(StringComparer.Ordinal);
        private long _Hits;
        private long _Misses;
        private long _Revalidations;
        private long _Stale;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _Refreshing = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private long _Bypasses;
        private long _Stores;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the store the settings select.
        /// </summary>
        /// <param name="settings">Response cache settings.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public ResponseCacheService(ResponseCacheSettings settings, LoggingModule? logging)
            : this(CreateStore(settings ?? throw new ArgumentNullException(nameof(settings)), logging))
        {
        }

        /// <summary>
        /// Instantiate with a given store.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <exception cref="ArgumentNullException">Thrown when store is null.</exception>
        public ResponseCacheService(IResponseCacheStore store)
        {
            Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        /// <summary>
        /// Create the store the settings select.
        /// </summary>
        /// <param name="settings">Response cache settings.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <returns>Store.</returns>
        public static IResponseCacheStore CreateStore(ResponseCacheSettings settings, LoggingModule? logging)
        {
            ArgumentNullException.ThrowIfNull(settings);
            switch (settings.Store)
            {
                case CacheStoreEnum.PepperX:
                    return new PepperXResponseCacheStore(settings.PepperX, logging);
                case CacheStoreEnum.Redis:
                    return new RedisResponseCacheStore(settings.Redis, logging);
                default:
                    return new MemoryResponseCacheStore(settings.MemoryMaxBytes);
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find the entry for a request.
        /// </summary>
        /// <param name="baseKey">Key prefix for the URL (<see cref="HttpCacheRules.BaseKey(string, string, string, string)"/>).</param>
        /// <param name="requestHeaders">Request headers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, fresh or stale, or null.</returns>
        public async Task<CachedResponse?> LookupAsync(string baseKey, NameValueCollection? requestHeaders, CancellationToken token = default)
        {
            List<string>? varyNames = ReadVaryRecord(await Store.GetAsync(baseKey + "~", token).ConfigureAwait(false));
            if (varyNames == null) return null;
            string variantKey = baseKey + "#" + HttpCacheRules.VaryHash(varyNames, requestHeaders);
            return CachedResponse.Deserialize(await Store.GetAsync(variantKey, token).ConfigureAwait(false));
        }

        /// <summary>
        /// Begin refreshing an entry in the background for stale-while-revalidate. Only one refresh per entry runs at
        /// a time on this instance.
        /// </summary>
        /// <param name="baseKey">Key prefix for the URL.</param>
        /// <returns>A lease to dispose when the refresh ends, or null when one is already running.</returns>
        public IDisposable? TryBeginRefresh(string baseKey)
        {
            ArgumentNullException.ThrowIfNull(baseKey);
            if (!_Refreshing.TryAdd(baseKey, 0)) return null;
            return new RefreshLease(this, baseKey);
        }

        /// <summary>
        /// Write an entry for a request. It is kept while fresh, plus the longest of the policy's stale retention
        /// (when it has a validator, so it can be revalidated) and its stale-while-revalidate and stale-if-error
        /// windows; an entry that would be kept for no time is not written.
        /// </summary>
        /// <param name="baseKey">Key prefix for the URL.</param>
        /// <param name="policy">Endpoint cache policy.</param>
        /// <param name="requestHeaders">Request headers (for the vary hash).</param>
        /// <param name="entry">Entry.</param>
        /// <param name="nowUtc">Now (UTC).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when written.</returns>
        public async Task<bool> StoreAsync(string baseKey, CachePolicy policy, NameValueCollection? requestHeaders, CachedResponse entry, DateTime nowUtc, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(policy);
            ArgumentNullException.ThrowIfNull(entry);

            double freshRemaining = Math.Max(0, entry.FreshnessSeconds - entry.AgeSeconds(nowUtc));
            double staleKeep = Math.Max(
                entry.HasValidator ? policy.StaleRetentionSeconds : 0,
                Math.Max(HttpCacheRules.StaleWhileRevalidateSeconds(entry, policy), HttpCacheRules.StaleIfErrorSeconds(entry, policy)));
            double keepSeconds = freshRemaining + staleKeep;
            if (keepSeconds < 1) return false;
            TimeSpan ttl = TimeSpan.FromSeconds(keepSeconds);

            List<string> varyNames = HttpCacheRules.VaryNames(entry.Header("Vary"), policy);
            string variantKey = baseKey + "#" + HttpCacheRules.VaryHash(varyNames, requestHeaders);
            if (!await Store.SetAsync(variantKey, entry.Serialize(), ttl, token).ConfigureAwait(false)) return false;

            byte[] varyRecord = JsonSerializer.SerializeToUtf8Bytes(varyNames);
            TimeSpan varyTtl = ttl < TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : ttl;
            if (!await Store.SetAsync(baseKey + "~", varyRecord, varyTtl, token).ConfigureAwait(false)) return false;

            Interlocked.Increment(ref _Stores);
            return true;
        }

        /// <summary>
        /// Join the fill of a cache entry. The first caller for a key is the leader and goes to the origin; callers
        /// that arrive while it does wait (up to the timeout) for it to finish, then look the entry up again.
        /// Dispose the returned ticket when done; the leader's disposal releases the waiters.
        /// </summary>
        /// <param name="baseKey">Key prefix for the URL.</param>
        /// <param name="timeoutMs">Longest a waiter waits for the leader.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A ticket; <see cref="FillTicket.IsLeader"/> tells which role the caller has.</returns>
        public async Task<FillTicket> JoinFillAsync(string baseKey, int timeoutMs, CancellationToken token = default)
        {
            TaskCompletionSource<bool> mine = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> current = _Fills.GetOrAdd(baseKey, mine);
            if (ReferenceEquals(current, mine)) return new FillTicket(this, baseKey, mine);

            try
            {
                await current.Task.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs)), token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Waited long enough: go to the origin without coalescing.
            }

            return new FillTicket(this, baseKey, null);
        }

        /// <summary>
        /// Delete every entry whose key starts with a prefix.
        /// </summary>
        /// <param name="prefix">Key prefix; empty deletes everything.</param>
        /// <param name="reason">Telemetry reason (purge, invalidation).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Keys deleted (entries and vary records).</returns>
        public async Task<int> PurgeAsync(string prefix, string reason, CancellationToken token = default)
        {
            int deleted = await Store.DeleteByPrefixAsync(prefix ?? "", token).ConfigureAwait(false);
            SwitchboardTelemetry.RecordCachePurged(reason, deleted);
            return deleted;
        }

        /// <summary>
        /// Count a request's cache result.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="result">Result label (<see cref="TelemetryLabels.CacheResult"/>).</param>
        public void CountResult(string endpoint, string result)
        {
            switch (result)
            {
                case TelemetryLabels.CacheResult.Hit: Interlocked.Increment(ref _Hits); break;
                case TelemetryLabels.CacheResult.Miss: Interlocked.Increment(ref _Misses); break;
                case TelemetryLabels.CacheResult.Revalidated: Interlocked.Increment(ref _Revalidations); break;
                case TelemetryLabels.CacheResult.Stale: Interlocked.Increment(ref _Stale); break;
                default: Interlocked.Increment(ref _Bypasses); break;
            }
            SwitchboardTelemetry.RecordCacheRequest(endpoint, result);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            foreach (KeyValuePair<string, TaskCompletionSource<bool>> fill in _Fills) fill.Value.TrySetResult(false);
            _Fills.Clear();
            Store.Dispose();
        }

        #endregion

        #region Private-Methods

        private static List<string>? ReadVaryRecord(byte[]? data)
        {
            if (data == null) return null;
            try
            {
                return JsonSerializer.Deserialize<List<string>>(data);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private void EndFill(string baseKey, TaskCompletionSource<bool> fill)
        {
            _Fills.TryRemove(new KeyValuePair<string, TaskCompletionSource<bool>>(baseKey, fill));
            fill.TrySetResult(true);
        }

        #endregion

        #region Public-Classes

        /// <summary>
        /// A caller's place in the fill of a cache entry.
        /// </summary>
        public sealed class FillTicket : IDisposable
        {
            private readonly ResponseCacheService _Service;
            private readonly string _BaseKey;
            private readonly TaskCompletionSource<bool>? _Fill;
            private int _Disposed;

            internal FillTicket(ResponseCacheService service, string baseKey, TaskCompletionSource<bool>? fill)
            {
                _Service = service;
                _BaseKey = baseKey;
                _Fill = fill;
            }

            /// <summary>
            /// True for the caller that goes to the origin; false for one that waited and should look up again.
            /// </summary>
            public bool IsLeader => _Fill != null;

            /// <inheritdoc />
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
                if (_Fill != null) _Service.EndFill(_BaseKey, _Fill);
            }
        }

        #endregion

        private sealed class RefreshLease : IDisposable
        {
            private ResponseCacheService? _Owner;
            private readonly string _Key;

            public RefreshLease(ResponseCacheService owner, string key)
            {
                _Owner = owner;
                _Key = key;
            }

            public void Dispose()
            {
                ResponseCacheService? owner = Interlocked.Exchange(ref _Owner, null);
                owner?._Refreshing.TryRemove(_Key, out _);
            }
        }
    }
}
