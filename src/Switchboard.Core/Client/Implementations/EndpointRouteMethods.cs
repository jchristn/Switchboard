#nullable enable

namespace Switchboard.Core.Client.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Client.Interfaces;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;

    /// <summary>
    /// Endpoint route operations implementation.
    /// </summary>
    internal class EndpointRouteMethods : IEndpointRouteMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate endpoint route methods.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal EndpointRouteMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<EndpointRoute> CreateAsync(EndpointRoute route, CancellationToken token = default)
        {
            if (route == null)
                throw new ArgumentNullException(nameof(route));

            if (String.IsNullOrEmpty(route.EndpointIdentifier))
                throw new ArgumentException("EndpointIdentifier cannot be empty.", nameof(route));

            if (route.EndpointGUID == Guid.Empty)
                route.EndpointGUID = DeterministicGuid.FromString(route.EndpointIdentifier);

            route.CreatedUtc = DateTime.UtcNow;

            return await _Database.InsertAsync(route, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EndpointRoute?> GetByIdAsync(int id, CancellationToken token = default)
        {
            return await _Database.SelectByIdAsync<EndpointRoute>(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<EndpointRoute>> EnumerateAsync(RouteEnumerationQuery? query = null, CancellationToken token = default)
        {
            EnumerationResult<EndpointRoute> result = await _Database.EnumerateAsync<EndpointRoute>(query ?? new RouteEnumerationQuery(), token).ConfigureAwait(false);

            // GUIDs are not stored; they are derived from the identifiers.
            foreach (EndpointRoute item in result.Objects)
            {
                item.EndpointGUID = DeterministicGuid.FromString(item.EndpointIdentifier);
            }

            return result;
        }

        /// <inheritdoc />
        public async Task<EndpointRoute> UpdateAsync(EndpointRoute route, CancellationToken token = default)
        {
            if (route == null)
                throw new ArgumentNullException(nameof(route));

            return await _Database.UpdateAsync(route, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task DeleteByIdAsync(int id, CancellationToken token = default)
        {
            EndpointRoute? route = await GetByIdAsync(id, token).ConfigureAwait(false);
            if (route != null)
            {
                await _Database.DeleteAsync(route, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task DeleteByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default)
        {
            // The endpoint GUID is not persisted; it is derived from the endpoint identifier.
            await _Database.DeleteAsync<EndpointRoute>(
                r => DeterministicGuid.FromString(r.EndpointIdentifier) == endpointGuid,
                token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> CountAsync(CancellationToken token = default)
        {
            return (int)await _Database.CountAsync<EndpointRoute>(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> CountByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default)
        {
            return (int)await _Database.CountAsync<EndpointRoute>(
                r => DeterministicGuid.FromString(r.EndpointIdentifier) == endpointGuid,
                token).ConfigureAwait(false);
        }

        #endregion
    }
}
