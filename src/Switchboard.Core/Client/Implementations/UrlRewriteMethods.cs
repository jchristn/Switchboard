#nullable enable

namespace Switchboard.Core.Client.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Client.Interfaces;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;

    /// <summary>
    /// URL rewrite operations implementation.
    /// </summary>
    internal class UrlRewriteMethods : IUrlRewriteMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate URL rewrite methods.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal UrlRewriteMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<UrlRewrite> CreateAsync(UrlRewrite rewrite, CancellationToken token = default)
        {
            if (rewrite == null)
                throw new ArgumentNullException(nameof(rewrite));

            // URL rewrites are keyed by endpoint identifier (the persisted foreign key). The endpoint
            // GUID is derived from the identifier and not required from the caller.
            if (String.IsNullOrEmpty(rewrite.EndpointIdentifier))
                throw new ArgumentException("EndpointIdentifier cannot be empty.", nameof(rewrite));

            if (rewrite.EndpointGUID == Guid.Empty)
                rewrite.EndpointGUID = DeterministicGuid.FromString(rewrite.EndpointIdentifier);

            rewrite.CreatedUtc = DateTime.UtcNow;

            return await _Database.InsertAsync(rewrite, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<UrlRewrite?> GetByIdAsync(int id, CancellationToken token = default)
        {
            return await _Database.SelectByIdAsync<UrlRewrite>(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<UrlRewrite>> EnumerateAsync(RewriteEnumerationQuery? query = null, CancellationToken token = default)
        {
            EnumerationResult<UrlRewrite> result = await _Database.EnumerateAsync<UrlRewrite>(query ?? new RewriteEnumerationQuery(), token).ConfigureAwait(false);

            // GUIDs are not stored; they are derived from the identifiers.
            foreach (UrlRewrite item in result.Objects)
            {
                item.EndpointGUID = DeterministicGuid.FromString(item.EndpointIdentifier);
            }

            return result;
        }

        /// <inheritdoc />
        public async Task<UrlRewrite> UpdateAsync(UrlRewrite rewrite, CancellationToken token = default)
        {
            if (rewrite == null)
                throw new ArgumentNullException(nameof(rewrite));

            return await _Database.UpdateAsync(rewrite, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task DeleteByIdAsync(int id, CancellationToken token = default)
        {
            UrlRewrite? rewrite = await GetByIdAsync(id, token).ConfigureAwait(false);
            if (rewrite != null)
            {
                await _Database.DeleteAsync(rewrite, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task DeleteByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default)
        {
            // The endpoint GUID is not persisted; it is derived from the endpoint identifier.
            await _Database.DeleteAsync<UrlRewrite>(
                r => DeterministicGuid.FromString(r.EndpointIdentifier) == endpointGuid,
                token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> CountAsync(CancellationToken token = default)
        {
            return (int)await _Database.CountAsync<UrlRewrite>(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> CountByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default)
        {
            return (int)await _Database.CountAsync<UrlRewrite>(
                r => DeterministicGuid.FromString(r.EndpointIdentifier) == endpointGuid,
                token).ConfigureAwait(false);
        }

        #endregion
    }
}
