#nullable enable

namespace Switchboard.Core.Client.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Interface for TCP session history operations (v7, F11).
    /// </summary>
    public interface ITcpSessionMethods
    {
        /// <summary>
        /// Store one TCP session history record. The database assigns <see cref="TcpSessionRecord.Id"/>, which is set on the
        /// record.
        /// </summary>
        /// <param name="session">Record. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record.</returns>
        /// <exception cref="ArgumentNullException">Thrown when session is null.</exception>
        Task<TcpSessionRecord> CreateAsync(TcpSessionRecord session, CancellationToken token = default);

        /// <summary>
        /// Store TCP session history records in one database transaction: either all are stored or none is. Records keep
        /// their timestamps; their identifiers are assigned by the database and not read back.
        /// </summary>
        /// <param name="records">Records. Cannot be null; must not contain null. An empty list does nothing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records created.</returns>
        /// <exception cref="ArgumentNullException">Thrown when records is null or contains null.</exception>
        /// <exception cref="System.Data.Common.DbException">Thrown when the database rejects the batch; nothing is stored.</exception>
        Task<int> CreateManyAsync(IReadOnlyList<TcpSessionRecord> records, CancellationToken token = default);

        /// <summary>
        /// Get a TCP session history record by its database identifier.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null if not found.</returns>
        Task<TcpSessionRecord?> GetByIdAsync(long id, CancellationToken token = default);

        /// <summary>
        /// Get a TCP session history record by its connection GUID.
        /// </summary>
        /// <param name="connectionGuid">Connection GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null if not found.</returns>
        Task<TcpSessionRecord?> GetByConnectionGuidAsync(Guid connectionGuid, CancellationToken token = default);

        /// <summary>
        /// Enumerate TCP session history one page at a time. Filtering, ordering, and paging run in the database. Created
        /// orderings and the created filters use the close time.
        /// </summary>
        /// <param name="query">Query (paging, ordering, filters). Null uses the defaults (100 records, newest first).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page of at most <see cref="EnumerationQuery.MaxResults"/> records.</returns>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown for a malformed or stale continuation token or an invalid filter.</exception>
        Task<EnumerationResult<TcpSessionRecord>> EnumerateAsync(TcpSessionEnumerationQuery? query = null, CancellationToken token = default);

        /// <summary>
        /// Delete TCP session history that closed before a time.
        /// </summary>
        /// <param name="olderThanUtc">Cutoff (UTC).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, CancellationToken token = default);

        /// <summary>
        /// Delete TCP session history that closed before a time, in short set-based statements paced by
        /// <paramref name="pacer"/>.
        /// </summary>
        /// <param name="olderThanUtc">Cutoff (UTC).</param>
        /// <param name="pacer">Chooses each statement's size and the waits between statements, so the history writers
        /// keep the database; null uses a new default <see cref="HistoryCleanupPacer"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer, CancellationToken token = default);

        /// <summary>
        /// Get the total count of TCP session history records.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Total count.</returns>
        Task<long> CountAsync(CancellationToken token = default);

        /// <summary>
        /// Count TCP session history records per outcome group.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A count for every outcome group. Never null.</returns>
        Task<Dictionary<TcpOutcomeEnum, long>> CountByOutcomeAsync(CancellationToken token = default);

        /// <summary>
        /// Add the sessions that closed in the aggregator's window to it, counted by the database.
        /// </summary>
        /// <param name="aggregator">Aggregator whose window and interval define the buckets. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when aggregator is null.</exception>
        Task FillTimeSeriesAsync(Services.TcpSessionTimeSeriesAggregator aggregator, CancellationToken token = default);
    }
}
