#nullable enable

namespace Switchboard.Core.Client.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Client.Interfaces;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;

    /// <summary>
    /// Per-name TLS certificate operations implementation.
    /// </summary>
    internal class TlsCertificateMethods : ITlsCertificateMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal TlsCertificateMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<TlsCertificateRecord?> GetAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(name)) throw new ArgumentNullException(nameof(name));
            return await _Database.SelectByIdAsync<TlsCertificateRecord>(name.Trim().ToLowerInvariant(), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<TlsCertificateRecord>> EnumerateAsync(TlsCertificateEnumerationQuery? query = null, CancellationToken token = default)
        {
            return await _Database.EnumerateAsync<TlsCertificateRecord>(query ?? new TlsCertificateEnumerationQuery(), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<TlsCertificateRecord>> ReadAllAsync(CancellationToken token = default)
        {
            List<TlsCertificateRecord> all = new List<TlsCertificateRecord>();
            string? continuation = null;
            while (true)
            {
                TlsCertificateEnumerationQuery query = new TlsCertificateEnumerationQuery
                {
                    MaxResults = 1000,
                    Ordering = EnumerationOrderEnum.NameAscending,
                    ContinuationToken = continuation
                };
                EnumerationResult<TlsCertificateRecord> page = await _Database.EnumerateAsync<TlsCertificateRecord>(query, token).ConfigureAwait(false);
                if (page.Objects != null) all.AddRange(page.Objects);
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken) || page.Objects == null || page.Objects.Count == 0) break;
                continuation = page.ContinuationToken;
            }
            return all;
        }

        /// <inheritdoc />
        public async Task<bool> TryInsertAsync(TlsCertificateRecord record, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(record);
            record.Name = record.Name.ToLowerInvariant();
            record.UpdatedUtc = DateTime.UtcNow;
            if (await _Database.ExistsAsync<TlsCertificateRecord>(record.Name, token).ConfigureAwait(false)) return false;
            try
            {
                await _Database.InsertAsync(record, token).ConfigureAwait(false);
                return true;
            }
            catch (System.Data.Common.DbException)
            {
                // A primary key violation: another instance inserted the name between the check and the insert.
                if (await _Database.ExistsAsync<TlsCertificateRecord>(record.Name, token).ConfigureAwait(false)) return false;
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<TlsCertificateRecord> WriteAsync(TlsCertificateRecord record, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(record);
            record.Name = record.Name.ToLowerInvariant();
            record.UpdatedUtc = DateTime.UtcNow;
            if (await _Database.ExistsAsync<TlsCertificateRecord>(record.Name, token).ConfigureAwait(false))
                return await _Database.UpdateAsync(record, token).ConfigureAwait(false);
            return await _Database.InsertAsync(record, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrWhiteSpace(name)) throw new ArgumentNullException(nameof(name));
            TlsCertificateRecord? existing = await GetAsync(name, token).ConfigureAwait(false);
            if (existing == null) return false;
            await _Database.DeleteAsync(existing, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<long> CountAsync(CancellationToken token = default)
        {
            return await _Database.CountAsync<TlsCertificateRecord>(token).ConfigureAwait(false);
        }

        #endregion
    }
}
