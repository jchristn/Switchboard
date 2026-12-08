#nullable enable

namespace Switchboard.Core.Client.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;

    /// <summary>
    /// Interface for request history operations.
    /// </summary>
    public interface IRequestHistoryMethods
    {
        /// <summary>
        /// Create a request history record.
        /// </summary>
        /// <param name="history">Request history to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Created request history.</returns>
        Task<RequestHistory> CreateAsync(RequestHistory history, CancellationToken token = default);

        /// <summary>
        /// Create request history records in one database transaction: either all are stored or none is. Like
        /// <see cref="CreateAsync"/>, each record without a GUID gets one and its timestamp is set to now.
        /// </summary>
        /// <param name="records">Records to create. Cannot be null; must not contain null. An empty list does nothing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records created.</returns>
        /// <exception cref="ArgumentNullException">Thrown when records is null or contains null.</exception>
        /// <exception cref="System.Data.Common.DbException">Thrown when the database rejects the batch; nothing is stored.</exception>
        Task<int> CreateManyAsync(IReadOnlyList<RequestHistory> records, CancellationToken token = default);

        /// <summary>
        /// Get a request history record by ID.
        /// </summary>
        /// <param name="id">Request history ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Request history or null if not found.</returns>
        Task<RequestHistory?> GetByIdAsync(long id, CancellationToken token = default);

        /// <summary>
        /// Get a request history record by GUID.
        /// </summary>
        /// <param name="guid">Request history GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Request history or null if not found.</returns>
        Task<RequestHistory?> GetByGuidAsync(Guid guid, CancellationToken token = default);

        /// <summary>
        /// Enumerate request history one page at a time. Filtering, ordering, and paging run in the database. Created orderings and the created filters use the request timestamp.
        /// </summary>
        /// <param name="query">Query (paging, ordering, filters). Null uses the defaults (100 records, newest first).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page of at most <see cref="EnumerationQuery.MaxResults"/> records.</returns>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown for a malformed or stale continuation token.</exception>
        Task<EnumerationResult<RequestHistory>> EnumerateAsync(RequestHistoryEnumerationQuery? query = null, CancellationToken token = default);

        /// <summary>
        /// Delete request history by ID.
        /// </summary>
        /// <param name="id">Request history ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByIdAsync(long id, CancellationToken token = default);

        /// <summary>
        /// Delete request history by GUID.
        /// </summary>
        /// <param name="guid">Request history GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteByGuidAsync(Guid guid, CancellationToken token = default);

        /// <summary>
        /// Delete request history older than a specified date, in short set-based statements paced by a default
        /// <see cref="HistoryCleanupPacer"/>.
        /// </summary>
        /// <param name="olderThanUtc">Delete records older than this date (UTC).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, CancellationToken token = default);

        /// <summary>
        /// Delete request history older than a specified date, in short set-based statements paced by
        /// <paramref name="pacer"/>.
        /// </summary>
        /// <param name="olderThanUtc">Delete records older than this date (UTC).</param>
        /// <param name="pacer">Chooses each statement's size and the waits between statements, so the history writers
        /// keep the database; null uses a new default <see cref="HistoryCleanupPacer"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer, CancellationToken token = default);

        /// <summary>
        /// Delete the oldest request history records beyond the newest <paramref name="keep"/> (timestamp order, then
        /// request ID), in short set-based statements paced by <paramref name="pacer"/>. Nothing is deleted when there
        /// are at most <paramref name="keep"/> records.
        /// </summary>
        /// <param name="keep">Records to keep. Minimum 1.</param>
        /// <param name="pacer">Chooses each statement's size and the waits between statements, so the history writers
        /// keep the database; null uses a new default <see cref="HistoryCleanupPacer"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when keep is below 1.</exception>
        Task<int> DeleteOldestBeyondAsync(long keep, HistoryCleanupPacer? pacer = null, CancellationToken token = default);

        /// <summary>
        /// Delete all request history for an API endpoint.
        /// </summary>
        /// <param name="endpointGuid">API endpoint GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default);

        /// <summary>
        /// Delete all request history for an origin server.
        /// </summary>
        /// <param name="originGuid">Origin server GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteByOriginGuidAsync(Guid originGuid, CancellationToken token = default);

        /// <summary>
        /// Get the total count of request history records.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Total count.</returns>
        Task<long> CountAsync(CancellationToken token = default);

        /// <summary>
        /// Get the count of request history for an API endpoint.
        /// </summary>
        /// <param name="endpointGuid">API endpoint GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Request count.</returns>
        Task<long> CountByEndpointGuidAsync(Guid endpointGuid, CancellationToken token = default);

        /// <summary>
        /// Get the count of request history for an origin server.
        /// </summary>
        /// <param name="originGuid">Origin server GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Request count.</returns>
        Task<long> CountByOriginGuidAsync(Guid originGuid, CancellationToken token = default);

        /// <summary>
        /// Get the count of failed requests.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Failed request count.</returns>
        Task<long> CountFailedAsync(CancellationToken token = default);

        /// <summary>
        /// Add the records in the aggregator's window to it, counted per bucket by the database.
        /// </summary>
        /// <param name="aggregator">Aggregator whose window and interval define the buckets. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when aggregator is null.</exception>
        Task FillTimeSeriesAsync(Services.TimeSeriesAggregator aggregator, CancellationToken token = default);
    }
}
