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
    /// API endpoint operations implementation.
    /// </summary>
    internal class ApiEndpointMethods : IApiEndpointMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate API endpoint methods.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal ApiEndpointMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<ApiEndpointConfig> CreateAsync(ApiEndpointConfig config, CancellationToken token = default)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));

            if (String.IsNullOrWhiteSpace(config.Identifier))
                throw new ArgumentException("Identifier cannot be null or empty.", nameof(config));

            config.CreatedUtc = DateTime.UtcNow;
            config.ModifiedUtc = DateTime.UtcNow;

            return await _Database.InsertAsync(config, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<ApiEndpointConfig?> GetByGuidAsync(Guid guid, CancellationToken token = default)
        {
            // Keyed by identifier with no persisted GUID column; the GUID is derived from the identifier, so the
            // table is visited page by page and matched in memory.
            return await _Database.SelectFirstAsync<ApiEndpointConfig>(c => c.GUID == guid, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<ApiEndpointConfig?> GetByIdentifierAsync(string identifier, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(identifier))
                throw new ArgumentNullException(nameof(identifier));

            // Primary-key lookup; the ordinal comparison keeps the match case-sensitive on every database.
            ApiEndpointConfig? config = await _Database.SelectByIdAsync<ApiEndpointConfig>(identifier, token).ConfigureAwait(false);
            return config != null && String.Equals(config.Identifier, identifier, StringComparison.Ordinal) ? config : null;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<ApiEndpointConfig>> EnumerateAsync(EnumerationQuery? query = null, CancellationToken token = default)
        {
            return await _Database.EnumerateAsync<ApiEndpointConfig>(query ?? new EnumerationQuery(), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<ApiEndpointConfig> UpdateAsync(ApiEndpointConfig config, CancellationToken token = default)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));

            config.ModifiedUtc = DateTime.UtcNow;

            return await _Database.UpdateAsync(config, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task DeleteByGuidAsync(Guid guid, CancellationToken token = default)
        {
            ApiEndpointConfig? config = await GetByGuidAsync(guid, token).ConfigureAwait(false);
            if (config != null)
            {
                await _Database.DeleteAsync(config, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task DeleteByIdentifierAsync(string identifier, CancellationToken token = default)
        {
            ApiEndpointConfig? config = await GetByIdentifierAsync(identifier, token).ConfigureAwait(false);
            if (config != null)
            {
                await _Database.DeleteAsync(config, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> ExistsByGuidAsync(Guid guid, CancellationToken token = default)
        {
            return await _Database.ExistsAsync<ApiEndpointConfig>(c => c.GUID == guid, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> ExistsByIdentifierAsync(string identifier, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(identifier))
                return false;

            return await GetByIdentifierAsync(identifier, token).ConfigureAwait(false) != null;
        }

        /// <inheritdoc />
        public async Task<int> CountAsync(CancellationToken token = default)
        {
            return (int)await _Database.CountAsync<ApiEndpointConfig>(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<string>> MarkSettingsFileAsync(IReadOnlyCollection<string> identifiers, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(identifiers);
            return await _Database.MarkSettingsFileRowsAsync(SettingsFileTableEnum.Endpoints, identifiers, token).ConfigureAwait(false);
        }

        #endregion
    }
}
