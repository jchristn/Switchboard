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
    /// Request history operations implementation.
    /// </summary>
    internal class RequestHistoryMethods : IRequestHistoryMethods
    {
        #region Private-Members

        private readonly IDatabaseDriver _Database;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate request history methods.
        /// </summary>
        /// <param name="database">Database driver.</param>
        internal RequestHistoryMethods(IDatabaseDriver database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<RequestHistory> CreateAsync(RequestHistory history, CancellationToken token = default)
        {
            if (history == null)
                throw new ArgumentNullException(nameof(history));

            if (history.GUID == Guid.Empty)
                history.GUID = Guid.NewGuid();

            history.TimestampUtc = DateTime.UtcNow;

            return await _Database.InsertAsync(history, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> CreateManyAsync(IReadOnlyList<RequestHistory> records, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(records);
            foreach (RequestHistory history in records)
            {
                if (history == null) throw new ArgumentNullException(nameof(records), "The batch contains a null record.");
                if (history.GUID == Guid.Empty) history.GUID = Guid.NewGuid();
                history.TimestampUtc = DateTime.UtcNow;
            }

            return await _Database.InsertRequestHistoryBatchAsync(records, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<RequestHistory?> GetByIdAsync(long id, CancellationToken token = default)
        {
            return await _Database.SelectByIdAsync<RequestHistory>((int)id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<RequestHistory?> GetByGuidAsync(Guid guid, CancellationToken token = default)
        {
            return await _Database.SelectByGuidAsync<RequestHistory>(guid, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<RequestHistory>> EnumerateAsync(RequestHistoryEnumerationQuery? query = null, CancellationToken token = default)
        {
            return await _Database.EnumerateAsync<RequestHistory>(query ?? new RequestHistoryEnumerationQuery(), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task DeleteByIdAsync(long id, CancellationToken token = default)
        {
            RequestHistory? history = await GetByIdAsync(id, token).ConfigureAwait(false);
            if (history != null)
            {
                await _Database.DeleteAsync(history, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task DeleteByGuidAsync(Guid guid, CancellationToken token = default)
        {
            RequestHistory? history = await GetByGuidAsync(guid, token).ConfigureAwait(false);
            if (history != null)
            {
                await _Database.DeleteAsync(history, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, CancellationToken token = default)
        {
            return await DeleteOlderThanAsync(olderThanUtc, null, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer, CancellationToken token = default)
        {
            return await _Database.DeleteRequestHistoryOlderThanAsync(olderThanUtc, pacer, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> DeleteOldestBeyondAsync(long keep, HistoryCleanupPacer? pacer = null, CancellationToken token = default)
        {
            return await _Database.DeleteRequestHistoryBeyondAsync(keep, pacer, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> DeleteByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default)
        {
            return await _Database.DeleteAsync<RequestHistory>(
                h => h.EndpointIdentifier != null && DeterministicGuid.FromString(h.EndpointIdentifier) == endpointGuid,
                token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> DeleteByOriginGuidAsync(Guid originGuid, CancellationToken token = default)
        {
            return await _Database.DeleteAsync<RequestHistory>(
                h => h.OriginIdentifier != null && DeterministicGuid.FromString(h.OriginIdentifier) == originGuid,
                token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<long> CountAsync(CancellationToken token = default)
        {
            return await _Database.CountAsync<RequestHistory>(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<long> CountByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default)
        {
            return await _Database.CountAsync<RequestHistory>(
                h => h.EndpointIdentifier != null && DeterministicGuid.FromString(h.EndpointIdentifier) == endpointGuid,
                token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<long> CountByOriginGuidAsync(Guid originGuid, CancellationToken token = default)
        {
            return await _Database.CountAsync<RequestHistory>(
                h => h.OriginIdentifier != null && DeterministicGuid.FromString(h.OriginIdentifier) == originGuid,
                token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<long> CountFailedAsync(CancellationToken token = default)
        {
            return await _Database.CountRequestHistoryAsync(false, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task FillTimeSeriesAsync(Services.TimeSeriesAggregator aggregator, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(aggregator);
            await _Database.FillRequestHistoryTimeSeriesAsync(aggregator, token).ConfigureAwait(false);
        }

        #endregion
    }
}
