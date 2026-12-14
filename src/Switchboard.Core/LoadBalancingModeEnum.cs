namespace Switchboard.Core
{
    using System.Runtime.Serialization;

    /// <summary>
    /// Load balancing mode used to select an origin server from the healthy pool for an endpoint.
    /// </summary>
    public enum LoadBalancingMode
    {
        /// <summary>
        /// Select a healthy origin uniformly at random. Weight is ignored.
        /// </summary>
        [EnumMember(Value = "Random")]
        Random,
        /// <summary>
        /// Rotate through the healthy origins in order. Weight is ignored.
        /// </summary>
        [EnumMember(Value = "RoundRobin")]
        RoundRobin,
        /// <summary>
        /// Select the healthy origin with the fewest in-flight requests, normalized by weight
        /// (load divided by effective weight). Spreads load toward less-busy backends.
        /// </summary>
        [EnumMember(Value = "LeastConnections")]
        LeastConnections,
        /// <summary>
        /// Sample two healthy origins at random (weighted) and pick the less-busy of the two
        /// (load divided by effective weight). Approximates least-connections without a full scan
        /// and avoids the herd effect of always choosing the single least-busy origin.
        /// </summary>
        [EnumMember(Value = "PowerOfTwoChoices")]
        PowerOfTwoChoices,
        /// <summary>
        /// Select a healthy origin at random with probability proportional to its effective weight.
        /// </summary>
        [EnumMember(Value = "Weighted")]
        Weighted,
        /// <summary>
        /// Select the healthy origin with the lowest exponentially-weighted moving average (EWMA)
        /// response latency. Origins with no latency samples yet are preferred so they gather data.
        /// </summary>
        [EnumMember(Value = "LatencyBased")]
        LatencyBased,
        /// <summary>
        /// Select the origin by weighted rendezvous (highest random weight) hashing of a request key read as the
        /// endpoint's <c>LoadBalancingKey</c> says (client IP, a header, cookie, query parameter, route parameter, the
        /// authenticated identity, or the request path). The same key goes to the same origin on every instance with no
        /// shared state; when an origin leaves (unhealthy, ejected, draining, or removed) only its keys move, each to its
        /// next-ranked origin. A request without the key is balanced by <c>LoadBalancingKey.Fallback</c>
        /// (<see cref="RoundRobin"/> by default). Added in 7.4.0. On TCP endpoints the key is always the client IP.
        /// </summary>
        [EnumMember(Value = "Hash")]
        Hash,
        /// <summary>
        /// Select the first available origin in the order the endpoint lists them (instances of an origin expanded from
        /// DNS in their own order), for active/passive failover without priority tiers. Weight is ignored, except that a
        /// weight of 0 still takes the origin out of rotation. Added in 7.4.0.
        /// </summary>
        [EnumMember(Value = "FirstAvailable")]
        FirstAvailable
    }
}
