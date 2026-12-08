#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Client;
    using Switchboard.Core.Models;

    /// <summary>
    /// Endpoint and origin configurations read from the database at most once per identifier, for the lifetime of
    /// one instance (one batch of request history records). A failed read counts as not found. Not thread-safe.
    /// </summary>
    internal sealed class ConfigLookup
    {
        #region Private-Members

        private readonly Dictionary<string, ApiEndpointConfig?> _Endpoints = new Dictionary<string, ApiEndpointConfig?>(StringComparer.Ordinal);
        private readonly Dictionary<string, OriginServerConfig?> _Origins = new Dictionary<string, OriginServerConfig?>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// The endpoint configuration with an identifier.
        /// </summary>
        /// <param name="client">Client to read with.</param>
        /// <param name="identifier">Endpoint identifier; null or empty returns null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The configuration, or null when there is none or it could not be read.</returns>
        internal async Task<ApiEndpointConfig?> EndpointAsync(SwitchboardClient client, string? identifier, CancellationToken token)
        {
            if (String.IsNullOrEmpty(identifier)) return null;
            if (_Endpoints.TryGetValue(identifier, out ApiEndpointConfig? cached)) return cached;
            ApiEndpointConfig? config = null;
            try
            {
                config = await client.ApiEndpoints.GetByIdentifierAsync(identifier, token).ConfigureAwait(false);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // Recorded without the endpoint's capture settings, as before batching.
            }
            _Endpoints[identifier] = config;
            return config;
        }

        /// <summary>
        /// The origin configuration with an identifier.
        /// </summary>
        /// <param name="client">Client to read with.</param>
        /// <param name="identifier">Origin identifier; null or empty returns null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The configuration, or null when there is none or it could not be read.</returns>
        internal async Task<OriginServerConfig?> OriginAsync(SwitchboardClient client, string? identifier, CancellationToken token)
        {
            if (String.IsNullOrEmpty(identifier)) return null;
            if (_Origins.TryGetValue(identifier, out OriginServerConfig? cached)) return cached;
            OriginServerConfig? config = null;
            try
            {
                config = await client.OriginServers.GetByIdentifierAsync(identifier, token).ConfigureAwait(false);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // Recorded without the origin's capture settings, as before batching.
            }
            _Origins[identifier] = config;
            return config;
        }

        #endregion
    }
}
