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
    /// origin while it is available, and each such request starts the time-to-live again. When the origin is not
    /// available, the entry is removed and normal selection applies. A <c>DELETE</c> carrying the value removes the entry
    /// once it has been proxied. Values are stored only as digests (<see cref="SharedStateKeys"/>) and never logged. Store
    /// failures never fail a request: a lookup that fails is a miss and a write that fails is skipped (warned at most once
    /// a minute). Thread-safe.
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
        /// Act on the origin selection for a request that carried a learned key, on its first attempt: record the
        /// outcome in <c>switchboard_affinity_learned_hits_total</c>, start the entry's time-to-live again on a hit (not
        /// for <c>DELETE</c>, whose entry is about to be removed), and remove the entry when its origin was unavailable.
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="key">Learned key; null or empty does nothing.</param>
        /// <param name="recordedOrigin">Origin found by <see cref="LookupAsync(string, string, CancellationToken)"/>; null for a miss.</param>
        /// <param name="selection">The selection made. Cannot be null.</param>
        /// <param name="isDelete">True when the request method is <c>DELETE</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the request was routed by its learned entry (a hit).</returns>
        /// <exception cref="ArgumentNullException">Thrown when endpoint or selection is null.</exception>
        public async Task<bool> OnSelectedAsync(ApiEndpoint endpoint, string? key, string? recordedOrigin, OriginSelection selection, bool isDelete, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            ArgumentNullException.ThrowIfNull(selection);
            if (String.IsNullOrEmpty(key)) return false;

            if (recordedOrigin == null)
            {
                SharedStateTelemetry.RecordAffinityLearnedHit(endpoint.Identifier, SharedStateTelemetry.LearnedOutcome.Miss);
                return false;
            }

            if (selection.Reason == SelectionReasonEnum.Learned)
            {
                SharedStateTelemetry.RecordAffinityLearnedHit(endpoint.Identifier, SharedStateTelemetry.LearnedOutcome.Hit);
                if (!isDelete)
                {
                    Track(SharedStateKeys.Affinity(endpoint.Identifier, key), recordedOrigin, endpoint.Affinity.LearnedTtlSeconds);
                    _ = RefreshAsync(endpoint.Identifier, key, recordedOrigin, endpoint.Affinity.LearnedTtlSeconds);
                }
                return true;
            }

            if (selection.LearnedOriginUnavailable)
            {
                SharedStateTelemetry.RecordAffinityLearnedHit(endpoint.Identifier, SharedStateTelemetry.LearnedOutcome.OriginUnavailable);
                _Logging?.Debug(_Header + "recorded origin " + recordedOrigin + " for endpoint " + endpoint.Identifier + " is unavailable; entry removed");
                await ForgetAsync(endpoint.Identifier, key, token).ConfigureAwait(false);
            }

            return false;
        }

        /// <summary>
        /// Learn from an origin response: when the response carries the endpoint's
        /// <see cref="AffinityPolicy.LearnFromResponseHeader"/>, record value to origin, unless the request was already
        /// routed to that origin by the same value (its time-to-live was started again then).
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
                Track(storeKey, originId, endpoint.Affinity.LearnedTtlSeconds);
                SharedStateTelemetry.RecordAffinityLearned(endpoint.Identifier);
                return true;
            }
            catch (SharedStateStoreException e) when (!token.IsCancellationRequested)
            {
                Warn("record", e);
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

        private void Track(string storeKey, string originId, int ttlSeconds)
        {
            LearnedSessionEntry entry = new LearnedSessionEntry(originId, _Clock().Ticks + TimeSpan.TicksPerSecond * Math.Max(1, ttlSeconds));
            if (_Sessions.ContainsKey(storeKey) || _Sessions.Count < _MaxTrackedSessions) _Sessions[storeKey] = entry;
        }

        private async Task RefreshAsync(string endpointId, string key, string originId, int ttlSeconds)
        {
            try
            {
                await _Store.SetAsync(SharedStateKeys.Affinity(endpointId, key), originId, TimeSpan.FromSeconds(ttlSeconds), CancellationToken.None).ConfigureAwait(false);
            }
            catch (SharedStateStoreException e)
            {
                Warn("refresh", e);
            }
        }

        private void Warn(string what, SharedStateStoreException e)
        {
            if (_Logging == null) return;
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _LastWarningTicks);
            if (now - last < TimeSpan.TicksPerMinute) return;
            if (Interlocked.CompareExchange(ref _LastWarningTicks, now, last) != last) return;
            // The exception names the store and operation only, never the key or value.
            _Logging.Warn(_Header + "learned affinity " + what + " failed (" + e.Message + "); requests use normal origin selection meanwhile");
        }

        #endregion
    }
}
