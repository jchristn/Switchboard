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
    /// Endpoint-origin mapping operations implementation.
    /// </summary>
    internal class EndpointOriginMappingMethods : IEndpointOriginMappingMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate endpoint-origin mapping methods.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal EndpointOriginMappingMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<EndpointOriginMapping> CreateAsync(EndpointOriginMapping mapping, CancellationToken token = default)
        {
            if (mapping == null)
                throw new ArgumentNullException(nameof(mapping));

            if (String.IsNullOrEmpty(mapping.EndpointIdentifier))
                throw new ArgumentException("EndpointIdentifier cannot be empty.", nameof(mapping));

            if (String.IsNullOrEmpty(mapping.OriginIdentifier))
                throw new ArgumentException("OriginIdentifier cannot be empty.", nameof(mapping));

            if (mapping.EndpointGUID == Guid.Empty)
                mapping.EndpointGUID = DeterministicGuid.FromString(mapping.EndpointIdentifier);

            if (mapping.OriginGUID == Guid.Empty)
                mapping.OriginGUID = DeterministicGuid.FromString(mapping.OriginIdentifier);

            mapping.CreatedUtc = DateTime.UtcNow;

            return await _Database.InsertAsync(mapping, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EndpointOriginMapping?> GetByIdAsync(int id, CancellationToken token = default)
        {
            return await _Database.SelectByIdAsync<EndpointOriginMapping>(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<EndpointOriginMapping>> EnumerateAsync(MappingEnumerationQuery? query = null, CancellationToken token = default)
        {
            EnumerationResult<EndpointOriginMapping> result = await _Database.EnumerateAsync<EndpointOriginMapping>(query ?? new MappingEnumerationQuery(), token).ConfigureAwait(false);

            // GUIDs are not stored; they are derived from the identifiers.
            foreach (EndpointOriginMapping item in result.Objects)
            {
                item.EndpointGUID = DeterministicGuid.FromString(item.EndpointIdentifier);
                item.OriginGUID = DeterministicGuid.FromString(item.OriginIdentifier);
            }

            return result;
        }

        /// <inheritdoc />
        public async Task DeleteByIdAsync(int id, CancellationToken token = default)
        {
            EndpointOriginMapping? mapping = await GetByIdAsync(id, token).ConfigureAwait(false);
            if (mapping != null)
            {
                await _Database.DeleteAsync(mapping, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task DeleteByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default)
        {
            await _Database.DeleteAsync<EndpointOriginMapping>(
                m => DeterministicGuid.FromString(m.EndpointIdentifier) == endpointGuid,
                token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task DeleteByOriginGuidAsync(Guid originGuid, CancellationToken token = default)
        {
            await _Database.DeleteAsync<EndpointOriginMapping>(
                m => DeterministicGuid.FromString(m.OriginIdentifier) == originGuid,
                token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> ExistsAsync(Guid endpointGuid, Guid originGuid, CancellationToken token = default)
        {
            return await _Database.ExistsAsync<EndpointOriginMapping>(
                m => DeterministicGuid.FromString(m.EndpointIdentifier) == endpointGuid && DeterministicGuid.FromString(m.OriginIdentifier) == originGuid,
                token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> CountAsync(CancellationToken token = default)
        {
            return (int)await _Database.CountAsync<EndpointOriginMapping>(token).ConfigureAwait(false);
        }

        #endregion
    }
}
