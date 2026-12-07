#nullable enable

namespace Switchboard.Core.Client.Implementations
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Client.Interfaces;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;

    /// <summary>
    /// ACME state operations implementation.
    /// </summary>
    internal class AcmeRecordMethods : IAcmeRecordMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate ACME state methods.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal AcmeRecordMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<AcmeRecord?> GetAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return await _Database.SelectByIdAsync<AcmeRecord>(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<AcmeRecord> WriteAsync(AcmeRecord record, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(record);
            record.UpdatedUtc = DateTime.UtcNow;
            if (await _Database.ExistsAsync<AcmeRecord>(record.Id, token).ConfigureAwait(false))
                return await _Database.UpdateAsync(record, token).ConfigureAwait(false);
            return await _Database.InsertAsync(record, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task DeleteAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            AcmeRecord? existing = await GetAsync(id, token).ConfigureAwait(false);
            if (existing != null) await _Database.DeleteAsync(existing, token).ConfigureAwait(false);
        }

        #endregion
    }
}
