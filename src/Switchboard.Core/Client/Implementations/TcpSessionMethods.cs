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
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// TCP session history operations implementation.
    /// </summary>
    internal class TcpSessionMethods : ITcpSessionMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate TCP session methods.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal TcpSessionMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<TcpSessionRecord> CreateAsync(TcpSessionRecord session, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(session);
            if (session.ConnectionGUID == Guid.Empty) session.ConnectionGUID = Guid.NewGuid();
            return await _Database.InsertAsync(session, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> CreateManyAsync(IReadOnlyList<TcpSessionRecord> records, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(records);
            foreach (TcpSessionRecord session in records)
            {
                if (session == null) throw new ArgumentNullException(nameof(records), "The batch contains a null record.");
                if (session.ConnectionGUID == Guid.Empty) session.ConnectionGUID = Guid.NewGuid();
            }

            return await _Database.InsertTcpSessionBatchAsync(records, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<TcpSessionRecord?> GetByIdAsync(long id, CancellationToken token = default)
        {
            return await _Database.SelectTcpSessionAsync(id, null, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<TcpSessionRecord?> GetByConnectionGuidAsync(Guid connectionGuid, CancellationToken token = default)
        {
            return await _Database.SelectTcpSessionAsync(null, connectionGuid, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<TcpSessionRecord>> EnumerateAsync(TcpSessionEnumerationQuery? query = null, CancellationToken token = default)
        {
            return await _Database.EnumerateAsync<TcpSessionRecord>(query ?? new TcpSessionEnumerationQuery(), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, CancellationToken token = default)
        {
            return await DeleteOlderThanAsync(olderThanUtc, null, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer, CancellationToken token = default)
        {
            return await _Database.DeleteTcpSessionsOlderThanAsync(olderThanUtc, pacer, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<long> CountAsync(CancellationToken token = default)
        {
            return await _Database.CountAsync<TcpSessionRecord>(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Dictionary<TcpOutcomeEnum, long>> CountByOutcomeAsync(CancellationToken token = default)
        {
            return await _Database.CountTcpSessionsByOutcomeAsync(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task FillTimeSeriesAsync(Services.TcpSessionTimeSeriesAggregator aggregator, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(aggregator);
            await _Database.FillTcpSessionTimeSeriesAsync(aggregator, token).ConfigureAwait(false);
        }

        #endregion
    }
}
