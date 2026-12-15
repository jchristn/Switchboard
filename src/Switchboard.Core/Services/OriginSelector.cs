#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;

    /// <summary>
    /// Selects an origin server for a request according to an endpoint's load-balancing configuration.
    /// The selection is a layered pipeline, applied in order: (0) explicit pinning rules, (0b) the origin recorded by learned affinity, (1) canary header
    /// match, (2) availability filtering (healthy, not passively ejected, not draining, not already tried this
    /// request; an origin expanded from DNS contributes one candidate per instance), (2b) a cookie naming a draining
    /// origin within <c>Affinity.DrainTimeoutMs</c> of its drain's start, (3) priority tiering (lowest priority number wins; higher tiers are backups), (4) cookie
    /// affinity (a signed cookie naming an origin in the active tier), (5) sticky-session affinity via
    /// weighted rendezvous hashing when enabled, and finally (6) the base load-balancing mode (since 7.4.0 including
    /// <c>Hash</c>, weighted rendezvous hashing of the endpoint's <c>LoadBalancingKey</c>, and <c>FirstAvailable</c>).
    /// Instances discovered from DNS SRV records order tiers by their record's priority after the binding's priority,
    /// and scale the binding's weight by their record's weight.
    /// The class is pure and side-effect free apart from advancing the endpoint's round-robin cursor;
    /// callers hold <c>endpoint.Lock</c> around a call so that cursor advance is serialized.
    /// </summary>
    public static class OriginSelector
    {
        #region Public-Members

        /// <summary>
        /// Minimum effective-weight fraction applied during slow start so a warming origin still receives
        /// some traffic rather than none. Default is 0.1. Minimum is 0.0. Maximum is 1.0. Values are clamped.
        /// </summary>
        public static double SlowStartFloor
        {
            get => _SlowStartFloor;
            set
            {
                if (value < 0.0) value = 0.0;
                if (value > 1.0) value = 1.0;
                _SlowStartFloor = value;
            }
        }

        #endregion

        #region Private-Members

        private static double _SlowStartFloor = 0.1;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Select an origin server for a request, or null when no origin is available.
        /// </summary>
        /// <param name="endpoint">Endpoint whose origins and load-balancing configuration are used. Cannot be null.</param>
        /// <param name="allOrigins">All configured runtime origins; the endpoint's origins are resolved from this list. Cannot be null.</param>
        /// <param name="clientIp">Client IP address used as the default sticky-session key. May be null.</param>
        /// <param name="headers">Request headers used for canary matching and header-based stickiness. May be null.</param>
        /// <param name="exclude">Origin identifiers to exclude (for example, origins already tried during retries). May be null.</param>
        /// <param name="rng">Random source for random/weighted/two-choice modes. Cannot be null.</param>
        /// <param name="nowUtc">Current UTC time, used for slow-start and ejection calculations.</param>
        /// <returns>The selected origin, or null when none is available.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpoint"/>, <paramref name="allOrigins"/>, or <paramref name="rng"/> is null.</exception>
        public static OriginServer? Select(
            ApiEndpoint endpoint,
            List<OriginServer> allOrigins,
            string? clientIp,
            NameValueCollection? headers,
            ISet<string>? exclude,
            Random rng,
            DateTime nowUtc)
        {
            RequestFacts facts = new RequestFacts { ClientIp = clientIp, PeerIp = clientIp, Headers = headers! };
            return SelectOrigin(endpoint, allOrigins, facts, null, exclude, rng, nowUtc).Origin;
        }

        /// <summary>
        /// Select an origin server for a request using the full pipeline, including pinning rules, cookie
        /// affinity, and configurable affinity key sources.
        /// </summary>
        /// <param name="endpoint">Endpoint whose origins and load-balancing configuration are used. Cannot be null.</param>
        /// <param name="allOrigins">All configured runtime origins. Cannot be null.</param>
        /// <param name="facts">Request facts used for pinning, canary, and affinity keys. May be null.</param>
        /// <param name="cookieOriginId">Origin named by a verified affinity cookie. May be null.</param>
        /// <param name="exclude">Origin identifiers to exclude. May be null.</param>
        /// <param name="rng">Random source. Cannot be null.</param>
        /// <param name="nowUtc">Current UTC time.</param>
        /// <returns>Selection result; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpoint"/>, <paramref name="allOrigins"/>, or <paramref name="rng"/> is null.</exception>
        public static OriginSelection SelectOrigin(
            ApiEndpoint endpoint,
            List<OriginServer> allOrigins,
            RequestFacts? facts,
            string? cookieOriginId,
            ISet<string>? exclude,
            Random rng,
            DateTime nowUtc)
        {
            return SelectOrigin(endpoint, allOrigins, facts, cookieOriginId, null, exclude, rng, nowUtc);
        }

        /// <summary>
        /// Select an origin server for a request using the full pipeline, including an origin recorded by learned
        /// affinity (<c>Affinity.LearnFromResponseHeader</c>). The learned origin is selected right after pinning
        /// rules, ahead of canary, priority, cookie, and rendezvous selection, while it is available; otherwise
        /// <see cref="OriginSelection.LearnedOriginUnavailable"/> is set and selection continues as usual.
        /// </summary>
        /// <param name="endpoint">Endpoint whose origins and load-balancing configuration are used. Cannot be null.</param>
        /// <param name="allOrigins">All configured runtime origins. Cannot be null.</param>
        /// <param name="facts">Request facts used for pinning, canary, and affinity keys. May be null.</param>
        /// <param name="cookieOriginId">Origin named by a verified affinity cookie. May be null.</param>
        /// <param name="learnedOriginId">Origin recorded for the request's learned affinity key. May be null.</param>
        /// <param name="exclude">Origin identifiers to exclude. May be null.</param>
        /// <param name="rng">Random source. Cannot be null.</param>
        /// <param name="nowUtc">Current UTC time.</param>
        /// <returns>Selection result; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpoint"/>, <paramref name="allOrigins"/>, or <paramref name="rng"/> is null.</exception>
        public static OriginSelection SelectOrigin(
            ApiEndpoint endpoint,
            List<OriginServer> allOrigins,
            RequestFacts? facts,
            string? cookieOriginId,
            string? learnedOriginId,
            ISet<string>? exclude,
            Random rng,
            DateTime nowUtc)
        {
            if (endpoint == null) throw new ArgumentNullException(nameof(endpoint));
            if (allOrigins == null) throw new ArgumentNullException(nameof(allOrigins));
            if (rng == null) throw new ArgumentNullException(nameof(rng));

            OriginSelection result = new OriginSelection();
            NameValueCollection? headers = facts?.Headers;

            Dictionary<string, OriginServer> originsById = new Dictionary<string, OriginServer>(StringComparer.Ordinal);
            foreach (OriginServer origin in allOrigins)
                if (origin != null && !String.IsNullOrEmpty(origin.Identifier)) originsById[origin.Identifier] = origin;

            List<OriginBinding> bindings = ResolveBindings(endpoint);

            // Restrict to bindings that resolve to a known origin and are not explicitly excluded. An origin
            // expanded from DNS (D1) stands for its instances: each one gets a copy of the binding (weight,
            // priority, canary), so instances are peers in every step below, including rendezvous hashing.
            List<OriginBinding> candidates = new List<OriginBinding>();
            foreach (OriginBinding binding in bindings)
            {
                if (String.IsNullOrEmpty(binding.Identifier)) continue;
                if (!originsById.TryGetValue(binding.Identifier, out OriginServer? bound)) continue;
                // HTTP endpoints take only Http origins; validation reports the mismatch, routing skips it.
                if (bound.Type != OriginTypeEnum.Http) continue;

                IReadOnlyList<OriginServer> instances = bound.Instances;
                if (instances.Count == 0)
                {
                    if (exclude != null && exclude.Contains(binding.Identifier)) continue;
                    candidates.Add(binding);
                    continue;
                }

                foreach (OriginServer instance in instances)
                {
                    if (instance == null || String.IsNullOrEmpty(instance.Identifier)) continue;
                    if (exclude != null && exclude.Contains(instance.Identifier)) continue;
                    originsById[instance.Identifier] = instance;
                    // An instance discovered from DNS SRV (7.4.0) carries its record's priority as a rank below the binding's
                    // priority, and its record's weight as a factor on the binding's weight.
                    candidates.Add(new OriginBinding(instance.Identifier)
                    {
                        Weight = binding.Weight,
                        Priority = binding.Priority,
                        CanaryHeader = binding.CanaryHeader,
                        CanaryValue = binding.CanaryValue,
                        SubPriority = instance.SrvPriorityRank,
                        WeightScale = instance.SrvWeightScale
                    });
                }
            }

            // (0) Explicit pinning rules: the first rule whose key value is listed decides. A rule naming an expanded
            // origin matches any of its instances; a draining origin is unavailable, so a Reject rule answers 503.
            PinningRule? rule = FindPinningRule(endpoint, facts);
            if (rule != null)
            {
                result.MatchedRule = rule;
                List<OriginBinding> targets = candidates
                    .Where(b => String.Equals(b.Identifier, rule.Origin, StringComparison.Ordinal)
                        || String.Equals(originsById[b.Identifier].Parent?.Identifier, rule.Origin, StringComparison.Ordinal))
                    .Where(b => IsAvailable(originsById[b.Identifier], b, nowUtc))
                    .ToList();
                if (targets.Count > 0)
                {
                    OriginBinding target = targets.Count == 1 ? targets[0] : SelectByMode(endpoint, targets, originsById, facts, rng, nowUtc);
                    result.Origin = originsById[target.Identifier];
                    result.Reason = SelectionReasonEnum.Pinned;
                    return result;
                }

                if (rule.Fallback == PinningFallbackEnum.Reject)
                {
                    result.Rejected = true;
                    return result;
                }
            }

            // (0b) Learned affinity: the origin recorded for the request's learned key, while it is available. It runs
            // ahead of priority tiers, because the state behind the key (an MCP session, for example) lives only there.
            // A draining origin keeps its recorded sessions until Affinity.DrainTimeoutMs from the drain's start (D23).
            if (!String.IsNullOrEmpty(learnedOriginId))
            {
                OriginBinding? learned = candidates.FirstOrDefault(b => String.Equals(b.Identifier, learnedOriginId, StringComparison.Ordinal));
                if (learned != null && IsAvailableForPin(originsById[learned.Identifier], learned, endpoint.Affinity.DrainTimeoutMs, nowUtc))
                {
                    result.Origin = originsById[learned.Identifier];
                    result.Reason = SelectionReasonEnum.Learned;
                    return result;
                }
                result.LearnedOriginUnavailable = true;
            }

            // (1) Canary header match: if any candidate declares a header match that the request satisfies,
            // and at least one such origin is available, restrict routing to the matching origins.
            List<OriginBinding> canaryMatches = candidates
                .Where(b => CanaryMatches(b, headers))
                .ToList();
            bool canary = false;
            if (canaryMatches.Count > 0 && canaryMatches.Any(b => IsAvailable(originsById[b.Identifier], b, nowUtc)))
            {
                candidates = canaryMatches;
                canary = true;
            }

            // (2) Availability filter.
            List<OriginBinding> available = candidates
                .Where(b => IsAvailable(originsById[b.Identifier], b, nowUtc))
                .ToList();

            // (2b) A cookie naming a draining origin keeps the client there until Affinity.DrainTimeoutMs from the
            // drain's start (D23), when that origin would otherwise be in the active priority tier. Draining origins
            // are not in the tier, so no other request is sent to them and no new cookie names them.
            if (!String.IsNullOrEmpty(cookieOriginId))
            {
                OriginBinding? drainingPin = candidates.FirstOrDefault(b =>
                    String.Equals(b.Identifier, cookieOriginId, StringComparison.Ordinal) && originsById[b.Identifier].IsDraining);
                if (drainingPin != null
                    && IsAvailableForPin(originsById[drainingPin.Identifier], drainingPin, endpoint.Affinity.DrainTimeoutMs, nowUtc)
                    && (available.Count == 0 || TierKey(drainingPin) <= available.Min(b => TierKey(b))))
                {
                    result.Origin = originsById[drainingPin.Identifier];
                    result.Reason = SelectionReasonEnum.Cookie;
                    return result;
                }
            }

            if (available.Count == 0) return result;

            // (3) Priority tier: keep only the lowest priority number present (then the lowest SRV priority rank, 7.4.0).
            long minPriority = available.Min(b => TierKey(b));
            List<OriginBinding> tier = available.Where(b => TierKey(b) == minPriority).ToList();
            if (tier.Count == 1)
            {
                result.Origin = originsById[tier[0].Identifier];
                result.Reason = canary ? SelectionReasonEnum.Canary : SelectionReasonEnum.LoadBalancer;
                return result;
            }

            // (4) Cookie affinity: a verified cookie naming an origin in the active tier wins.
            if (!String.IsNullOrEmpty(cookieOriginId))
            {
                OriginBinding? fromCookie = tier.FirstOrDefault(b => String.Equals(b.Identifier, cookieOriginId, StringComparison.Ordinal));
                if (fromCookie != null)
                {
                    result.Origin = originsById[fromCookie.Identifier];
                    result.Reason = SelectionReasonEnum.Cookie;
                    return result;
                }
            }

            // (5) Sticky session affinity via weighted rendezvous hashing.
            if (endpoint.StickySessionEnabled)
            {
                string? stickyKey = ResolveStickyKey(endpoint, facts);
                if (!String.IsNullOrEmpty(stickyKey))
                {
                    OriginBinding sticky = RendezvousPick(tier, originsById, stickyKey, nowUtc);
                    result.Origin = originsById[sticky.Identifier];
                    result.Reason = SelectionReasonEnum.Sticky;
                    return result;
                }
            }

            // (6) Base load-balancing mode.
            OriginBinding chosen = SelectByMode(endpoint, tier, originsById, facts, rng, nowUtc);
            result.Origin = originsById[chosen.Identifier];
            result.Reason = canary ? SelectionReasonEnum.Canary : SelectionReasonEnum.LoadBalancer;
            return result;
        }

        /// <summary>
        /// Resolve the sticky-session key for a request: the configured affinity key source when set
        /// (falling back to the client IP when it yields nothing), otherwise the legacy behavior (the
        /// <c>StickySessionHeader</c> value when configured, else the client IP).
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="facts">Request facts. May be null.</param>
        /// <returns>The key, or null when none is available.</returns>
        /// <exception cref="ArgumentNullException">Thrown when endpoint is null.</exception>
        public static string? ResolveStickyKey(ApiEndpoint endpoint, RequestFacts? facts)
        {
            ArgumentNullException.ThrowIfNull(endpoint);

            if (endpoint.Affinity.KeySource.HasValue)
                return RequestKeyResolver.ResolveOrClientIp(facts, endpoint.Affinity.KeySource.Value, endpoint.Affinity.KeyName);

            if (!String.IsNullOrEmpty(endpoint.StickySessionHeader))
            {
                string? headerValue = facts?.Headers.Get(endpoint.StickySessionHeader);
                if (!String.IsNullOrEmpty(headerValue)) return headerValue;
                return null;
            }

            return String.IsNullOrEmpty(facts?.ClientIp) ? null : facts!.ClientIp;
        }

        /// <summary>
        /// Resolve the key the <see cref="LoadBalancingMode.Hash"/> mode hashes for a request (7.4.0): the value read from the
        /// endpoint's <c>LoadBalancingKey.KeySource</c> and <c>KeyName</c>. Unlike the sticky key, there is no client IP
        /// fallback; a request without the key is balanced by <c>LoadBalancingKey.Fallback</c>.
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="facts">Request facts. May be null (returns null).</param>
        /// <returns>The key, or null when the request has none.</returns>
        /// <exception cref="ArgumentNullException">Thrown when endpoint is null.</exception>
        public static string? ResolveHashKey(ApiEndpoint endpoint, RequestFacts? facts)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            LoadBalancingKeyPolicy policy = endpoint.LoadBalancingKey;
            if (policy.KeySource == RequestKeySourceEnum.Global) return null;
            return RequestKeyResolver.Resolve(facts, policy.KeySource, policy.KeyName);
        }

        /// <summary>
        /// Find the first enabled pinning rule whose key value is listed.
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="facts">Request facts. May be null (returns null).</param>
        /// <returns>The matching rule, or null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when endpoint is null.</exception>
        public static PinningRule? FindPinningRule(ApiEndpoint endpoint, RequestFacts? facts)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            if (facts == null || endpoint.PinningRules.Count == 0) return null;

            foreach (PinningRule rule in endpoint.PinningRules)
            {
                if (rule == null || !rule.Enabled || rule.Values.Count == 0) continue;
                string? key = RequestKeyResolver.Resolve(facts, rule.KeySource, rule.KeyName);
                if (key == null) continue;
                if (rule.Values.Contains(key, StringComparer.Ordinal)) return rule;
            }

            return null;
        }

        #endregion

        #region Internal-Methods

        // The endpoint's origin bindings: OriginBindings when set, otherwise OriginServers as default bindings. Also used
        // by SwitchboardLearnedAffinity to check that a recorded origin is one this endpoint can select.
        internal static List<OriginBinding> ResolveBindings(ApiEndpoint endpoint)
        {
            if (endpoint.OriginBindings != null && endpoint.OriginBindings.Count > 0)
                return endpoint.OriginBindings;

            List<OriginBinding> defaults = new List<OriginBinding>();
            if (endpoint.OriginServers != null)
            {
                foreach (string identifier in endpoint.OriginServers)
                    if (!String.IsNullOrEmpty(identifier)) defaults.Add(new OriginBinding(identifier));
            }
            return defaults;
        }

        #endregion

        #region Private-Methods

        // The order of priority tiers: the binding's priority, then (for SRV instances) the rank of the SRV priority.
        private static long TierKey(OriginBinding binding)
        {
            return ((long)binding.Priority << 32) | (uint)binding.SubPriority;
        }

        private static bool CanaryMatches(OriginBinding binding, NameValueCollection? headers)
        {
            if (String.IsNullOrEmpty(binding.CanaryHeader) || binding.CanaryValue == null) return false;
            if (headers == null) return false;
            string? value = headers.Get(binding.CanaryHeader);
            return value != null && String.Equals(value, binding.CanaryValue, StringComparison.Ordinal);
        }

        private static bool IsAvailable(OriginServer origin, OriginBinding binding, DateTime nowUtc)
        {
            if (binding.Weight <= 0) return false;

            // A draining origin (its own drain, its HealthFrom source's, or its expanded parent's) takes no new
            // requests; requests in flight are not affected. Affinity pins use IsAvailableForPin instead (D23).
            if (origin.IsDraining) return false;

            return IsUpAndNotEjected(origin, nowUtc);
        }

        // Availability for a request pinned to the origin by learned affinity or an affinity cookie (D23): as
        // IsAvailable, except that a draining origin stays available until drainTimeoutMs after its drain started. A
        // drain started with a deadline (7.2.0, OriginDrainOptions.DeadlineMs) uses that deadline instead.
        private static bool IsAvailableForPin(OriginServer origin, OriginBinding binding, int drainTimeoutMs, DateTime nowUtc)
        {
            if (binding.Weight <= 0) return false;

            OriginServer? source = origin.DrainSource;
            if (source != null)
            {
                drainTimeoutMs = source.DrainDeadlineMs ?? drainTimeoutMs;
                DateTime? started = source.DrainStartedUtc;
                if (!started.HasValue || drainTimeoutMs <= 0) return false;
                if (nowUtc >= started.Value.AddMilliseconds(drainTimeoutMs)) return false;
            }

            return IsUpAndNotEjected(origin, nowUtc);
        }

        // 7.4.1: whether a request may still be sent to the origin chosen for it. Called after the request was counted in the
        // origin's InFlightRequests: a drain that started between the selection and the count is seen here, so a drain that
        // reports no requests in flight gets none afterwards. A learned or cookie pin stays valid until the drain's deadline.
        internal static bool MayStart(OriginServer origin, SelectionReasonEnum reason, int drainTimeoutMs, DateTime nowUtc)
        {
            OriginServer? source = origin.DrainSource;
            if (source == null) return true;
            if (reason != SelectionReasonEnum.Learned && reason != SelectionReasonEnum.Cookie) return false;
            drainTimeoutMs = source.DrainDeadlineMs ?? drainTimeoutMs;
            DateTime? started = source.DrainStartedUtc;
            return started.HasValue && drainTimeoutMs > 0 && nowUtc < started.Value.AddMilliseconds(drainTimeoutMs);
        }

        // 7.4.0: whether a response rule may forward to an origin (or one of its DNS or SRV instances): not draining, up,
        // and not ejected. The origin, or the first available instance of an expanded origin; null when none.
        internal static OriginServer? AvailableForwardTarget(OriginServer origin, DateTime nowUtc)
        {
            IReadOnlyList<OriginServer> instances = origin.Instances;
            if (instances.Count > 0)
            {
                foreach (OriginServer instance in instances)
                    if (instance != null && !instance.IsDraining && IsUpAndNotEjected(instance, nowUtc)) return instance;
                return null;
            }
            return !origin.IsDraining && IsUpAndNotEjected(origin, nowUtc) ? origin : null;
        }

        private static bool IsUpAndNotEjected(OriginServer origin, DateTime nowUtc)
        {
            // Health and passive ejection belong to the state owner: the HealthFrom source, or the origin itself.
            OriginServer owner = origin.StateOwner;
            lock (owner.Lock)
            {
                if (!owner.Healthy) return false;
                if (owner.EjectedUntilUtc.HasValue && nowUtc < owner.EjectedUntilUtc.Value) return false;
            }
            return true;
        }

        // Effective weight = configured weight scaled by the slow-start ramp factor. Never returns less
        // than a small positive value for an available origin so it remains selectable.
        private static double EffectiveWeight(OriginServer origin, OriginBinding binding, DateTime nowUtc)
        {
            double factor = SlowStartFactor(origin, nowUtc);
            double weight = binding.Weight * binding.WeightScale * factor;
            if (weight < 0.0001) weight = 0.0001;
            return weight;
        }

        private static double SlowStartFactor(OriginServer origin, DateTime nowUtc)
        {
            int slowStartMs = origin.SlowStartMs;
            DateTime? lastHealthy;
            OriginServer owner = origin.StateOwner;
            lock (owner.Lock)
            {
                // Slow start runs from the later of becoming healthy and an early return from passive ejection.
                lastHealthy = owner.LastHealthyUtc;
                if (owner.EjectionReturnedUtc.HasValue && (!lastHealthy.HasValue || owner.EjectionReturnedUtc.Value > lastHealthy.Value))
                    lastHealthy = owner.EjectionReturnedUtc;
            }

            if (slowStartMs <= 0 || !lastHealthy.HasValue) return 1.0;

            double elapsed = (nowUtc - lastHealthy.Value).TotalMilliseconds;
            if (elapsed >= slowStartMs) return 1.0;
            if (elapsed <= 0) return SlowStartFloor;

            double fraction = elapsed / slowStartMs;
            if (fraction < SlowStartFloor) fraction = SlowStartFloor;
            return fraction;
        }

        private static int Load(OriginServer origin)
        {
            return System.Threading.Volatile.Read(ref origin.ActiveRequests)
                + System.Threading.Volatile.Read(ref origin.PendingRequests);
        }

        private static OriginBinding SelectByMode(
            ApiEndpoint endpoint,
            List<OriginBinding> tier,
            Dictionary<string, OriginServer> originsById,
            RequestFacts? facts,
            Random rng,
            DateTime nowUtc)
        {
            return SelectByMode(endpoint, endpoint.LoadBalancing, tier, originsById, facts, rng, nowUtc);
        }

        private static OriginBinding SelectByMode(
            ApiEndpoint endpoint,
            LoadBalancingMode mode,
            List<OriginBinding> tier,
            Dictionary<string, OriginServer> originsById,
            RequestFacts? facts,
            Random rng,
            DateTime nowUtc)
        {
            switch (mode)
            {
                case LoadBalancingMode.Random:
                    return tier[rng.Next(0, tier.Count)];

                case LoadBalancingMode.RoundRobin:
                    int index = endpoint.RoundRobinIndex % tier.Count;
                    if (index < 0) index = 0;
                    endpoint.RoundRobinIndex = index + 1;
                    return tier[index];

                case LoadBalancingMode.Weighted:
                    return WeightedPick(tier, originsById, rng.NextDouble(), nowUtc);

                case LoadBalancingMode.LeastConnections:
                    return LeastLoadedPick(tier, originsById, nowUtc);

                case LoadBalancingMode.PowerOfTwoChoices:
                    return PowerOfTwoPick(tier, originsById, rng, nowUtc);

                case LoadBalancingMode.LatencyBased:
                    return LowestLatencyPick(tier, originsById, rng, nowUtc);

                case LoadBalancingMode.FirstAvailable:
                    // The tier keeps the endpoint's binding order (instances in their own order), so the first is the
                    // first available origin in configuration order.
                    return tier[0];

                case LoadBalancingMode.Hash:
                    // 7.4.0: weighted rendezvous hashing of the endpoint's LoadBalancingKey over the active tier. An
                    // origin that left the tier (unhealthy, ejected, draining) is simply absent, so its keys go to their
                    // next-ranked origin and every other key stays. No key: the fallback mode (never Hash itself).
                    LoadBalancingKeyPolicy keyPolicy = endpoint.LoadBalancingKey;
                    string? hashKey = ResolveHashKey(endpoint, facts);
                    if (hashKey != null) return RendezvousPick(tier, originsById, hashKey, nowUtc);
                    LoadBalancingMode fallback = keyPolicy.Fallback == LoadBalancingMode.Hash ? LoadBalancingMode.RoundRobin : keyPolicy.Fallback;
                    return SelectByMode(endpoint, fallback, tier, originsById, facts, rng, nowUtc);

                default:
                    return tier[rng.Next(0, tier.Count)];
            }
        }

        // Pick using a draw in [0,1): scale by total effective weight and walk the cumulative distribution.
        private static OriginBinding WeightedPick(
            List<OriginBinding> tier,
            Dictionary<string, OriginServer> originsById,
            double draw,
            DateTime nowUtc)
        {
            double total = 0.0;
            foreach (OriginBinding binding in tier)
                total += EffectiveWeight(originsById[binding.Identifier], binding, nowUtc);

            double target = draw * total;
            double cumulative = 0.0;
            foreach (OriginBinding binding in tier)
            {
                cumulative += EffectiveWeight(originsById[binding.Identifier], binding, nowUtc);
                if (target < cumulative) return binding;
            }
            return tier[tier.Count - 1];
        }

        private static OriginBinding LeastLoadedPick(
            List<OriginBinding> tier,
            Dictionary<string, OriginServer> originsById,
            DateTime nowUtc)
        {
            OriginBinding best = tier[0];
            double bestScore = Load(originsById[best.Identifier]) / EffectiveWeight(originsById[best.Identifier], best, nowUtc);
            for (int i = 1; i < tier.Count; i++)
            {
                OriginServer origin = originsById[tier[i].Identifier];
                double score = Load(origin) / EffectiveWeight(origin, tier[i], nowUtc);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = tier[i];
                }
            }
            return best;
        }

        private static OriginBinding PowerOfTwoPick(
            List<OriginBinding> tier,
            Dictionary<string, OriginServer> originsById,
            Random rng,
            DateTime nowUtc)
        {
            if (tier.Count == 1) return tier[0];

            int first = rng.Next(0, tier.Count);
            int second = rng.Next(0, tier.Count - 1);
            if (second >= first) second++;

            OriginBinding a = tier[first];
            OriginBinding b = tier[second];
            double scoreA = Load(originsById[a.Identifier]) / EffectiveWeight(originsById[a.Identifier], a, nowUtc);
            double scoreB = Load(originsById[b.Identifier]) / EffectiveWeight(originsById[b.Identifier], b, nowUtc);
            return scoreA <= scoreB ? a : b;
        }

        // Prefer origins with no latency sample yet (so they gather data); otherwise pick the lowest EWMA.
        private static OriginBinding LowestLatencyPick(
            List<OriginBinding> tier,
            Dictionary<string, OriginServer> originsById,
            Random rng,
            DateTime nowUtc)
        {
            List<OriginBinding> unsampled = new List<OriginBinding>();
            foreach (OriginBinding binding in tier)
            {
                OriginServer origin = originsById[binding.Identifier];
                bool hasSample;
                lock (origin.Lock) { hasSample = origin.HasLatencySample; }
                if (!hasSample) unsampled.Add(binding);
            }
            if (unsampled.Count > 0) return unsampled[rng.Next(0, unsampled.Count)];

            OriginBinding best = tier[0];
            double bestLatency = ReadEwma(originsById[best.Identifier]);
            for (int i = 1; i < tier.Count; i++)
            {
                double latency = ReadEwma(originsById[tier[i].Identifier]);
                if (latency < bestLatency)
                {
                    bestLatency = latency;
                    best = tier[i];
                }
            }
            return best;
        }

        private static double ReadEwma(OriginServer origin)
        {
            lock (origin.Lock) { return origin.EwmaLatencyMs; }
        }

        // Weighted rendezvous pick: stable across processes, and removing or ramping one origin only
        // moves the keys that origin owned.
        private static OriginBinding RendezvousPick(
            List<OriginBinding> tier,
            Dictionary<string, OriginServer> originsById,
            string key,
            DateTime nowUtc)
        {
            List<string> ids = new List<string>(tier.Count);
            List<double> weights = new List<double>(tier.Count);
            foreach (OriginBinding binding in tier)
            {
                ids.Add(binding.Identifier);
                weights.Add(EffectiveWeight(originsById[binding.Identifier], binding, nowUtc));
            }
            int index = RendezvousHasher.Pick(key, ids, weights);
            return index < 0 ? tier[0] : tier[index];
        }

        #endregion
    }
}
