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
    /// TCP endpoint operations implementation.
    /// </summary>
    internal class TcpEndpointMethods : ITcpEndpointMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal TcpEndpointMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<TcpEndpointConfig> CreateAsync(TcpEndpointConfig config, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(config);
            if (String.IsNullOrWhiteSpace(config.Identifier))
                throw new ArgumentException("Identifier cannot be null or empty.", nameof(config));

            config.CreatedUtc = DateTime.UtcNow;
            config.ModifiedUtc = config.CreatedUtc;

            TcpEndpointConfig created = await _Database.InsertAsync(config, token).ConfigureAwait(false);
            await _Database.ReplaceTcpEndpointListsAsync(created.Identifier, created.OriginServers, created.IpFilter.Cidrs, token).ConfigureAwait(false);
            return created;
        }

        /// <inheritdoc />
        public async Task<TcpEndpointConfig?> GetByGuidAsync(Guid guid, CancellationToken token = default)
        {
            // Keyed by identifier with no persisted GUID column; the GUID is derived from the identifier.
            TcpEndpointConfig? config = await _Database.SelectFirstAsync<TcpEndpointConfig>(c => c.GUID == guid, token).ConfigureAwait(false);
            if (config != null) await LoadListsAsync(new List<TcpEndpointConfig> { config }, token).ConfigureAwait(false);
            return config;
        }

        /// <inheritdoc />
        public async Task<TcpEndpointConfig?> GetByIdentifierAsync(string identifier, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(identifier)) throw new ArgumentNullException(nameof(identifier));

            TcpEndpointConfig? config = await _Database.SelectByIdAsync<TcpEndpointConfig>(identifier, token).ConfigureAwait(false);
            if (config == null || !String.Equals(config.Identifier, identifier, StringComparison.Ordinal)) return null;
            await LoadListsAsync(new List<TcpEndpointConfig> { config }, token).ConfigureAwait(false);
            return config;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<TcpEndpointConfig>> EnumerateAsync(EnumerationQuery? query = null, CancellationToken token = default)
        {
            EnumerationResult<TcpEndpointConfig> result = await _Database.EnumerateAsync<TcpEndpointConfig>(query ?? new EnumerationQuery(), token).ConfigureAwait(false);
            if (result.Objects != null && result.Objects.Count > 0)
                await LoadListsAsync(result.Objects, token).ConfigureAwait(false);
            return result;
        }

        /// <inheritdoc />
        public async Task<TcpEndpointConfig> UpdateAsync(TcpEndpointConfig config, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(config);

            TcpEndpointConfig? existing = await _Database.SelectByIdAsync<TcpEndpointConfig>(config.Identifier, token).ConfigureAwait(false);
            if (existing != null) config.CreatedUtc = existing.CreatedUtc;
            config.ModifiedUtc = DateTime.UtcNow;

            TcpEndpointConfig updated = await _Database.UpdateAsync(config, token).ConfigureAwait(false);
            await _Database.ReplaceTcpEndpointListsAsync(updated.Identifier, updated.OriginServers, updated.IpFilter.Cidrs, token).ConfigureAwait(false);
            return updated;
        }

        /// <inheritdoc />
        public async Task DeleteByIdentifierAsync(string identifier, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(identifier)) return;
            TcpEndpointConfig? config = await GetByIdentifierAsync(identifier, token).ConfigureAwait(false);
            if (config == null) return;

            // Child rows are removed explicitly as well as by the foreign keys, so a database without enforced
            // foreign keys keeps no orphans.
            await _Database.ReplaceTcpEndpointListsAsync(config.Identifier, null, null, token).ConfigureAwait(false);
            await _Database.DeleteAsync(config, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> ExistsByIdentifierAsync(string identifier, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(identifier)) return false;
            return await GetByIdentifierAsync(identifier, token).ConfigureAwait(false) != null;
        }

        /// <inheritdoc />
        public async Task<int> CountAsync(CancellationToken token = default)
        {
            return (int)await _Database.CountAsync<TcpEndpointConfig>(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<string>> MarkSettingsFileAsync(IReadOnlyCollection<string> identifiers, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(identifiers);
            return await _Database.MarkSettingsFileRowsAsync(SettingsFileTableEnum.TcpEndpoints, identifiers, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        // One query per child table fills in a page of endpoints.
        private async Task LoadListsAsync(IList<TcpEndpointConfig> configs, CancellationToken token)
        {
            List<string> identifiers = configs.Where(c => c != null).Select(c => c.Identifier).ToList();
            Dictionary<string, TcpEndpointLists> lists = await _Database.ReadTcpEndpointListsAsync(identifiers, token).ConfigureAwait(false);
            foreach (TcpEndpointConfig config in configs)
            {
                if (config == null) continue;
                if (lists.TryGetValue(config.Identifier, out TcpEndpointLists? found))
                {
                    config.OriginServers = new List<string>(found.Origins);
                    config.IpFilter.Cidrs = new List<string>(found.Cidrs);
                }
                else
                {
                    config.OriginServers = new List<string>();
                    config.IpFilter.Cidrs = new List<string>();
                }
            }
        }

        #endregion
    }
}
