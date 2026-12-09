#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core;

    /// <summary>
    /// A TCP endpoint as stored in the database (<c>tcp_endpoints</c>) and exchanged through the management API
    /// (<c>/_sb/v1.0/tcp-endpoints</c>): every <see cref="TcpEndpoint"/> field plus its GUID and timestamps. The origin
    /// list is stored in the <c>tcp_endpoint_origins</c> child table (at most 64 entries) and the IP filter's entries in
    /// <c>tcp_endpoint_cidrs</c> (at most 256 entries).
    /// </summary>
    /// <remarks>Not thread safe.</remarks>
    public class TcpEndpointConfig : TcpEndpoint
    {
        #region Public-Members

        /// <summary>
        /// GUID, derived from <see cref="TcpEndpoint.Identifier"/> so it is stable across reads; not stored.
        /// </summary>
        public Guid GUID => DeterministicGuid.FromString(Identifier);

        /// <summary>
        /// When the record was created (UTC). Set by the client methods on create.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the record was last modified (UTC), or null. Set by the client methods on create and update.
        /// </summary>
        public DateTime? ModifiedUtc { get; set; } = null;

        /// <summary>
        /// Where this TCP endpoint is defined on the instance that answered. Set by the management API on every TCP endpoint it
        /// returns; not stored, and ignored on create and update. <see cref="ConfigurationSourceEnum.SettingsFile"/> means
        /// the TCP endpoint comes from this instance's settings file, which stays the source of truth, so the management API
        /// refuses to update or delete it (409 <c>SettingsFileTcpEndpoint</c>). Default is <see cref="ConfigurationSourceEnum.Database"/>.
        /// </summary>
        public ConfigurationSourceEnum Source { get; set; } = ConfigurationSourceEnum.Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public TcpEndpointConfig()
        {
        }

        /// <summary>
        /// The stored form of a TCP endpoint, for example one read from the settings file.
        /// </summary>
        /// <param name="endpoint">Endpoint. Cannot be null.</param>
        /// <returns>Config with the endpoint's fields copied (lists copied, not shared).</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpoint"/> is null.</exception>
        public static TcpEndpointConfig FromEndpoint(TcpEndpoint endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            return new TcpEndpointConfig
            {
                Identifier = endpoint.Identifier,
                Name = endpoint.Name,
                Listener = endpoint.Listener,
                OriginServers = new List<string>(endpoint.OriginServers),
                LoadBalancing = endpoint.LoadBalancing,
                ConnectTimeoutMs = endpoint.ConnectTimeoutMs,
                IdleTimeoutMs = endpoint.IdleTimeoutMs,
                MaxConnectionLifetimeMs = endpoint.MaxConnectionLifetimeMs,
                DrainTimeoutMs = endpoint.DrainTimeoutMs,
                IpFilter = CloneFilter(endpoint.IpFilter),
                ProxyProtocol = endpoint.ProxyProtocol,
                History = CloneHistory(endpoint.History),
                Handler = endpoint.Handler
            };
        }

        #endregion
    }
}
