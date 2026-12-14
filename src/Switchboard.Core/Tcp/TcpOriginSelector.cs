#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Chooses origins for new TCP connections. A connection's origin is chosen once, when it opens: the eligible origins
    /// are put in the order the endpoint's load-balancing mode gives, and the relay tries them in that order until one
    /// accepts the connection (connect-time failover). Stateless apart from the endpoint's round-robin cursor; thread-safe.
    /// </summary>
    public static class TcpOriginSelector
    {
        #region Public-Methods

        /// <summary>
        /// Whether an origin may take a new TCP connection: its state owner (the <c>HealthFrom</c> source, or the origin
        /// itself) is healthy and not passively ejected, no drain applies to it (its own, its source's, or for a DNS
        /// instance its parent's), and its open TCP connections are below <c>MaxParallelRequests</c>, which caps
        /// connections for TCP origins. Connections already open are not affected. Thread-safe.
        /// </summary>
        /// <param name="origin">Origin; null returns false.</param>
        /// <param name="nowUtc">Current time (UTC).</param>
        /// <returns>True when a new connection may go to the origin.</returns>
        public static bool IsAvailableForNewConnections(OriginServer? origin, DateTime nowUtc)
        {
            if (origin == null) return false;
            if (origin.IsDraining) return false;

            OriginServer owner = origin.StateOwner;
            lock (owner.Lock)
            {
                if (!owner.Healthy) return false;
                if (owner.EjectedUntilUtc.HasValue && nowUtc < owner.EjectedUntilUtc.Value) return false;
            }

            return origin.TcpConnections < origin.MaxParallelRequests;
        }

        /// <summary>
        /// The origins a new connection on an endpoint may try, in the order to try them. Origins that are unknown, not
        /// of type <c>Tcp</c>, or not available (<see cref="IsAvailableForNewConnections"/>) are left out. An origin
        /// expanded from DNS stands for its instances. Order by mode: <c>RoundRobin</c> rotates the list one step per
        /// connection; <c>Random</c> shuffles it; <c>LeastConnections</c> sorts by open TCP connections, rotating among
        /// ties; <c>FirstAvailable</c> (7.4.0) keeps the endpoint's order. <c>Hash</c> needs a key and is treated as
        /// <c>RoundRobin</c> here; see <see cref="Candidates(TcpEndpoint, IReadOnlyList{OriginServer}, DateTime, Random, string)"/>.
        /// Any other mode is treated as <c>RoundRobin</c> (validation rejects it).
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="origins">Live origins; null is treated as none.</param>
        /// <param name="nowUtc">Current time (UTC).</param>
        /// <param name="random">Random source for <c>Random</c>; null uses <see cref="Random.Shared"/>.</param>
        /// <returns>Ordered candidates; empty when none is available. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpoint"/> is null.</exception>
        public static List<OriginServer> Candidates(TcpEndpoint endpoint, IReadOnlyList<OriginServer>? origins, DateTime nowUtc, Random? random = null)
        {
            return Candidates(endpoint, origins, nowUtc, random, null);
        }

        /// <summary>
        /// The origins a new connection on an endpoint may try, in the order to try them, as
        /// <see cref="Candidates(TcpEndpoint, IReadOnlyList{OriginServer}, DateTime, Random)"/>, with a hash key for the
        /// <c>Hash</c> mode (7.4.0): the candidates are ordered by weighted rendezvous score for the key (the TCP proxy passes
        /// the client address), so a client goes to the same origin while it is available and fails over to its next-ranked
        /// origin. Instances discovered from DNS SRV records are grouped by their record's priority (lowest first) and the
        /// mode orders each group; an origin that is not an SRV instance is in the first group.
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <param name="origins">Live origins; null is treated as none.</param>
        /// <param name="nowUtc">Current time (UTC).</param>
        /// <param name="random">Random source for <c>Random</c>; null uses <see cref="Random.Shared"/>.</param>
        /// <param name="hashKey">Key for the <c>Hash</c> mode; null or empty orders a <c>Hash</c> endpoint as <c>RoundRobin</c>.</param>
        /// <returns>Ordered candidates; empty when none is available. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpoint"/> is null.</exception>
        public static List<OriginServer> Candidates(TcpEndpoint endpoint, IReadOnlyList<OriginServer>? origins, DateTime nowUtc, Random? random, string? hashKey)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            List<OriginServer> eligible = new List<OriginServer>();
            if (origins == null || origins.Count == 0) return eligible;

            Dictionary<string, OriginServer> byId = new Dictionary<string, OriginServer>(StringComparer.Ordinal);
            foreach (OriginServer o in origins)
            {
                if (o != null && !String.IsNullOrEmpty(o.Identifier)) byId[o.Identifier] = o;
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in endpoint.OriginServers)
            {
                if (String.IsNullOrEmpty(id) || !seen.Add(id)) continue;
                if (!byId.TryGetValue(id, out OriginServer? origin)) continue;
                if (origin.Type != OriginTypeEnum.Tcp) continue;

                IReadOnlyList<OriginServer> instances = origin.Instances;
                if (instances.Count == 0)
                {
                    if (IsAvailableForNewConnections(origin, nowUtc)) eligible.Add(origin);
                    continue;
                }

                foreach (OriginServer instance in instances)
                {
                    if (IsAvailableForNewConnections(instance, nowUtc)) eligible.Add(instance);
                }
            }

            if (eligible.Count <= 1) return eligible;

            // SRV priority groups (7.4.0): lower record priorities are tried first. Without SRV instances there is one group.
            // The round-robin cursor advances once per connection, whatever the number of groups.
            LoadBalancingMode mode = endpoint.LoadBalancing;
            bool rotates = mode != LoadBalancingMode.Random && mode != LoadBalancingMode.FirstAvailable
                && !(mode == LoadBalancingMode.Hash && !String.IsNullOrEmpty(hashKey));
            int cursor = rotates ? endpoint.NextRoundRobin() : 0;

            int maxRank = eligible.Max(o => o.SrvPriorityRank);
            if (maxRank == 0) return Order(mode, eligible, random, hashKey, cursor);

            List<OriginServer> ordered = new List<OriginServer>(eligible.Count);
            foreach (IGrouping<int, OriginServer> group in eligible.GroupBy(o => o.SrvPriorityRank).OrderBy(g => g.Key))
                ordered.AddRange(Order(mode, group.ToList(), random, hashKey, cursor));
            return ordered;
        }

        /// <summary>
        /// Record the result of a connection attempt for passive health, as an HTTP request outcome is: a success clears
        /// the state owner's consecutive failures and any ejection; a failure counts toward its <c>MaxFailures</c>, and
        /// reaching it ejects the owner (and every origin that follows it) for <c>EjectionDurationMs</c>, doubled for a repeat
        /// ejection within <c>EjectionBackoffWindowMs</c> (up to <c>MaxEjectionDurationMs</c>). Thread-safe.
        /// </summary>
        /// <param name="origin">Origin attempted. Cannot be null.</param>
        /// <param name="success">True when the connection was established.</param>
        /// <param name="logging">Logging; may be null.</param>
        /// <param name="analytics">Analytics recorder for the <c>Ejections</c> and <c>BackoffDoublings</c> counters; may be null.</param>
        /// <returns>True when this failure ejected the owner.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="origin"/> is null.</exception>
        public static bool RecordConnectResult(OriginServer origin, bool success, LoggingModule? logging, Switchboard.Core.Analytics.AnalyticsRecorder? analytics = null)
        {
            ArgumentNullException.ThrowIfNull(origin);
            bool ejectedNow = false;
            bool backedOff = false;
            int ejectionMs = 0;
            OriginServer owner = origin.StateOwner;
            lock (owner.Lock)
            {
                ejectedNow = PassiveEjection.RecordOutcome(owner, !success, DateTime.UtcNow, out ejectionMs, out backedOff);
            }

            if (ejectedNow)
            {
                logging?.Warn("[TcpProxyService] origin " + owner.Identifier + " ejected from routing for " + ejectionMs
                    + "ms after " + owner.MaxFailures + " consecutive failures"
                    + (backedOff ? " (backoff: ejected again within " + owner.EjectionBackoffWindowMs + "ms of returning)" : "")
                    + (ReferenceEquals(owner, origin) ? "" : " (last failure on follower " + origin.Identifier + ")"));
                SwitchboardTelemetry.RecordEjection(owner.Identifier);
                string originKey = owner.Parent?.Identifier ?? owner.Identifier;
                analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.Ejections, null, null, null, originKey));
                if (backedOff)
                {
                    SwitchboardTelemetry.RecordEjectionBackoff(owner.Identifier);
                    analytics?.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(Switchboard.Core.Analytics.AnalyticsCounterNames.BackoffDoublings, null, null, null, originKey));
                }
            }

            return ejectedNow;
        }

        #endregion

        #region Private-Methods

        // Order one group of eligible origins by the endpoint's mode.
        private static List<OriginServer> Order(LoadBalancingMode mode, List<OriginServer> eligible, Random? random, string? hashKey, int cursor)
        {
            if (eligible.Count <= 1) return eligible;

            switch (mode)
            {
                case LoadBalancingMode.Random:
                    Random rng = random ?? Random.Shared;
                    for (int i = eligible.Count - 1; i > 0; i--)
                    {
                        int j = rng.Next(i + 1);
                        OriginServer swap = eligible[i];
                        eligible[i] = eligible[j];
                        eligible[j] = swap;
                    }
                    return eligible;

                case LoadBalancingMode.FirstAvailable:
                    return eligible;

                case LoadBalancingMode.Hash:
                    if (String.IsNullOrEmpty(hashKey)) return Rotate(eligible, cursor);
                    List<string> ids = eligible.Select(o => o.Identifier).ToList();
                    List<double> weights = eligible.Select(o => o.SrvWeightScale).ToList();
                    return RendezvousHasher.Rank(hashKey, ids, weights).Select(i => eligible[i]).ToList();

                case LoadBalancingMode.LeastConnections:
                    List<OriginServer> rotated = Rotate(eligible, cursor);
                    // OrderBy is stable, so origins with equal counts keep the rotated order and share new connections.
                    return rotated.OrderBy(o => o.TcpConnections).ToList();

                default:
                    return Rotate(eligible, cursor);
            }
        }

        private static List<OriginServer> Rotate(List<OriginServer> list, int cursor)
        {
            int start = cursor % list.Count;
            List<OriginServer> rotated = new List<OriginServer>(list.Count);
            for (int i = 0; i < list.Count; i++) rotated.Add(list[(start + i) % list.Count]);
            return rotated;
        }

        #endregion
    }
}
