#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.SharedState;

    /// <summary>
    /// Learned affinity in process (7.2.0), for hosts that end, revoke, or create sessions themselves:
    /// <see cref="SwitchboardDaemon.LearnedAffinity"/>. Look up, record, and forget the origin a session value
    /// (<see cref="AffinityPolicy.LearnFromResponseHeader"/> or <see cref="AffinityPolicy.KeySource"/>) routes to on an
    /// endpoint. Entries are the ones the gateway reads and writes: in the learned affinity store, keyed by the digest of
    /// the value (<see cref="SharedStateKeys.Affinity"/>), so a value recorded here routes a request that carries it, on
    /// every instance sharing the store, and an entry the gateway learned can be forgotten here. Leading and trailing
    /// white space of a value is ignored, as for values learned from a response header. Values are never logged. An
    /// endpoint is addressed by GUID or identifier, as the management API addresses it; an origin by GUID or identifier,
    /// and an instance expanded from DNS by its instance identifier (<c>origin@address</c>). Every member throws
    /// <see cref="InvalidOperationException"/> until the daemon has started (the store is attached at start). A store
    /// failure returns null or false and never throws. Thread safe.
    /// </summary>
    public sealed class SwitchboardLearnedAffinity
    {
        #region Public-Members

        /// <summary>
        /// Shortest time-to-live <see cref="RecordAsync"/> accepts: one second.
        /// </summary>
        public static readonly TimeSpan MinimumTtl = TimeSpan.FromSeconds(1);

        /// <summary>
        /// Longest time-to-live <see cref="RecordAsync"/> accepts: seven days (604800 seconds, the maximum of
        /// <see cref="AffinityPolicy.LearnedTtlSeconds"/>).
        /// </summary>
        public static readonly TimeSpan MaximumTtl = TimeSpan.FromSeconds(604800);

        #endregion

        #region Private-Members

        private const string _Header = "[SwitchboardLearnedAffinity] ";
        private readonly SwitchboardSettings _Settings;
        private readonly Func<LearnedAffinityService?> _Service;
        private readonly Func<LoggingModule?> _Logging;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Built by the daemon; hosts use <see cref="SwitchboardDaemon.LearnedAffinity"/>.
        /// </summary>
        /// <param name="settings">The live settings whose endpoints and origins are running. Cannot be null.</param>
        /// <param name="service">Returns the gateway's learned affinity service once the daemon has started, otherwise
        /// null. Cannot be null.</param>
        /// <param name="logging">Returns the current logging module; may return null. Cannot be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        internal SwitchboardLearnedAffinity(SwitchboardSettings settings, Func<LearnedAffinityService?> service, Func<LoggingModule?> logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Service = service ?? throw new ArgumentNullException(nameof(service));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The origin identifier recorded for a value on an endpoint (a DNS instance's own identifier), or null when
        /// nothing is recorded or the store failed. Reads the store only: unlike a proxied request it does not start the
        /// entry's time-to-live again.
        /// </summary>
        /// <param name="endpointId">GUID or identifier of an endpoint. Cannot be null or blank.</param>
        /// <param name="value">Session value, as a request carries it. Cannot be null or blank.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The origin identifier, or null.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="endpointId"/> or <paramref name="value"/> is null
        /// or blank.</exception>
        /// <exception cref="KeyNotFoundException">Thrown when no such endpoint is running.</exception>
        /// <exception cref="InvalidOperationException">Thrown before the daemon has started.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public async Task<string?> LookupAsync(string endpointId, string value, CancellationToken token = default)
        {
            LearnedAffinityService service = RequireService();
            string trimmed = RequireValue(value);
            ApiEndpoint endpoint = FindEndpoint(endpointId);
            try
            {
                return await service.LookupAsync(endpoint.Identifier, trimmed, token).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OperationCanceledException && token.IsCancellationRequested))
            {
                Failed("lookup", endpoint, e);
                return null;
            }
        }

        /// <summary>
        /// Record value to origin on an endpoint, as if the origin had issued the value in its
        /// <see cref="AffinityPolicy.LearnFromResponseHeader"/> response header: requests carrying the value then go to
        /// that origin while it is available, on every instance sharing the store. The entry lives for the endpoint's
        /// <see cref="AffinityPolicy.LearnedTtlSeconds"/>, or <paramref name="ttl"/> when given, and each request it routes
        /// starts that time-to-live again (the endpoint's <see cref="AffinityPolicy.LearnedTtlSeconds"/> from then on). An
        /// existing entry for the value is replaced. No entry ever names a draining origin.
        /// </summary>
        /// <param name="endpointId">GUID or identifier of an endpoint. Cannot be null or blank.</param>
        /// <param name="value">Session value, as a request carries it. Cannot be null or blank.</param>
        /// <param name="originId">GUID or identifier of one of the endpoint's origins, or the instance identifier of one of
        /// their instances expanded from DNS (an origin that has instances is addressed through them). Cannot be null or
        /// blank.</param>
        /// <param name="ttl">Time-to-live; null uses the endpoint's <see cref="AffinityPolicy.LearnedTtlSeconds"/>.
        /// Minimum is 1 second (<see cref="MinimumTtl"/>). Maximum is 7 days (<see cref="MaximumTtl"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the entry was recorded; false when the origin is draining or the store failed.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="endpointId"/>, <paramref name="value"/>, or
        /// <paramref name="originId"/> is null or blank.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="ttl"/> is outside the range.</exception>
        /// <exception cref="KeyNotFoundException">Thrown when no such endpoint is running, or the origin is not one of its
        /// origins (instances expanded from DNS allowed).</exception>
        /// <exception cref="InvalidOperationException">Thrown when the endpoint does not learn affinity (no
        /// <see cref="AffinityPolicy.LearnFromResponseHeader"/>), or before the daemon has started.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public async Task<bool> RecordAsync(string endpointId, string value, string originId, TimeSpan? ttl = null, CancellationToken token = default)
        {
            LearnedAffinityService service = RequireService();
            string trimmed = RequireValue(value);
            if (String.IsNullOrWhiteSpace(originId)) throw new ArgumentException("An origin GUID or identifier is required.", nameof(originId));
            if (ttl.HasValue && (ttl.Value < MinimumTtl || ttl.Value > MaximumTtl))
                throw new ArgumentOutOfRangeException(nameof(ttl), "The time-to-live must be from 1 second to 7 days.");
            ApiEndpoint endpoint = FindEndpoint(endpointId);
            if (!LearnedAffinityService.IsEnabled(endpoint))
                throw new InvalidOperationException("Endpoint '" + endpoint.Identifier + "' does not learn affinity (Affinity.LearnFromResponseHeader is not set).");
            OriginServer origin = FindOrigin(endpoint, originId);
            TimeSpan effective = ttl ?? TimeSpan.FromSeconds(endpoint.Affinity.LearnedTtlSeconds);
            token.ThrowIfCancellationRequested();

            if (origin.IsDraining)
            {
                _Logging()?.Debug(_Header + "entry not recorded for endpoint " + endpoint.Identifier + ": origin " + origin.Identifier + " is draining");
                return false;
            }

            try
            {
                bool recorded = await service.RecordAsync(endpoint, trimmed, origin.Identifier, effective, token).ConfigureAwait(false);
                if (recorded)
                    _Logging()?.Debug(_Header + "entry recorded for endpoint " + endpoint.Identifier + " to origin " + origin.Identifier + " for " + (int)Math.Ceiling(effective.TotalSeconds) + "s");
                return recorded;
            }
            catch (Exception e) when (!(e is OperationCanceledException && token.IsCancellationRequested))
            {
                Failed("record", endpoint, e);
                return false;
            }
        }

        /// <summary>
        /// Remove the entry for a value on an endpoint, on every instance sharing the store, as a proxied <c>DELETE</c>
        /// carrying the value does. Requests carrying the value are then balanced normally until an origin issues it
        /// again. This instance also stops counting the session.
        /// </summary>
        /// <param name="endpointId">GUID or identifier of an endpoint. Cannot be null or blank.</param>
        /// <param name="value">Session value, as a request carries it. Cannot be null or blank.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an entry was removed; false when there was none or the store failed.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="endpointId"/> or <paramref name="value"/> is null
        /// or blank.</exception>
        /// <exception cref="KeyNotFoundException">Thrown when no such endpoint is running.</exception>
        /// <exception cref="InvalidOperationException">Thrown before the daemon has started.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public async Task<bool> ForgetAsync(string endpointId, string value, CancellationToken token = default)
        {
            LearnedAffinityService service = RequireService();
            string trimmed = RequireValue(value);
            ApiEndpoint endpoint = FindEndpoint(endpointId);
            try
            {
                bool removed = await service.ForgetAsync(endpoint.Identifier, trimmed, token).ConfigureAwait(false);
                if (removed) _Logging()?.Debug(_Header + "entry removed for endpoint " + endpoint.Identifier);
                return removed;
            }
            catch (Exception e) when (!(e is OperationCanceledException && token.IsCancellationRequested))
            {
                Failed("remove", endpoint, e);
                return false;
            }
        }

        /// <summary>
        /// This instance's own learned sessions whose time-to-live has not ended, by origin identifier: the view of the
        /// <c>AffinitySessions</c> gauge (instances expanded from DNS are counted under their origin). Sessions recorded
        /// through <see cref="RecordAsync"/> on this instance are counted; sessions only another instance recorded or
        /// served are not. Reads memory only.
        /// </summary>
        /// <returns>Session counts by origin identifier. Never null.</returns>
        /// <exception cref="InvalidOperationException">Thrown before the daemon has started.</exception>
        public IReadOnlyDictionary<string, long> CountSessionsByOrigin()
        {
            LearnedAffinityService service = RequireService();
            return SwitchboardDaemon.AffinitySessionsByOrigin(service.CountSessionsByOrigin(), _Settings.Origins);
        }

        #endregion

        #region Private-Methods

        private LearnedAffinityService RequireService()
        {
            LearnedAffinityService? service = _Service();
            if (service == null) throw new InvalidOperationException("Learned affinity is available once the daemon has started (StartAsync).");
            return service;
        }

        private static string RequireValue(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("A session value is required.", nameof(value));
            return value.Trim();
        }

        // By identifier first, then by GUID (the deterministic GUID of the identifier, as the management API reports it).
        private ApiEndpoint FindEndpoint(string endpointId)
        {
            if (String.IsNullOrWhiteSpace(endpointId)) throw new ArgumentException("An endpoint GUID or identifier is required.", nameof(endpointId));
            List<ApiEndpoint> endpoints = _Settings.Endpoints?.ToList() ?? new List<ApiEndpoint>();
            ApiEndpoint? found = endpoints.FirstOrDefault(e => e != null && String.Equals(e.Identifier, endpointId, StringComparison.Ordinal));
            if (found == null && Guid.TryParse(endpointId, out Guid guid))
                found = endpoints.FirstOrDefault(e => e != null && !String.IsNullOrEmpty(e.Identifier) && DeterministicGuid.FromString(e.Identifier) == guid);
            if (found == null || String.IsNullOrEmpty(found.Identifier))
                throw new KeyNotFoundException("No endpoint '" + endpointId + "' is running.");
            return found;
        }

        // The origins learned affinity can route this endpoint to, as origin selection builds its candidates: each bound
        // HTTP origin, or its DNS instances when it has any.
        private OriginServer FindOrigin(ApiEndpoint endpoint, string originId)
        {
            bool isGuid = Guid.TryParse(originId, out Guid guid);
            List<OriginServer> origins = _Settings.Origins?.ToList() ?? new List<OriginServer>();
            bool namesExpandedParent = false;
            foreach (OriginBinding binding in OriginSelector.ResolveBindings(endpoint))
            {
                if (String.IsNullOrEmpty(binding.Identifier)) continue;
                OriginServer? bound = origins.FirstOrDefault(o => o != null && String.Equals(o.Identifier, binding.Identifier, StringComparison.Ordinal));
                if (bound == null || bound.Type != OriginTypeEnum.Http) continue;

                IReadOnlyList<OriginServer> instances = bound.Instances;
                if (instances.Count == 0)
                {
                    if (Matches(bound, originId, isGuid, guid)) return bound;
                    continue;
                }

                if (Matches(bound, originId, isGuid, guid)) namesExpandedParent = true;
                foreach (OriginServer instance in instances)
                    if (instance != null && Matches(instance, originId, isGuid, guid)) return instance;
            }

            if (namesExpandedParent)
                throw new KeyNotFoundException("Origin '" + originId + "' of endpoint '" + endpoint.Identifier + "' is expanded from DNS; record one of its instances (origin@address).");
            throw new KeyNotFoundException("Origin '" + originId + "' is not one of the origins of endpoint '" + endpoint.Identifier + "'.");
        }

        private static bool Matches(OriginServer origin, string value, bool isGuid, Guid guid)
        {
            if (String.IsNullOrEmpty(origin.Identifier)) return false;
            if (String.Equals(origin.Identifier, value, StringComparison.Ordinal)) return true;
            return isGuid && DeterministicGuid.FromString(origin.Identifier) == guid;
        }

        // Anything other than the store's own failures (which the service warns about) is logged by type only: a host
        // store's message could carry anything. The value never appears.
        private void Failed(string what, ApiEndpoint endpoint, Exception e)
        {
            _Logging()?.Warn(_Header + "learned affinity " + what + " for endpoint " + endpoint.Identifier + " failed (" + e.GetType().Name + ")");
        }

        #endregion
    }
}
