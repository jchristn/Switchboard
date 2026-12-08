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
    /// Management API history operations implementation.
    /// </summary>
    internal class ManagementHistoryMethods : IManagementHistoryMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate management history methods.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal ManagementHistoryMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<int> CreateManyAsync(IReadOnlyList<ManagementHistoryRecord> records, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(records);
            return await _Database.InsertManagementHistoryBatchAsync(records, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<ManagementHistoryRecord?> GetByGuidAsync(Guid guid, CancellationToken token = default)
        {
            return await _Database.SelectByGuidAsync<ManagementHistoryRecord>(guid, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<ManagementHistoryRecord?> GetByIdAsync(long id, CancellationToken token = default)
        {
            if (id < 1 || id > Int32.MaxValue) return null;
            return await _Database.SelectByIdAsync<ManagementHistoryRecord>((int)id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<ManagementHistoryRecord>> EnumerateAsync(ManagementHistoryEnumerationQuery? query = null, CancellationToken token = default)
        {
            return await _Database.EnumerateAsync<ManagementHistoryRecord>(query ?? new ManagementHistoryEnumerationQuery(), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, CancellationToken token = default)
        {
            return await DeleteOlderThanAsync(olderThanUtc, null, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer, CancellationToken token = default)
        {
            return await _Database.DeleteManagementHistoryOlderThanAsync(olderThanUtc, pacer, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<long> CountAsync(CancellationToken token = default)
        {
            return await _Database.CountAsync<ManagementHistoryRecord>(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<ManagementHistoryStats> GetStatsAsync(DateTime? startUtc = null, DateTime? endUtc = null, CancellationToken token = default)
        {
            return await _Database.GetManagementHistoryStatsAsync(startUtc, endUtc, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task FillTimeSeriesAsync(Services.TimeSeriesAggregator aggregator, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(aggregator);
            await _Database.FillManagementHistoryTimeSeriesAsync(aggregator, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task FillBreakdownAsync(Services.ManagementHistoryBreakdownAggregator aggregator, DateTime startUtc, DateTime endUtc, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(aggregator);
            await _Database.FillManagementHistoryBreakdownAsync(aggregator, startUtc, endUtc, token).ConfigureAwait(false);
        }

        #endregion
    }
}
