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
    /// Origin server operations implementation.
    /// </summary>
    internal class OriginServerMethods : IOriginServerMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate origin server methods.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal OriginServerMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<OriginServerConfig> CreateAsync(OriginServerConfig config, CancellationToken token = default)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));

            if (String.IsNullOrWhiteSpace(config.Identifier))
                throw new ArgumentException("Identifier cannot be null or empty.", nameof(config));

            config.CreatedUtc = DateTime.UtcNow;
            config.ModifiedUtc = DateTime.UtcNow;

            OriginServerConfig created = await _Database.InsertAsync(config, token).ConfigureAwait(false);
            if (created.Labels.Count > 0)
                await _Database.ReplaceOriginLabelsAsync(created.Identifier, created.Labels, token).ConfigureAwait(false);
            return created;
        }

        /// <inheritdoc />
        public async Task<OriginServerConfig?> GetByGuidAsync(Guid guid, CancellationToken token = default)
        {
            // Keyed by identifier with no persisted GUID column; the GUID is derived from the identifier, so the
            // table is visited page by page and matched in memory.
            OriginServerConfig? config = await _Database.SelectFirstAsync<OriginServerConfig>(c => c.GUID == guid, token).ConfigureAwait(false);
            if (config != null) await LoadLabelsAsync(new List<OriginServerConfig> { config }, token).ConfigureAwait(false);
            return config;
        }

        /// <inheritdoc />
        public async Task<OriginServerConfig?> GetByIdentifierAsync(string identifier, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(identifier))
                throw new ArgumentNullException(nameof(identifier));

            // Primary-key lookup; the ordinal comparison keeps the match case-sensitive on every database.
            OriginServerConfig? config = await _Database.SelectByIdAsync<OriginServerConfig>(identifier, token).ConfigureAwait(false);
            if (config == null || !String.Equals(config.Identifier, identifier, StringComparison.Ordinal)) return null;
            await LoadLabelsAsync(new List<OriginServerConfig> { config }, token).ConfigureAwait(false);
            return config;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<OriginServerConfig>> EnumerateAsync(EnumerationQuery? query = null, CancellationToken token = default)
        {
            EnumerationResult<OriginServerConfig> result = await _Database.EnumerateAsync<OriginServerConfig>(query ?? new EnumerationQuery(), token).ConfigureAwait(false);
            if (result.Objects != null && result.Objects.Count > 0)
                await LoadLabelsAsync(result.Objects, token).ConfigureAwait(false);
            return result;
        }

        /// <inheritdoc />
        public async Task<OriginServerConfig> UpdateAsync(OriginServerConfig config, CancellationToken token = default)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));

            config.ModifiedUtc = DateTime.UtcNow;

            OriginServerConfig updated = await _Database.UpdateAsync(config, token).ConfigureAwait(false);
            await _Database.ReplaceOriginLabelsAsync(updated.Identifier, updated.Labels, token).ConfigureAwait(false);
            return updated;
        }

        /// <inheritdoc />
        public async Task DeleteByGuidAsync(Guid guid, CancellationToken token = default)
        {
            OriginServerConfig? config = await GetByGuidAsync(guid, token).ConfigureAwait(false);
            if (config != null)
            {
                await _Database.DeleteAsync(config, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task DeleteByIdentifierAsync(string identifier, CancellationToken token = default)
        {
            OriginServerConfig? config = await GetByIdentifierAsync(identifier, token).ConfigureAwait(false);
            if (config != null)
            {
                await _Database.DeleteAsync(config, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> ExistsByGuidAsync(Guid guid, CancellationToken token = default)
        {
            return await _Database.ExistsAsync<OriginServerConfig>(c => c.GUID == guid, token).ConfigureAwait(false);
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
            return (int)await _Database.CountAsync<OriginServerConfig>(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<string>> MarkSettingsFileAsync(IReadOnlyCollection<string> identifiers, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(identifiers);
            return await _Database.MarkSettingsFileRowsAsync(SettingsFileTableEnum.Origins, identifiers, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        // Labels live in the origin_labels child table; one query fills them in for a page of origins.
        private async Task LoadLabelsAsync(IList<OriginServerConfig> configs, CancellationToken token)
        {
            List<string> identifiers = configs.Where(c => c != null).Select(c => c.Identifier).ToList();
            Dictionary<string, Dictionary<string, string>> labels = await _Database.ReadOriginLabelsAsync(identifiers, token).ConfigureAwait(false);
            foreach (OriginServerConfig config in configs)
            {
                if (config == null) continue;
                config.Labels = labels.TryGetValue(config.Identifier, out Dictionary<string, string>? found) ? found : new Dictionary<string, string>();
            }
        }

        #endregion
    }
}
