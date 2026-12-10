#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Drain state and in-flight work of an origin, returned by <c>GET</c>, <c>POST .../drain</c>, and
    /// <c>POST .../undrain</c> on <c>/origins/{id}/drain</c>. Counts are this Switchboard instance's own; other
    /// instances sharing the database report theirs. A snapshot; not thread-safe.
    /// </summary>
    public class OriginDrainStatus
    {
        #region Public-Members

        /// <summary>
        /// Origin identifier, or <c>origin@address</c> for an instance expanded from DNS.
        /// </summary>
        public string Identifier { get; set; } = "";

        /// <summary>
        /// GUID derived from the identifier, as used in <c>/origins/{guid}</c>.
        /// </summary>
        public Guid GUID { get; set; } = Guid.Empty;

        /// <summary>
        /// For an instance expanded from DNS, the configured origin it belongs to; null otherwise.
        /// </summary>
        public string? Parent { get; set; } = null;

        /// <summary>
        /// For an instance expanded from DNS, its address; null otherwise.
        /// </summary>
        public string? Address { get; set; } = null;

        /// <summary>
        /// True when the origin takes no new requests because a drain applies to it: its own, its <c>HealthFrom</c>
        /// source's, or its expanded parent's.
        /// </summary>
        public bool Draining { get; set; } = false;

        /// <summary>
        /// True when this origin itself was drained (through the API or, for an instance, because its address left
        /// DNS), as opposed to draining with its source or parent.
        /// </summary>
        public bool DrainedDirectly { get; set; } = false;

        /// <summary>
        /// Identifier of the origin whose drain applies, when it is not this origin (the <c>HealthFrom</c> source
        /// or the expanded parent); null otherwise.
        /// </summary>
        public string? DrainSource { get; set; } = null;

        /// <summary>
        /// When the drain that applies started (UTC); null when not draining.
        /// </summary>
        public DateTime? DrainStartedUtc { get; set; } = null;

        /// <summary>
        /// For an instance whose address left DNS, true; it is removed once idle.
        /// </summary>
        public bool AddressRemoved { get; set; } = false;

        /// <summary>
        /// HTTP requests (and WebSocket tunnels) in flight on this Switchboard instance to this origin, its expanded
        /// instances, and every origin that drains with it (its <c>HealthFrom</c> followers and their instances).
        /// </summary>
        public long InFlightRequests { get; set; } = 0;

        /// <summary>
        /// Open TCP connections over the same set of origins as <see cref="InFlightRequests"/>. Always 0 until the
        /// TCP proxy reports connections.
        /// </summary>
        public long TcpConnections { get; set; } = 0;

        /// <summary>
        /// Open WebSocket connections (byte-relayed tunnels and intercepted connections) on this Switchboard instance over
        /// the same set of origins as <see cref="InFlightRequests"/>, which counts them too (7.2.0).
        /// </summary>
        public long WebSocketConnections { get; set; } = 0;

        /// <summary>
        /// The deadline of the drain that applies (7.2.0): <see cref="DrainStartedUtc"/> plus the drain's
        /// <see cref="OriginDrainOptions.DeadlineMs"/>. At this time pins move, TCP sessions close, and (when the drain
        /// closes WebSockets) WebSockets close. Null when not draining or when the drain gave no deadline (each endpoint's
        /// <c>Affinity.DrainTimeoutMs</c> and <c>TcpEndpoint.DrainTimeoutMs</c> apply, as in 7.1.0).
        /// </summary>
        public DateTime? DeadlineUtc { get; set; } = null;

        /// <summary>
        /// Until when (UTC) requests already pinned by affinity (a learned entry or an affinity cookie) may still reach
        /// the draining origin: <see cref="DrainStartedUtc"/> plus the largest <c>Affinity.DrainTimeoutMs</c> of the HTTP
        /// endpoints that use the origin (or an origin that drains with it) with learned or cookie affinity (D23), or
        /// <see cref="DeadlineUtc"/> when the drain gave a deadline (7.2.0). Null when not draining or when no such
        /// endpoint exists.
        /// </summary>
        public DateTime? AffinityPinsUntilUtc { get; set; } = null;

        /// <summary>
        /// True when <see cref="InFlightRequests"/> and <see cref="TcpConnections"/> are both 0 and
        /// <see cref="AffinityPinsUntilUtc"/> is null or has passed: a draining origin can be restarted.
        /// </summary>
        public bool Idle { get; set; } = true;

        /// <summary>
        /// Identifiers of the origins that drain with this one (<c>HealthFrom</c> followers), in ordinal order, capped at
        /// <see cref="MaxFollowers"/> (100); <see cref="FollowerCount"/> is the full count. For an instance expanded from
        /// DNS, the follower instances paired with it by address. Never null.
        /// </summary>
        public List<string> Followers { get; set; } = new List<string>();

        /// <summary>
        /// Number of origins that drain with this one (<c>HealthFrom</c> followers), including any left out of
        /// <see cref="Followers"/>.
        /// </summary>
        public int FollowerCount { get; set; } = 0;

        /// <summary>
        /// For an origin expanded from DNS, the state of each instance, ordered by identifier, capped at
        /// <see cref="MaxInstances"/> (100); <see cref="InstanceCount"/> is the full count (up to
        /// <c>Connection.MaxAddresses</c> plus instances still draining after their address left DNS). Null for any other
        /// origin.
        /// </summary>
        public List<OriginDrainStatus>? Instances { get; set; } = null;

        /// <summary>
        /// For an origin expanded from DNS, the number of instances, including any left out of <see cref="Instances"/>;
        /// 0 for any other origin. The origin's <see cref="InFlightRequests"/> and <see cref="TcpConnections"/> cover
        /// every instance.
        /// </summary>
        public int InstanceCount { get; set; } = 0;

        /// <summary>
        /// The most follower identifiers listed in <see cref="Followers"/>.
        /// </summary>
        public const int MaxFollowers = 100;

        /// <summary>
        /// The most instances listed in <see cref="Instances"/>.
        /// </summary>
        public const int MaxInstances = 100;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OriginDrainStatus()
        {
        }

        /// <summary>
        /// Build the drain status of a live origin.
        /// </summary>
        /// <param name="origin">The origin or instance. Cannot be null.</param>
        /// <param name="allOrigins">Every configured origin (their instances are found through them). Cannot be null.</param>
        /// <returns>Status. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static OriginDrainStatus FromOrigin(OriginServer origin, IEnumerable<OriginServer> allOrigins)
        {
            return FromOrigin(origin, allOrigins, null, DateTime.UtcNow);
        }

        /// <summary>
        /// Build the drain status of a live origin, including how long affinity pins may still reach it (D23).
        /// </summary>
        /// <param name="origin">The origin or instance. Cannot be null.</param>
        /// <param name="allOrigins">Every configured origin (their instances are found through them). Cannot be null.</param>
        /// <param name="endpoints">The HTTP endpoints, used for <see cref="AffinityPinsUntilUtc"/>. Null reports no pins.</param>
        /// <param name="nowUtc">Current UTC time, compared with <see cref="AffinityPinsUntilUtc"/> for <see cref="Idle"/>.</param>
        /// <returns>Status. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when origin or allOrigins is null.</exception>
        public static OriginDrainStatus FromOrigin(OriginServer origin, IEnumerable<OriginServer> allOrigins, IEnumerable<ApiEndpoint>? endpoints, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(origin);
            ArgumentNullException.ThrowIfNull(allOrigins);

            List<OriginServer> live = new List<OriginServer>();
            foreach (OriginServer o in allOrigins)
            {
                if (o == null) continue;
                live.Add(o);
                live.AddRange(o.Instances);
            }

            OriginDrainStatus status = Describe(origin);
            long inFlight = 0;
            long tcp = 0;
            long webSockets = 0;
            SortedSet<string> followers = new SortedSet<string>(StringComparer.Ordinal);
            HashSet<string> bound = new HashSet<string>(StringComparer.Ordinal);
            AddBindingNames(bound, origin);
            foreach (OriginServer o in live)
            {
                if (!DrainsWith(o, origin)) continue;
                inFlight += o.InFlightRequests;
                tcp += o.TcpConnections;
                webSockets += o.WebSocketConnections;
                AddBindingNames(bound, o);
                // An origin lists the origins that follow it; an instance lists the instances paired with it by address.
                bool sameLevel = (o.Parent == null) == (origin.Parent == null);
                if (sameLevel && !ReferenceEquals(o, origin) && ReferenceEquals(o.StateOwner, origin)) followers.Add(o.Identifier);
            }
            if (!live.Contains(origin))
            {
                inFlight += origin.InFlightRequests;
                tcp += origin.TcpConnections;
                webSockets += origin.WebSocketConnections;
            }

            status.InFlightRequests = inFlight;
            status.TcpConnections = tcp;
            status.WebSocketConnections = webSockets;
            if (status.Draining && status.DrainStartedUtc.HasValue && endpoints != null)
            {
                // A drain deadline (7.2.0) overrides Affinity.DrainTimeoutMs for every endpoint that pins.
                int? deadlineMs = origin.DrainSource?.DrainDeadlineMs;
                int pinMs = MaxPinTimeoutMs(endpoints, bound, out bool pins);
                if (deadlineMs.HasValue) pinMs = pins ? deadlineMs.Value : 0;
                if (pinMs > 0) status.AffinityPinsUntilUtc = status.DrainStartedUtc.Value.ToUniversalTime().AddMilliseconds(pinMs);
            }
            status.Idle = inFlight == 0 && tcp == 0 && (!status.AffinityPinsUntilUtc.HasValue || nowUtc >= status.AffinityPinsUntilUtc.Value);
            status.FollowerCount = followers.Count;
            status.Followers = followers.Take(MaxFollowers).ToList();

            IReadOnlyList<OriginServer> instances = origin.Instances;
            if (origin.Parent == null && (instances.Count > 0 || origin.Connection.ExpandAddresses))
            {
                status.Instances = new List<OriginDrainStatus>();
                status.InstanceCount = instances.Count;
                foreach (OriginServer instance in instances.Take(MaxInstances))
                {
                    OriginDrainStatus child = Describe(instance);
                    child.InFlightRequests = instance.InFlightRequests;
                    child.TcpConnections = instance.TcpConnections;
                    child.WebSocketConnections = instance.WebSocketConnections;
                    child.Idle = child.InFlightRequests == 0 && child.TcpConnections == 0;
                    status.Instances.Add(child);
                }
            }

            return status;
        }

        /// <summary>
        /// True when a drain of <paramref name="target"/> applies to <paramref name="origin"/>: it is the target, one of
        /// its instances, a follower of it, or an instance of or paired with either.
        /// </summary>
        /// <param name="origin">Origin or instance to test. Cannot be null.</param>
        /// <param name="target">The drained origin. Cannot be null.</param>
        /// <returns>True when origin drains with target.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static bool DrainsWith(OriginServer origin, OriginServer target)
        {
            ArgumentNullException.ThrowIfNull(origin);
            ArgumentNullException.ThrowIfNull(target);
            if (ReferenceEquals(origin, target)) return true;
            if (ReferenceEquals(origin.Parent, target)) return true;
            OriginServer owner = origin.StateOwner;
            if (ReferenceEquals(owner, target)) return true;
            if (ReferenceEquals(owner.Parent, target)) return true;
            OriginServer? parent = origin.Parent;
            if (parent != null && ReferenceEquals(parent.StateOwner, target)) return true;
            return false;
        }

        #endregion

        #region Private-Methods

        // An endpoint names an origin, or the configured origin an expanded instance belongs to.
        private static void AddBindingNames(HashSet<string> names, OriginServer origin)
        {
            if (!String.IsNullOrEmpty(origin.Identifier)) names.Add(origin.Identifier);
            if (origin.Parent != null && !String.IsNullOrEmpty(origin.Parent.Identifier)) names.Add(origin.Parent.Identifier);
        }

        // The largest Affinity.DrainTimeoutMs of the endpoints that use one of the names with learned or cookie affinity;
        // any is true when at least one such endpoint exists (whatever its DrainTimeoutMs).
        private static int MaxPinTimeoutMs(IEnumerable<ApiEndpoint> endpoints, HashSet<string> names, out bool any)
        {
            int max = 0;
            any = false;
            foreach (ApiEndpoint endpoint in endpoints)
            {
                if (endpoint == null) continue;
                bool pins = endpoint.Affinity.Cookie.Enabled || !String.IsNullOrEmpty(endpoint.Affinity.LearnFromResponseHeader);
                if (!pins || (any && endpoint.Affinity.DrainTimeoutMs <= max)) continue;
                bool uses = endpoint.OriginBindings != null && endpoint.OriginBindings.Count > 0
                    ? endpoint.OriginBindings.Any(b => b != null && b.Identifier != null && names.Contains(b.Identifier))
                    : endpoint.OriginServers != null && endpoint.OriginServers.Any(id => id != null && names.Contains(id));
                if (!uses) continue;
                any = true;
                if (endpoint.Affinity.DrainTimeoutMs > max) max = endpoint.Affinity.DrainTimeoutMs;
            }
            return max;
        }

        private static OriginDrainStatus Describe(OriginServer origin)
        {
            OriginServer? source = origin.DrainSource;
            OriginDrainStatus status = new OriginDrainStatus
            {
                Identifier = origin.Identifier,
                GUID = DeterministicGuid.FromString(origin.Identifier),
                Parent = origin.Parent?.Identifier,
                Address = origin.Address?.ToString(),
                Draining = source != null,
                DrainedDirectly = origin.Draining,
                DrainSource = source != null && !ReferenceEquals(source, origin) ? source.Identifier : null,
                DrainStartedUtc = source?.DrainStartedUtc,
                AddressRemoved = origin.AddressRemoved
            };
            int? deadlineMs = source?.DrainDeadlineMs;
            if (status.DrainStartedUtc.HasValue && deadlineMs.HasValue)
                status.DeadlineUtc = status.DrainStartedUtc.Value.ToUniversalTime().AddMilliseconds(deadlineMs.Value);
            return status;
        }

        #endregion
    }
}
