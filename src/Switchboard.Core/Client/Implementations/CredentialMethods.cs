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
    using Switchboard.Core.Security;

    /// <summary>
    /// Credential operations implementation.
    /// </summary>
    internal class CredentialMethods : ICredentialMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;
        private readonly Func<TokenCipher?> _CipherProvider;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate credential methods.
        /// </summary>
        /// <param name="database">Database driver.</param>
        /// <param name="cipherProvider">Returns the cipher used to store tokens encrypted at rest, or null; may be null.</param>
        internal CredentialMethods(IDatabaseDriver database, Func<TokenCipher?>? cipherProvider = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _CipherProvider = cipherProvider ?? (() => null);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<Credential> CreateAsync(Credential credential, CancellationToken token = default)
        {
            if (credential == null)
                throw new ArgumentNullException(nameof(credential));

            if (credential.UserGUID == Guid.Empty)
                throw new ArgumentException("UserGUID cannot be empty.", nameof(credential));

            if (credential.GUID == Guid.Empty)
                credential.GUID = Guid.NewGuid();

            // Generate bearer token if not provided
            if (String.IsNullOrWhiteSpace(credential.BearerToken))
            {
                credential.BearerToken = Credential.GenerateBearerToken();
            }

            // Compute hash
            credential.BearerTokenHash = Credential.ComputeTokenHash(credential.BearerToken);
            credential.BearerTokenEncrypted = EncryptToken(credential);

            credential.CreatedUtc = DateTime.UtcNow;
            credential.ModifiedUtc = DateTime.UtcNow;

            return await _Database.InsertAsync(credential, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Credential?> GetByGuidAsync(Guid guid, CancellationToken token = default)
        {
            return await _Database.SelectByGuidAsync<Credential>(guid, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Credential>> EnumerateAsync(CredentialEnumerationQuery? query = null, CancellationToken token = default)
        {
            return await _Database.EnumerateAsync<Credential>(query ?? new CredentialEnumerationQuery(), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Credential?> ValidateBearerTokenAsync(string bearerToken, CancellationToken token = default)
        {
            Credential? credential = await FindUsableByBearerTokenAsync(bearerToken, token).ConfigureAwait(false);
            if (credential == null)
                return null;

            // Update last used timestamp
            credential.LastUsedUtc = DateTime.UtcNow;
            await _Database.UpdateAsync(credential, token).ConfigureAwait(false);

            return credential;
        }

        /// <summary>
        /// Find the active, unexpired credential with a bearer token, without recording a use (unlike
        /// <see cref="ValidateBearerTokenAsync"/>), for checks such as the startup warning about the default token.
        /// </summary>
        /// <param name="bearerToken">Bearer token; null or whitespace finds nothing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential, or null.</returns>
        internal async Task<Credential?> FindUsableByBearerTokenAsync(string bearerToken, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(bearerToken))
                return null;

            string tokenHash = Credential.ComputeTokenHash(bearerToken);

            Credential? credential = await _Database.SelectFirstAsync<Credential>(
                c => c.BearerTokenHash == tokenHash && c.Active,
                token).ConfigureAwait(false);

            if (credential == null)
                return null;

            if (credential.ExpiresUtc.HasValue && credential.ExpiresUtc.Value <= DateTime.UtcNow)
                return null;

            return credential;
        }

        /// <inheritdoc />
        public async Task<UserMaster?> GetUserByBearerTokenAsync(string bearerToken, CancellationToken token = default)
        {
            Credential? credential = await ValidateBearerTokenAsync(bearerToken, token).ConfigureAwait(false);
            if (credential == null)
                return null;

            return await _Database.SelectByGuidAsync<UserMaster>(credential.UserGUID, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Credential> UpdateAsync(Credential credential, CancellationToken token = default)
        {
            if (credential == null)
                throw new ArgumentNullException(nameof(credential));

            credential.ModifiedUtc = DateTime.UtcNow;

            return await _Database.UpdateAsync(credential, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Credential> RegenerateBearerTokenAsync(Guid guid, CancellationToken token = default)
        {
            Credential? credential = await GetByGuidAsync(guid, token).ConfigureAwait(false);
            if (credential == null)
                throw new KeyNotFoundException($"Credential with GUID {guid} not found.");

            credential.BearerToken = Credential.GenerateBearerToken();
            credential.BearerTokenHash = Credential.ComputeTokenHash(credential.BearerToken);
            credential.BearerTokenEncrypted = EncryptToken(credential);
            credential.ModifiedUtc = DateTime.UtcNow;

            return await _Database.UpdateAsync(credential, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task DeleteByGuidAsync(Guid guid, CancellationToken token = default)
        {
            Credential? credential = await GetByGuidAsync(guid, token).ConfigureAwait(false);
            if (credential != null)
            {
                await _Database.DeleteAsync(credential, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task DeleteByUserGuidAsync(Guid userGuid, CancellationToken token = default)
        {
            await _Database.DeleteAsync<Credential>(c => c.UserGUID == userGuid, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> ExistsByGuidAsync(Guid guid, CancellationToken token = default)
        {
            return await _Database.ExistsAsync<Credential>(c => c.GUID == guid, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> CountAsync(CancellationToken token = default)
        {
            return (int)await _Database.CountAsync<Credential>(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> CountByUserGuidAsync(Guid userGuid, CancellationToken token = default)
        {
            CredentialEnumerationQuery query = new CredentialEnumerationQuery();
            query.UserGUID = userGuid;
            query.MaxResults = 1;
            EnumerationResult<Credential> page = await _Database.EnumerateAsync<Credential>(query, token).ConfigureAwait(false);
            return (int)page.TotalRecords;
        }

        #endregion

        #region Private-Methods

        private string? EncryptToken(Credential credential)
        {
            TokenCipher? cipher = _CipherProvider();
            if (cipher == null || String.IsNullOrEmpty(credential.BearerToken)) return null;
            return cipher.Encrypt(credential.BearerToken, credential.GUID);
        }

        #endregion
    }
}
