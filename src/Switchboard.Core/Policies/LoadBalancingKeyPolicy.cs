#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The request key hashed by the <see cref="LoadBalancingMode.Hash"/> load-balancing mode (7.4.0). The key is mapped
    /// to an origin with weighted rendezvous hashing over the available origins of the active priority tier, so every
    /// instance of Switchboard sends a key to the same origin without shared state, and when an origin leaves only the
    /// keys it owned move (each to its next-ranked origin). Unlike sticky affinity (<c>StickySessionEnabled</c> with
    /// <c>Affinity</c>), which runs before the mode and falls back to the client IP, the hash is the mode itself: a
    /// request whose key is missing is balanced by <see cref="Fallback"/>. Ignored unless the endpoint's
    /// <c>LoadBalancing</c> is <see cref="LoadBalancingMode.Hash"/>.
    /// </summary>
    public class LoadBalancingKeyPolicy
    {
        #region Public-Members

        /// <summary>
        /// Where the hash key is read from. Default is <see cref="RequestKeySourceEnum.ClientIp"/>.
        /// <see cref="RequestKeySourceEnum.Global"/> is rejected by validation (every request would go to one origin).
        /// </summary>
        public RequestKeySourceEnum KeySource { get; set; } = RequestKeySourceEnum.ClientIp;

        /// <summary>
        /// Name of the header, cookie, query parameter, or route parameter read by <see cref="KeySource"/>; ignored for
        /// the other sources. Default is null.
        /// </summary>
        public string? KeyName
        {
            get => _KeyName;
            set => _KeyName = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// The load-balancing mode used for a request that carries no key (the header, cookie, or parameter is absent or
        /// empty). Default is <see cref="LoadBalancingMode.RoundRobin"/>. <see cref="LoadBalancingMode.Hash"/> is rejected by
        /// validation; a running endpoint with it uses <see cref="LoadBalancingMode.RoundRobin"/>.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public LoadBalancingMode Fallback { get; set; } = LoadBalancingMode.RoundRobin;

        #endregion

        #region Private-Members

        private string? _KeyName = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LoadBalancingKeyPolicy()
        {
        }

        #endregion
    }
}
