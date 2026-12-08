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
    /// Interface for management API history operations.
    /// </summary>
    public interface IManagementHistoryMethods
    {
        /// <summary>
        /// Create management history records in one database transaction: either all are stored or none is. Records
        /// keep the GUID and timestamp they were given.
        /// </summary>
        /// <param name="records">Records to create. Cannot be null; must not contain null. An empty list does nothing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records created.</returns>
        /// <exception cref="ArgumentNullException">Thrown when records is null or contains null.</exception>
        /// <exception cref="System.Data.Common.DbException">Thrown when the database rejects the batch; nothing is stored.</exception>
        Task<int> CreateManyAsync(IReadOnlyList<ManagementHistoryRecord> records, CancellationToken token = default);

        /// <summary>
        /// Get a management history record by GUID.
        /// </summary>
        /// <param name="guid">Record GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null if not found.</returns>
        Task<ManagementHistoryRecord?> GetByGuidAsync(Guid guid, CancellationToken token = default);

        /// <summary>
        /// Get a management history record by its numeric Id.
        /// </summary>
        /// <param name="id">Record Id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null if not found.</returns>
        Task<ManagementHistoryRecord?> GetByIdAsync(long id, CancellationToken token = default);

        /// <summary>
        /// Enumerate management history one page at a time. Filtering, ordering, and paging run in the database. Created
        /// orderings and the created filters use the request timestamp.
        /// </summary>
        /// <param name="query">Query (paging, ordering, filters). Null uses the defaults (100 records, newest first).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page of at most <see cref="EnumerationQuery.MaxResults"/> records.</returns>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown for a malformed or stale continuation token
        /// or an invalid status filter.</exception>
        Task<EnumerationResult<ManagementHistoryRecord>> EnumerateAsync(ManagementHistoryEnumerationQuery? query = null, CancellationToken token = default);

        /// <summary>
        /// Delete every record with a timestamp before a cutoff.
        /// </summary>
        /// <param name="olderThanUtc">Cutoff (UTC, exclusive).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, CancellationToken token = default);

        /// <summary>
        /// Delete every record with a timestamp before a cutoff, in short set-based statements paced by
        /// <paramref name="pacer"/>.
        /// </summary>
        /// <param name="olderThanUtc">Cutoff (UTC, exclusive).</param>
        /// <param name="pacer">Chooses each statement's size and the waits between statements, so the history writers
        /// keep the database; null uses a new default <see cref="HistoryCleanupPacer"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer, CancellationToken token = default);

        /// <summary>
        /// Count every record.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records.</returns>
        Task<long> CountAsync(CancellationToken token = default);

        /// <summary>
        /// Count records in a time window: all, failed, and distinct principals.
        /// </summary>
        /// <param name="startUtc">Window start (UTC, inclusive); null for no lower bound.</param>
        /// <param name="endUtc">Window end (UTC, exclusive); null for no upper bound.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Counts.</returns>
        Task<ManagementHistoryStats> GetStatsAsync(DateTime? startUtc = null, DateTime? endUtc = null, CancellationToken token = default);

        /// <summary>
        /// Add the records in the aggregator's window to it, counted per bucket by the database.
        /// </summary>
        /// <param name="aggregator">Aggregator whose window and interval define the buckets. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when aggregator is null.</exception>
        Task FillTimeSeriesAsync(Services.TimeSeriesAggregator aggregator, CancellationToken token = default);

        /// <summary>
        /// Add the records in a window to a breakdown, grouped by the database.
        /// </summary>
        /// <param name="aggregator">Breakdown aggregator. Cannot be null.</param>
        /// <param name="startUtc">Window start (UTC, inclusive).</param>
        /// <param name="endUtc">Window end (UTC, exclusive).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when aggregator is null.</exception>
        Task FillBreakdownAsync(Services.ManagementHistoryBreakdownAggregator aggregator, DateTime startUtc, DateTime endUtc, CancellationToken token = default);
    }
}
