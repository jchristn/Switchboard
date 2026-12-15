#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Affinity learned from an origin response header (<see cref="AffinityPolicy.LearnFromResponseHeader"/>). When an
    /// origin's response carries the header, the value is recorded against that origin in the shared state store, per
    /// endpoint, for <see cref="AffinityPolicy.LearnedTtlSeconds"/>. A later request carrying the value goes to that
    /// origin while it is available, and each such request starts the time-to-live again (at most once per
    /// <see cref="AffinityPolicy.LearnedRefreshIntervalSeconds"/> per instance when that is set). When the origin is not
    /// available, normal selection applies and the entry is removed, or kept with
    /// <see cref="AffinityPolicy.LearnedOnOriginUnavailable"/> <see cref="LearnedUnavailableEnum.Keep"/>. A <c>DELETE</c>
    /// carrying the value removes the entry once it has been proxied. Values are stored only as digests
    /// (<see cref="SharedStateKeys"/>) and never logged. A lookup that fails is a miss unless
    /// <see cref="AffinityPolicy.LearnedOnStoreFailure"/> says otherwise (this instance's own memory, or a 503 for keyed
    /// requests); a write that fails is skipped (warned at most once a minute). Thread-safe.
    /// </summary>
    public sealed class LearnedAffinityService
    {
        #region Public-Members

        /// <summary>
        /// The store entries are kept in. Never null.
        /// </summary>
        public ISharedStateStore Store => _Store;

        /// <summary>
        /// The most learned sessions this instance keeps track of for the <c>AffinitySessions</c> gauge
        /// (<see cref="CountSessionsByOrigin"/>); sessions past it are not counted until others expire. Default 100000,
        /// minimum 0 (tracking off), maximum 10000000. Routing never depends on it.
        /// </summary>
        public int MaxTrackedSessions
        {
            get { return _MaxTrackedSessions; }
            set { _MaxTrackedSessions = Math.Clamp(value, 0, 10000000); }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[LearnedAffinity] ";
        private readonly ISharedStateStore _Store;
        private readonly LoggingModule? _Logging;
        private long _LastWarningTicks = 0;
        private long _LastReconnectTicks = 0;
        private readonly Func<DateTime> _Clock;
        private readonly ConcurrentDictionary<string, LearnedSessionEntry> _Sessions = new ConcurrentDictionary<string, LearnedSessionEntry>(StringComparer.Ordinal);
        private int _MaxTrackedSessions = 100000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store for the entries. Cannot be null.</param>
        /// <param name="logging">Logging module for store failure warnings; may be null.</param>
        /// <param name="clock">UTC clock for session expiry, for tests; null uses <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when store is null.</exception>
        public LearnedAffinityService(ISharedStateStore store, LoggingModule? logging = null, Func<DateTime>? clock = null)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _Logging = logging;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether an endpoint learns affinity from a response header.
        /// </summary>
        /// <param name="endpoint">Endpoint; null returns false.</param>
        /// <returns>True when <see cref="AffinityPolicy.LearnFromResponseHeader"/> is set.</returns>
        public static bool IsEnabled(ApiEndpoint? endpoint)
        {
            return endpoint != null && !String.IsNullOrEmpty(endpoint.Affinity.LearnFromResponseHeader);
        }

        /// <summary>
        /// The request's learned affinity key: from <see cref="AffinityPolicy.KeySource"/> and
        /// <see cref="AffinityPolicy.KeyName"/> when a key source is set, otherwise from the request header named by
        /// <see cref="AffinityPolicy.LearnFromResponseHeader"/>. There is no fallback to the client IP.
        /// </summary>
        /// <param name="endpoint">Endpoint; null returns null.</param>
        /// <param name="facts">Request facts; null returns null.</param>
        /// <returns>The key, or null when learning is off or the request carries no key.</returns>
        public static string? ResolveRequestKey(ApiEndpoint? endpoint, RequestFacts? facts)
        {
            if (!IsEnabled(endpoint) || facts == null) return null;
            AffinityPolicy affinity = endpoint!.Affinity;
            if (affinity.KeySource.HasValue) return RequestKeyResolver.Resolve(facts, affinity.KeySource.Value, affinity.KeyName);
            return RequestKeyResolver.Resolve(facts, RequestKeySourceEnum.Header, affinity.LearnFromResponseHeader);
        }

        /// <summary>
        /// Look up the origin recorded for a key.
        /// </summary>
        /// <param name="endpointId">Endpoint identifier. Null is treated as empty.</param>
        /// <param name="key">Learned key. Null or empty returns null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The origin identifier, or null when nothing is recorded or the store failed.</returns>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        public async Task<string?> LookupAsync(string? endpointId, string? key, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(key)) return null;
            try
            {
                string? origin = await _Store.GetAsync(SharedStateKeys.Affinity(endpointId, key), token).ConfigureAwait(false);
                return String.IsNullOrEmpty(origin) ? null : origin;
            }
            catch (SharedStateStoreException e) when (!token.IsCancellationRequested)
            {
                Warn("lookup", e);
                return null;
            }
        }

        /// <summary>
        /// Look up the origin recorded for a request's key, applying <see cref="AffinityPolicy.LearnedOnStoreFailure"/>
        /// when the store cannot be read (7.2.0). With <see cref="LearnedStoreFailureEnum.Balance"/> this is
        /// <see cref="LookupAsync(string, string, CancellationToken)"/>. With the other values a store that reports itself
        /// unavailable counts as failed without being asked (a reconnect is attempted in the background at most once a
        /// second).
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="key">Learned key; null or empty returns <see cref="LearnedLookup.None"/>.</param>
        /// <param name="token">Cancellation token: the client's. Its cancellation is never a store failure.</param>
        /// <returns>The lookup result. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when endpoint is null.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        internal async Task<LearnedLookup> LookupForRequestAsync(ApiEndpoint endpoint, string? key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            if (String.IsNullOrEmpty(key)) return LearnedLookup.None;

            LearnedStoreFailureEnum mode = endpoint.Affinity.LearnedOnStoreFailure;
            string storeKey = SharedStateKeys.Affinity(endpoint.Identifier, key);
            if (mode != LearnedStoreFailureEnum.Balance && !IsStoreAvailable())
            {
                Warn("lookup", new SharedStateStoreException(_Store.Name, "get", "the " + _Store.Name + " store reports itself unavailable"), mode);
                TryReconnect();
            }
            else
            {
                try
                {
                    string? origin = await _Store.GetAsync(storeKey, token).ConfigureAwait(false);
                    return new LearnedLookup(String.IsNullOrEmpty(origin) ? null : origin, false, false, false);
                }
                catch (SharedStateStoreException e) when (!token.IsCancellationRequested)
                {
                    Warn("lookup", e, mode);
                }
            }

            switch (mode)
            {
                case LearnedStoreFailureEnum.LocalFallback:
                    if (_Sessions.TryGetValue(storeKey, out LearnedSessionEntry? local) && local.ExpiresTicks > _Clock().Ticks)
                        return new LearnedLookup(local.OriginId, true, true, false);
                    return new LearnedLookup(null, true, false, false);
                case LearnedStoreFailureEnum.Reject503:
                    return new LearnedLookup(null, true, false, true);
                default:
                    return new LearnedLookup(null, true, false, false);
            }
        }

        /// <summary>
        /// Act on the origin selection for a request that carried a learned key, on its first attempt: record the
        /// outcome in <c>switchboard_affinity_learned_hits_total</c>, start the entry's time-to-live again on a hit (not
        /// for <c>DELETE</c>, whose entry is about to be removed; at most once per
        /// <see cref="AffinityPolicy.LearnedRefreshIntervalSeconds"/>), and remove the entry when its origin was
        /// unavailable (unless <see cref="AffinityPolicy.LearnedOnOriginUnavailable"/> is
        /// <see cref="LearnedUnavailableEnum.Keep"/>).
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="key">Learned key; null or empty does nothing.</param>
        /// <param name="recordedOrigin">Origin found by <see cref="LookupAsync(string, string, CancellationToken)"/>; null for a miss.</param>
        /// <param name="selection">The selection made. Cannot be null.</param>
        /// <param name="isDelete">True when the request method is <c>DELETE</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the request was routed by its learned entry (a hit).</returns>
        /// <exception cref="ArgumentNullException">Thrown when endpoint or selection is null.</exception>
        public Task<bool> OnSelectedAsync(ApiEndpoint endpoint, string? key, string? recordedOrigin, OriginSelection selection, bool isDelete, CancellationToken token = default)
        {
            return OnSelectedForRequestAsync(endpoint, key, new LearnedLookup(recordedOrigin, false, false, false), selection, isDelete, token);
        }

        /// <summary>
        /// Act on the origin selection for a request that carried a learned key, on its first attempt (7.2.0): the
        /// outcome is <c>local_fallback</c> instead of <c>hit</c> when the origin came from this instance's memory, the
        /// time-to-live is restarted at most once per <see cref="AffinityPolicy.LearnedRefreshIntervalSeconds"/>, and an
        /// unavailable origin's entry is kept with <see cref="LearnedUnavailableEnum.Keep"/>.
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="key">Learned key; null or empty does nothing.</param>
        /// <param name="lookup">The lookup result. Cannot be null.</param>
        /// <param name="selection">The selection made. Cannot be null.</param>
        /// <param name="isDelete">True when the request method is <c>DELETE</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the request was routed by its learned entry (a hit).</returns>
        /// <exception cref="ArgumentNullException">Thrown when endpoint, lookup, or selection is null.</exception>
        internal async Task<bool> OnSelectedForRequestAsync(ApiEndpoint endpoint, string? key, LearnedLookup lookup, OriginSelection selection, bool isDelete, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            ArgumentNullException.ThrowIfNull(lookup);
            ArgumentNullException.ThrowIfNull(selection);
            if (String.IsNullOrEmpty(key)) return false;

            string? recordedOrigin = lookup.Origin;
            if (recordedOrigin == null)
            {
                SharedStateTelemetry.RecordAffinityLearnedHit(endpoint.Identifier, SharedStateTelemetry.LearnedOutcome.Miss);
                return false;
            }

            if (selection.Reason == SelectionReasonEnum.Learned)
            {
                SharedStateTelemetry.RecordAffinityLearnedHit(
                    endpoint.Identifier,
                    lookup.FromLocalMemory ? SharedStateTelemetry.LearnedOutcome.LocalFallback : SharedStateTelemetry.LearnedOutcome.Hit);
                if (!isDelete) RefreshOnHit(endpoint, key, recordedOrigin, lookup.FromLocalMemory);
                return true;
            }

            if (selection.LearnedOriginUnavailable)
            {
                SharedStateTelemetry.RecordAffinityLearnedHit(endpoint.Identifier, SharedStateTelemetry.LearnedOutcome.OriginUnavailable);
                if (endpoint.Affinity.LearnedOnOriginUnavailable == LearnedUnavailableEnum.Keep)
                {
                    _Logging?.Debug(_Header + "recorded origin " + recordedOrigin + " for endpoint " + endpoint.Identifier + " is unavailable; entry kept");
                }
                else
                {
                    _Logging?.Debug(_Header + "recorded origin " + recordedOrigin + " for endpoint " + endpoint.Identifier + " is unavailable; entry removed");
                    await ForgetAsync(endpoint.Identifier, key, token).ConfigureAwait(false);
                }
            }

            return false;
        }

        /// <summary>
        /// Learn from an origin response: when the response carries the endpoint's
        /// <see cref="AffinityPolicy.LearnFromResponseHeader"/>, record value to origin, unless the request was already
        /// routed to that origin by the same value (its time-to-live was started again then). When the write fails and
        /// <see cref="AffinityPolicy.LearnedOnStoreFailure"/> is <see cref="LearnedStoreFailureEnum.LocalFallback"/>, the
        /// entry is still kept in this instance's memory.
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="originId">Origin that sent the response. Cannot be null.</param>
        /// <param name="responseValue">Value of the response header; null or empty does nothing.</param>
        /// <param name="requestKey">The request's learned key, or null.</param>
        /// <param name="hitOrigin">The origin a learned entry routed the request to, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an entry was written.</returns>
        /// <exception cref="ArgumentNullException">Thrown when endpoint or originId is null.</exception>
        public async Task<bool> LearnAsync(ApiEndpoint endpoint, string originId, string? responseValue, string? requestKey, string? hitOrigin, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            ArgumentNullException.ThrowIfNull(originId);
            if (!IsEnabled(endpoint) || String.IsNullOrEmpty(responseValue)) return false;
            responseValue = responseValue.Trim();
            if (responseValue.Length == 0) return false;

            if (String.Equals(responseValue, requestKey, StringComparison.Ordinal)
                && String.Equals(hitOrigin, originId, StringComparison.Ordinal))
                return false;

            string storeKey = SharedStateKeys.Affinity(endpoint.Identifier, responseValue);
            try
            {
                await _Store.SetAsync(
                    storeKey,
                    originId,
                    TimeSpan.FromSeconds(endpoint.Affinity.LearnedTtlSeconds),
                    token).ConfigureAwait(false);
                Track(storeKey, originId, endpoint.Affinity.LearnedTtlSeconds, _Clock().Ticks);
                SharedStateTelemetry.RecordAffinityLearned(endpoint.Identifier);
                return true;
            }
            catch (SharedStateStoreException e) when (!token.IsCancellationRequested)
            {
                Warn("record", e, endpoint.Affinity.LearnedOnStoreFailure);
                // With LocalFallback this instance keeps routing the sessions it saw through the outage.
                if (endpoint.Affinity.LearnedOnStoreFailure == LearnedStoreFailureEnum.LocalFallback)
                    Track(storeKey, originId, endpoint.Affinity.LearnedTtlSeconds, 0);
                return false;
            }
        }

        /// <summary>
        /// Record value to origin for an endpoint on behalf of the host (7.2.0, <see cref="SwitchboardLearnedAffinity"/>):
        /// the same entry <see cref="LearnAsync"/> writes for a response, tracked by this instance the same way (for the
        /// <c>AffinitySessions</c> gauge and <see cref="LearnedStoreFailureEnum.LocalFallback"/>). The caller has checked
        /// the endpoint, value, origin, and time-to-live. A store failure is warned (at most once a minute) and returns
        /// false; with <see cref="LearnedStoreFailureEnum.LocalFallback"/> the entry is still kept in this instance's memory.
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="value">Learned value, already trimmed. Cannot be null.</param>
        /// <param name="originId">Origin identifier (a DNS instance's own identifier). Cannot be null.</param>
        /// <param name="ttl">Time-to-live, at least one second.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the entry was written to the store.</returns>
        /// <exception cref="ArgumentNullException">Thrown when endpoint, value, or originId is null.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        internal async Task<bool> RecordAsync(ApiEndpoint endpoint, string value, string originId, TimeSpan ttl, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            ArgumentNullException.ThrowIfNull(value);
            ArgumentNullException.ThrowIfNull(originId);
            string storeKey = SharedStateKeys.Affinity(endpoint.Identifier, value);
            int ttlSeconds = (int)Math.Ceiling(ttl.TotalSeconds);
            try
            {
                await _Store.SetAsync(storeKey, originId, ttl, token).ConfigureAwait(false);
                Track(storeKey, originId, ttlSeconds, _Clock().Ticks);
                return true;
            }
            catch (SharedStateStoreException e) when (!token.IsCancellationRequested)
            {
                Warn("record", e, endpoint.Affinity.LearnedOnStoreFailure);
                if (endpoint.Affinity.LearnedOnStoreFailure == LearnedStoreFailureEnum.LocalFallback)
                    Track(storeKey, originId, ttlSeconds, 0);
                return false;
            }
        }

        /// <summary>
        /// Remove the entry for a key.
        /// </summary>
        /// <param name="endpointId">Endpoint identifier. Null is treated as empty.</param>
        /// <param name="key">Learned key; null or empty does nothing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an entry was removed.</returns>
        public async Task<bool> ForgetAsync(string? endpointId, string? key, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(key)) return false;
            string storeKey = SharedStateKeys.Affinity(endpointId, key);
            _Sessions.TryRemove(storeKey, out LearnedSessionEntry? _);
            try
            {
                return await _Store.DeleteAsync(storeKey, token).ConfigureAwait(false);
            }
            catch (SharedStateStoreException e) when (!token.IsCancellationRequested)
            {
                Warn("remove", e);
                return false;
            }
        }

        /// <summary>
        /// Learned sessions this instance recorded or refreshed whose time-to-live has not ended, by the origin
        /// identifier they name (a DNS instance's own identifier), for the <c>AffinitySessions</c> gauge. The shared
        /// store cannot count its entries, so this is the instance's own view: a session served by two instances is
        /// counted by each, and one only another instance saw is not counted here. Expired entries are removed.
        /// </summary>
        /// <returns>Session counts by origin identifier; never null.</returns>
        public IReadOnlyDictionary<string, long> CountSessionsByOrigin()
        {
            long now = _Clock().Ticks;
            Dictionary<string, long> counts = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, LearnedSessionEntry> entry in _Sessions)
            {
                if (entry.Value.ExpiresTicks <= now)
                {
                    _Sessions.TryRemove(entry);
                    continue;
                }
                counts.TryGetValue(entry.Value.OriginId, out long count);
                counts[entry.Value.OriginId] = count + 1;
            }
            return counts;
        }

        #endregion

        #region Private-Methods

        private void Track(string storeKey, string originId, int ttlSeconds, long lastRefreshTicks)
        {
            LearnedSessionEntry entry = new LearnedSessionEntry(originId, _Clock().Ticks + TimeSpan.TicksPerSecond * Math.Max(1, ttlSeconds), lastRefreshTicks);
            if (_Sessions.ContainsKey(storeKey) || _Sessions.Count < _MaxTrackedSessions) _Sessions[storeKey] = entry;
        }

        // A hit restarts the entry's time-to-live in the store, unless this instance wrote it within
        // LearnedRefreshIntervalSeconds. Untracked keys (the map is full) are written on every hit. An interval that is
        // not under half the time-to-live (InvalidLearnedRefreshInterval) is not used. fromLocalMemory is a LocalFallback hit:
        // the store could not be read, so the entry is written back for when it recovers.
        private void RefreshOnHit(ApiEndpoint endpoint, string key, string originId, bool fromLocalMemory)
        {
            string storeKey = SharedStateKeys.Affinity(endpoint.Identifier, key);
            int ttlSeconds = endpoint.Affinity.LearnedTtlSeconds;
            int interval = PolicyValidator.IsLearnedRefreshIntervalUsable(endpoint.Affinity) ? endpoint.Affinity.LearnedRefreshIntervalSeconds : 0;
            long now = _Clock().Ticks;
            if (interval > 0
                && _Sessions.TryGetValue(storeKey, out LearnedSessionEntry? tracked)
                && tracked.LastRefreshTicks > 0
                && String.Equals(tracked.OriginId, originId, StringComparison.Ordinal)
                && now - tracked.LastRefreshTicks < TimeSpan.TicksPerSecond * interval)
            {
                Track(storeKey, originId, ttlSeconds, tracked.LastRefreshTicks);
                return;
            }

            Track(storeKey, originId, ttlSeconds, now);
            _ = RefreshAsync(endpoint, storeKey, originId, ttlSeconds, now, fromLocalMemory);
        }

        // Runs beside the request, so it can reach the store after a DELETE the client sent next, through this instance or
        // another. It therefore only extends an entry that is still there (7.4.1; it used to write the entry, which brought a
        // deleted session back for a whole time-to-live).
        private async Task RefreshAsync(ApiEndpoint endpoint, string storeKey, string originId, int ttlSeconds, long writeTicks, bool write)
        {
            TimeSpan ttl = TimeSpan.FromSeconds(ttlSeconds);
            try
            {
                if (write)
                {
                    await _Store.SetAsync(storeKey, originId, ttl, CancellationToken.None).ConfigureAwait(false);
                }
                else if (!await _Store.RefreshAsync(storeKey, ttl, CancellationToken.None).ConfigureAwait(false))
                {
                    // Removed since the lookup: forget it here too, unless a newer request wrote it again.
                    if (_Sessions.TryGetValue(storeKey, out LearnedSessionEntry? gone) && gone.LastRefreshTicks == writeTicks)
                        _Sessions.TryRemove(new KeyValuePair<string, LearnedSessionEntry>(storeKey, gone));
                }
            }
            catch (SharedStateStoreException e)
            {
                Warn("refresh", e, endpoint.Affinity.LearnedOnStoreFailure);
                // Not written: let the next hit try again.
                if (_Sessions.TryGetValue(storeKey, out LearnedSessionEntry? tracked) && tracked.LastRefreshTicks == writeTicks)
                    _Sessions.TryUpdate(storeKey, new LearnedSessionEntry(tracked.OriginId, tracked.ExpiresTicks, 0), tracked);
            }
        }

        private bool IsStoreAvailable()
        {
            try
            {
                return _Store.IsAvailable;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // A store that reports itself unavailable is not asked for lookups (LocalFallback, Reject503), so ask it to
        // reconnect in the background, at most once a second.
        private void TryReconnect()
        {
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _LastReconnectTicks);
            if (now - last < TimeSpan.TicksPerSecond) return;
            if (Interlocked.CompareExchange(ref _LastReconnectTicks, now, last) != last) return;
            _ = PingQuietlyAsync();
        }

        private async Task PingQuietlyAsync()
        {
            try
            {
                await _Store.PingAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Still unavailable; the next lookup tries again.
            }
        }

        private void Warn(string what, SharedStateStoreException e, LearnedStoreFailureEnum mode = LearnedStoreFailureEnum.Balance)
        {
            if (_Logging == null) return;
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _LastWarningTicks);
            if (now - last < TimeSpan.TicksPerMinute) return;
            if (Interlocked.CompareExchange(ref _LastWarningTicks, now, last) != last) return;
            string meanwhile;
            switch (mode)
            {
                case LearnedStoreFailureEnum.LocalFallback:
                    meanwhile = "requests use this instance's own learned entries, else normal origin selection, meanwhile";
                    break;
                case LearnedStoreFailureEnum.Reject503:
                    meanwhile = "requests carrying a learned key are answered 503 meanwhile";
                    break;
                default:
                    meanwhile = "requests use normal origin selection meanwhile";
                    break;
            }
            // The exception names the store and operation only, never the key or value.
            _Logging.Warn(_Header + "learned affinity " + what + " failed (" + e.Message + "); " + meanwhile);
        }

        #endregion
    }
}
