#nullable enable

namespace Switchboard.Core.Database
{
    using System;
    using System.Collections.Generic;
    using System.Linq.Expressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Database driver interface.
    /// All database implementations must implement this interface.
    /// </summary>
    public interface IDatabaseDriver : IDisposable, IAsyncDisposable
    {
        #region Properties

        /// <summary>
        /// Gets whether the database connection is open.
        /// </summary>
        bool IsOpen { get; }

        /// <summary>
        /// Gets the database type.
        /// </summary>
        DatabaseTypeEnum DatabaseType { get; }

        /// <summary>
        /// Orphan child rows (rows whose parent endpoint, origin, or user no longer exists) removed by
        /// schema initialization since this driver was created, keyed by table name. Only tables with
        /// removed rows are present; empty when nothing was removed. Only SQLite can hold orphans (its
        /// foreign keys were not enforced before v6.0.0); the other drivers always report empty.
        /// </summary>
        IReadOnlyDictionary<string, int> OrphanRowsRemoved { get; }

        #endregion

        #region Connection-Methods

        /// <summary>
        /// Opens the database connection.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task OpenAsync(CancellationToken token = default);

        /// <summary>
        /// Closes the database connection.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task CloseAsync(CancellationToken token = default);

        #endregion

        #region Schema-Methods

        /// <summary>
        /// Initializes the database schema.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task InitializeSchemaAsync(CancellationToken token = default);

        #endregion

        #region CRUD-Methods

        /// <summary>
        /// Insert a record.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="record">Record to insert.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Inserted record.</returns>
        Task<T> InsertAsync<T>(T record, CancellationToken token = default) where T : class;

        /// <summary>
        /// Enumerate one page of records. Filtering, ordering (with a primary-key tie-break), and paging all run in
        /// SQL: LIMIT/OFFSET (or OFFSET/FETCH) for <see cref="EnumerationQuery.Skip"/>, a keyset predicate for
        /// <see cref="EnumerationQuery.ContinuationToken"/>, and a COUNT(*) over the same filters for
        /// <see cref="EnumerationResult{T}.TotalRecords"/>. Every value is parameterized.
        /// </summary>
        /// <typeparam name="T">Record type: UserMaster, Credential, OriginServerConfig, ApiEndpointConfig,
        /// EndpointOriginMapping, EndpointRoute, UrlRewrite, BlockedHeader, RequestHistory, ManagementHistoryRecord, TcpEndpointConfig, or TcpSessionRecord.</typeparam>
        /// <param name="query">Query: the base <see cref="EnumerationQuery"/> or the record type's typed subclass.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page of at most <see cref="EnumerationQuery.MaxResults"/> records.</returns>
        /// <exception cref="ArgumentNullException">Thrown when query is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the query class does not belong to the record type.</exception>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown for a malformed or stale continuation
        /// token or an invalid status filter.</exception>
        Task<EnumerationResult<T>> EnumerateAsync<T>(EnumerationQuery query, CancellationToken token = default) where T : class;

        /// <summary>
        /// Return the first record (in creation order) matching a predicate evaluated in memory, visiting the table
        /// page by page so memory stays bounded. Intended for lookups on derived values (for example the
        /// deterministic GUID of an endpoint) that have no column.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="predicate">Filter predicate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The first matching record, or null.</returns>
        Task<T?> SelectFirstAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken token = default) where T : class;

        /// <summary>
        /// Delete every request history record with a timestamp before a cutoff, in short set-based statements paced
        /// by <paramref name="pacer"/> (oldest first, each its own transaction, with a pause after each so other writes
        /// are not held up).
        /// </summary>
        /// <param name="olderThanUtc">Cutoff (UTC, exclusive).</param>
        /// <param name="pacer">Chooses each statement's size and the waits between statements
        /// (<see cref="HistoryCleanupPacer"/>), so the history writers keep the database; null uses a new default
        /// pacer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteRequestHistoryOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer = null, CancellationToken token = default);

        /// <summary>
        /// Delete the oldest request history records beyond the newest <paramref name="keep"/>, in the order the history
        /// is listed (timestamp, then request ID). The oldest record to keep is found with one indexed query; every
        /// record before it is deleted in short set-based statements paced by <paramref name="pacer"/> (each its own
        /// transaction, with a pause after each). Nothing is deleted when there are at most
        /// <paramref name="keep"/> records.
        /// </summary>
        /// <param name="keep">Records to keep. Minimum 1.</param>
        /// <param name="pacer">Chooses each statement's size and the waits between statements
        /// (<see cref="HistoryCleanupPacer"/>), so the history writers keep the database; null uses a new default
        /// pacer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when keep is below 1.</exception>
        Task<int> DeleteRequestHistoryBeyondAsync(long keep, HistoryCleanupPacer? pacer = null, CancellationToken token = default);

        /// <summary>
        /// Insert request history records in one transaction: either every record is stored or none is. An empty
        /// list does nothing. The records are stored as given (no GUID or timestamp is assigned).
        /// </summary>
        /// <param name="records">Records to insert. Cannot be null; must not contain null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records inserted.</returns>
        /// <exception cref="ArgumentNullException">Thrown when records is null or contains null.</exception>
        /// <exception cref="System.Data.Common.DbException">Thrown when the database rejects the batch; nothing is stored.</exception>
        Task<int> InsertRequestHistoryBatchAsync(IReadOnlyList<RequestHistory> records, CancellationToken token = default);

        /// <summary>
        /// Delete every management history record with a timestamp before a cutoff, in short set-based statements paced
        /// by <paramref name="pacer"/> (oldest first, each its own transaction, with a pause after each).
        /// </summary>
        /// <param name="olderThanUtc">Cutoff (UTC, exclusive).</param>
        /// <param name="pacer">Chooses each statement's size and the waits between statements
        /// (<see cref="HistoryCleanupPacer"/>), so the history writers keep the database; null uses a new default
        /// pacer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteManagementHistoryOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer = null, CancellationToken token = default);

        /// <summary>
        /// Insert management history records in one transaction: either every record is stored or none is. An empty
        /// list does nothing. The records are stored as given.
        /// </summary>
        /// <param name="records">Records to insert. Cannot be null; must not contain null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records inserted.</returns>
        /// <exception cref="ArgumentNullException">Thrown when records is null or contains null.</exception>
        /// <exception cref="System.Data.Common.DbException">Thrown when the database rejects the batch; nothing is stored.</exception>
        Task<int> InsertManagementHistoryBatchAsync(IReadOnlyList<ManagementHistoryRecord> records, CancellationToken token = default);

        /// <summary>
        /// Count management history records in a time window: all, failed, and distinct principals, in one set-based
        /// query.
        /// </summary>
        /// <param name="startUtc">Window start (UTC, inclusive); null for no lower bound.</param>
        /// <param name="endUtc">Window end (UTC, exclusive); null for no upper bound.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Counts.</returns>
        Task<ManagementHistoryStats> GetManagementHistoryStatsAsync(DateTime? startUtc, DateTime? endUtc, CancellationToken token = default);

        /// <summary>
        /// Insert TCP session history records in one transaction: either every record is stored or none is. An empty
        /// list does nothing. Each record's <see cref="TcpSessionRecord.Id"/> is assigned by the database and not read back.
        /// </summary>
        /// <param name="records">Records. Cannot be null; must not contain null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records inserted.</returns>
        /// <exception cref="ArgumentNullException">Thrown when records is null or contains null.</exception>
        Task<int> InsertTcpSessionBatchAsync(IReadOnlyList<TcpSessionRecord> records, CancellationToken token = default);

        /// <summary>
        /// Read one TCP session history record by its database identifier or its connection GUID.
        /// </summary>
        /// <param name="id">Database identifier; ignored when null.</param>
        /// <param name="connectionGuid">Connection GUID; ignored when null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when none matches (or both keys are null).</returns>
        Task<TcpSessionRecord?> SelectTcpSessionAsync(long? id, Guid? connectionGuid, CancellationToken token = default);

        /// <summary>
        /// Delete every TCP session history record that closed before a cutoff, in short set-based statements paced by
        /// <paramref name="pacer"/> (oldest first, each its own transaction, with a pause after each).
        /// </summary>
        /// <param name="olderThanUtc">Cutoff (UTC).</param>
        /// <param name="pacer">Chooses each statement's size and the waits between statements
        /// (<see cref="HistoryCleanupPacer"/>), so the history writers keep the database; null uses a new default
        /// pacer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteTcpSessionsOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer = null, CancellationToken token = default);

        /// <summary>
        /// Count TCP session history records per outcome group, in one grouped query.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A count for every <see cref="TcpOutcomeEnum"/> value (0 when none). Never null.</returns>
        Task<Dictionary<TcpOutcomeEnum, long>> CountTcpSessionsByOutcomeAsync(CancellationToken token = default);

        /// <summary>
        /// Count request history records, all of them or only the successful or failed ones, in one indexed query.
        /// </summary>
        /// <param name="success">True for successful records, false for failed ones, null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Record count.</returns>
        Task<long> CountRequestHistoryAsync(bool? success, CancellationToken token = default);

        /// <summary>
        /// Add the request history records in the aggregator's window to it, counted per bucket by the database (one
        /// grouped query over the timestamp index; no rows are read into memory).
        /// </summary>
        /// <param name="aggregator">Aggregator whose window and interval define the buckets. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when aggregator is null.</exception>
        Task FillRequestHistoryTimeSeriesAsync(Services.TimeSeriesAggregator aggregator, CancellationToken token = default);

        /// <summary>
        /// Add the management history records in the aggregator's window to it, counted per bucket by the database.
        /// </summary>
        /// <param name="aggregator">Aggregator whose window and interval define the buckets. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when aggregator is null.</exception>
        Task FillManagementHistoryTimeSeriesAsync(Services.TimeSeriesAggregator aggregator, CancellationToken token = default);

        /// <summary>
        /// Add the management history records in a window to a breakdown, grouped by the database per route template
        /// (or principal) and result.
        /// </summary>
        /// <param name="aggregator">Breakdown aggregator. Cannot be null.</param>
        /// <param name="startUtc">Window start (UTC, inclusive).</param>
        /// <param name="endUtc">Window end (UTC, exclusive).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when aggregator is null.</exception>
        Task FillManagementHistoryBreakdownAsync(Services.ManagementHistoryBreakdownAggregator aggregator, DateTime startUtc, DateTime endUtc, CancellationToken token = default);

        /// <summary>
        /// Add the TCP sessions that closed in the aggregator's window to it: per close bucket and outcome, and their
        /// open intervals per first and last slot, counted by the database in two grouped queries over the close time
        /// index.
        /// </summary>
        /// <param name="aggregator">Aggregator whose window and interval define the buckets. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when aggregator is null.</exception>
        Task FillTcpSessionTimeSeriesAsync(Services.TcpSessionTimeSeriesAggregator aggregator, CancellationToken token = default);

        /// <summary>
        /// Select a record by its identifier.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="id">Record identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Record or null if not found.</returns>
        Task<T?> SelectByIdAsync<T>(string id, CancellationToken token = default) where T : class;

        /// <summary>
        /// Select a record by its integer identifier.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="id">Record identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Record or null if not found.</returns>
        Task<T?> SelectByIdAsync<T>(int id, CancellationToken token = default) where T : class;

        /// <summary>
        /// Select a record by its GUID identifier.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="guid">Record GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Record or null if not found.</returns>
        Task<T?> SelectByGuidAsync<T>(Guid guid, CancellationToken token = default) where T : class;

        /// <summary>
        /// Update a record.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="record">Record to update.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Updated record.</returns>
        Task<T> UpdateAsync<T>(T record, CancellationToken token = default) where T : class;

        /// <summary>
        /// Delete a record.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="record">Record to delete.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteAsync<T>(T record, CancellationToken token = default) where T : class;

        /// <summary>
        /// Delete records matching a predicate evaluated in memory, visiting the table page by page.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="predicate">Filter predicate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        Task<int> DeleteAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken token = default) where T : class;

        /// <summary>
        /// Check if a record exists by its string identifier.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="id">Record identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if the record exists.</returns>
        Task<bool> ExistsAsync<T>(string id, CancellationToken token = default) where T : class;

        /// <summary>
        /// Check if a record exists by its integer identifier.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="id">Record identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if the record exists.</returns>
        Task<bool> ExistsAsync<T>(int id, CancellationToken token = default) where T : class;

        /// <summary>
        /// Check if a record exists by its GUID.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="guid">Record GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if the record exists.</returns>
        Task<bool> ExistsAsync<T>(Guid guid, CancellationToken token = default) where T : class;

        /// <summary>
        /// Check if a record exists matching a predicate evaluated in memory, visiting the table page by page.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="predicate">Filter predicate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if any record matches.</returns>
        Task<bool> ExistsAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken token = default) where T : class;

        /// <summary>
        /// Count all records of a type.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records.</returns>
        Task<long> CountAsync<T>(CancellationToken token = default) where T : class;

        /// <summary>
        /// Count records matching a predicate evaluated in memory, visiting the table page by page.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="predicate">Filter predicate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of matching records.</returns>
        Task<long> CountAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken token = default) where T : class;

        /// <summary>
        /// Read the telemetry labels of the given origins from the <c>origin_labels</c> table.
        /// </summary>
        /// <param name="originIdentifiers">Origin identifiers; null entries are skipped. Cannot be null. An empty
        /// collection reads nothing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Labels keyed by origin identifier (ordinal). Origins without labels are absent. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="originIdentifiers"/> is null.</exception>
        Task<Dictionary<string, Dictionary<string, string>>> ReadOriginLabelsAsync(IReadOnlyCollection<string> originIdentifiers, CancellationToken token = default);

        /// <summary>
        /// Read the tags of the given request history records from the <c>request_history_tags</c> table. Tags are
        /// written with their record by the inserts of <see cref="RequestHistory"/> and deleted with it (foreign key
        /// cascade).
        /// </summary>
        /// <param name="requestIds">Request IDs; null or empty entries are skipped. Cannot be null. An empty collection
        /// reads nothing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Tags keyed by request ID (ordinal, the ID's string form). Records without tags are absent. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="requestIds"/> is null.</exception>
        Task<Dictionary<string, Dictionary<string, string>>> ReadRequestHistoryTagsAsync(IReadOnlyCollection<string> requestIds, CancellationToken token = default);

        /// <summary>
        /// Replace the telemetry labels of one origin in the <c>origin_labels</c> table: existing rows are deleted
        /// and the given labels inserted. The origin row must exist. Labels are not validated here.
        /// </summary>
        /// <param name="originIdentifier">Origin identifier. Cannot be null or empty.</param>
        /// <param name="labels">Labels to store; null or empty removes every label.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="originIdentifier"/> is null or empty.</exception>
        Task ReplaceOriginLabelsAsync(string originIdentifier, IReadOnlyDictionary<string, string>? labels, CancellationToken token = default);

        /// <summary>
        /// Read the origin lists and IP filter entries of the given TCP endpoints from <c>tcp_endpoint_origins</c> and
        /// <c>tcp_endpoint_cidrs</c>, in their stored order.
        /// </summary>
        /// <param name="endpointIdentifiers">TCP endpoint identifiers; null or empty entries are skipped. Cannot be null.
        /// An empty collection reads nothing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Lists keyed by endpoint identifier (ordinal). Endpoints with neither origins nor entries are absent.
        /// Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpointIdentifiers"/> is null.</exception>
        Task<Dictionary<string, TcpEndpointLists>> ReadTcpEndpointListsAsync(IReadOnlyCollection<string> endpointIdentifiers, CancellationToken token = default);

        /// <summary>
        /// Replace the origin list and IP filter entries of one TCP endpoint: existing rows are deleted and the given
        /// values inserted in order, in one command. The endpoint row must exist. Values are not validated here.
        /// </summary>
        /// <param name="endpointIdentifier">TCP endpoint identifier. Cannot be null or empty.</param>
        /// <param name="origins">Origin identifiers; null or empty removes every origin. Duplicates after the first are skipped.</param>
        /// <param name="cidrs">IP filter entries; null or empty removes every entry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="endpointIdentifier"/> is null or empty.</exception>
        Task ReplaceTcpEndpointListsAsync(string endpointIdentifier, IReadOnlyList<string>? origins, IReadOnlyList<string>? cidrs, CancellationToken token = default);

        /// <summary>
        /// Record which rows of a configuration table come from the settings file, in one transaction: the rows whose key
        /// is in <paramref name="keys"/> get <c>settings_file</c> set, and every other row that had it set has it
        /// cleared. Keys with no row are ignored. Blocked header names are compared without regard to case, identifiers
        /// exactly.
        /// </summary>
        /// <param name="table">Table.</param>
        /// <param name="keys">Keys of the rows the settings file defines; null or empty entries are skipped. Cannot be
        /// null. An empty collection clears every mark.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Keys of the rows whose mark was cleared, as stored, in ordinal order. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="keys"/> is null.</exception>
        Task<List<string>> MarkSettingsFileRowsAsync(SettingsFileTableEnum table, IReadOnlyCollection<string> keys, CancellationToken token = default);

        /// <summary>
        /// Rename listeners in the stored configuration, in one transaction: every HTTP endpoint whose <c>Listeners</c>
        /// list names a rename's <see cref="ListenerRename.From"/> (compared without regard to case) gets
        /// <see cref="ListenerRename.To"/> in its place (once, keeping the list's order), and every TCP endpoint whose
        /// <c>Listener</c> is <see cref="ListenerRename.From"/> gets <see cref="ListenerRename.To"/>. Updated rows get a
        /// new modified time. Renames apply in order. <paramref name="beforeCommit"/> runs after the updates and before
        /// the commit (the caller writes the settings file there); when it throws, nothing is committed and the
        /// exception propagates. It must not use this driver. Values are not validated here.
        /// </summary>
        /// <param name="renames">Renames; entries with an empty <c>From</c> or <c>To</c> are skipped. Cannot be null.</param>
        /// <param name="beforeCommit">Runs inside the transaction, after the updates; null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One result per applied rename, in order. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="renames"/> is null.</exception>
        Task<List<ListenerRenameResult>> RenameListenerReferencesAsync(IReadOnlyList<ListenerRename> renames, Action? beforeCommit = null, CancellationToken token = default);

        /// <summary>
        /// Replace the whole stored configuration in one transaction (7.1.0, used by
        /// <see cref="SwitchboardDaemon.ApplyConfigurationAsync"/>): afterwards the origin, HTTP endpoint (routes, origin
        /// mappings, URL rewrites), TCP endpoint, and blocked header tables hold exactly the rows given, each marked as
        /// configuration the host defined (<c>settings_file</c>), and rows not given are deleted. A row whose key is
        /// already stored is updated in place and keeps its created time; an origin also keeps its drain state, so a
        /// drain survives the replacement. When any statement fails nothing is committed. Values are not validated
        /// here. The default implementation throws <see cref="NotSupportedException"/>; the built-in drivers implement it.
        /// </summary>
        /// <param name="replacement">The configuration in stored form. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="replacement"/> is null.</exception>
        /// <exception cref="NotSupportedException">Thrown by a driver that does not implement it.</exception>
        Task ReplaceConfigurationAsync(ConfigurationReplacement replacement, CancellationToken token = default)
        {
            throw new NotSupportedException(GetType().Name + " does not support replacing the whole configuration.");
        }

        /// <summary>
        /// Replace this instance's rows of each analytics bucket and record the flush in <c>analytics_instances</c>, in
        /// one transaction. Each bucket's rows (rollups, setup rollups, counters, dimension counts) of the given tier,
        /// bucket start, and instance are deleted and the bucket's rollups inserted.
        /// </summary>
        /// <param name="instanceId">Instance identifier. Cannot be null or empty.</param>
        /// <param name="version">Switchboard version of the instance; may be null.</param>
        /// <param name="flushIntervalSeconds">The instance's flush interval in seconds.</param>
        /// <param name="flushUtc">Time of the flush, UTC.</param>
        /// <param name="buckets">Buckets to write, each holding the instance's whole bucket. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="instanceId"/> or <paramref name="buckets"/> is null.</exception>
        Task WriteAnalyticsAsync(string instanceId, string? version, int flushIntervalSeconds, DateTime flushUtc, IReadOnlyList<Analytics.AnalyticsStoredBucket> buckets, CancellationToken token = default);

        /// <summary>
        /// Read stored analytics buckets, one per bucket start and instance, ordered by bucket start and instance.
        /// </summary>
        /// <param name="query">Tier, window, and filters. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Buckets.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="query"/> is null.</exception>
        Task<List<Analytics.AnalyticsStoredBucket>> ReadAnalyticsBucketsAsync(Analytics.AnalyticsBucketQuery query, CancellationToken token = default);

        /// <summary>
        /// Read every instance that has written analytics, with its last flush.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Instances, ordered by identifier.</returns>
        Task<List<Analytics.AnalyticsInstanceInfo>> ReadAnalyticsInstancesAsync(CancellationToken token = default);

        /// <summary>
        /// The oldest stored analytics bucket start of a tier.
        /// </summary>
        /// <param name="bucketMinutes">Tier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Oldest bucket start, UTC, or null when the tier is empty.</returns>
        Task<DateTime?> ReadAnalyticsOldestBucketAsync(int bucketMinutes, CancellationToken token = default);

        /// <summary>
        /// Delete the analytics buckets of a tier that start before a cutoff, for every instance.
        /// </summary>
        /// <param name="bucketMinutes">Tier.</param>
        /// <param name="cutoffUtc">Buckets starting before this are deleted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        Task<int> DeleteAnalyticsOlderThanAsync(int bucketMinutes, DateTime cutoffUtc, CancellationToken token = default);

        /// <summary>
        /// Delete every analytics row of every instance.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        Task<int> DeleteAllAnalyticsAsync(CancellationToken token = default);

        /// <summary>
        /// Approximate bytes the analytics tables (and their indexes) take in the database.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Bytes, or null when the database cannot report it.</returns>
        Task<long?> ReadAnalyticsStoredBytesAsync(CancellationToken token = default);

        /// <summary>
        /// The size of the whole database and of its tables, for <c>GET /analytics/storage</c>: SQLite page counts (no
        /// per-table bytes), PostgreSQL <c>pg_database_size</c> and <c>pg_total_relation_size</c> per table.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Database and tables.</returns>
        Task<Analytics.StorageDatabaseInfo> ReadStorageDatabaseAsync(CancellationToken token = default);

        /// <summary>
        /// Count the rows of a storage query in one statement.
        /// </summary>
        /// <param name="query">Table, time column, tier, window, and filter.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        /// <exception cref="ArgumentException">Thrown when the table, column, or filter is not a known combination.</exception>
        Task<long> CountStorageRowsAsync(Analytics.StorageRowQuery query, CancellationToken token = default);

        /// <summary>
        /// The oldest value of a storage query's time column (its window ignored); null when no rows match.
        /// </summary>
        /// <param name="query">Table, time column, tier, and filter.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Oldest time, UTC, or null.</returns>
        /// <exception cref="ArgumentException">Thrown when the table, column, or filter is not a known combination.</exception>
        Task<DateTime?> ReadStorageOldestAsync(Analytics.StorageRowQuery query, CancellationToken token = default);

        /// <summary>
        /// Average bytes of a row of a storage query from up to 200 rows (its window ignored): SQLite column lengths
        /// plus the indexed columns, PostgreSQL <c>pg_column_size</c>. Null when no rows match.
        /// </summary>
        /// <param name="query">Table, tier, and filter.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Bytes, or null.</returns>
        /// <exception cref="ArgumentException">Thrown when the table, column, or filter is not a known combination.</exception>
        Task<double?> SampleStorageRowBytesAsync(Analytics.StorageRowQuery query, CancellationToken token = default);

        /// <summary>
        /// Replace the gauge sample rows (<c>analytics_samples</c>) of every tier, bucket, and instance present in
        /// <paramref name="rows"/> with those rows, in one transaction.
        /// </summary>
        /// <param name="rows">Rows; a row with no reading is not stored.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="rows"/> is null.</exception>
        Task WriteAnalyticsSamplesAsync(IReadOnlyList<Analytics.AnalyticsSampleRow> rows, CancellationToken token = default);

        /// <summary>
        /// Read the gauge sample rows a query selects, every instance's, ordered by bucket start.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="query"/> is null.</exception>
        Task<List<Analytics.AnalyticsSampleRow>> ReadAnalyticsSamplesAsync(Analytics.AnalyticsSampleQuery query, CancellationToken token = default);

        /// <summary>
        /// Delete a tier's gauge sample rows that start before a cutoff, every instance's.
        /// </summary>
        /// <param name="bucketMinutes">Tier.</param>
        /// <param name="cutoffUtc">Cutoff, UTC.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        Task<int> DeleteAnalyticsSamplesOlderThanAsync(int bucketMinutes, DateTime cutoffUtc, CancellationToken token = default);

        /// <summary>
        /// Store slow requests (<c>analytics_slow_requests</c>) in one transaction; an id already stored is skipped.
        /// </summary>
        /// <param name="requests">Slow requests.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="requests"/> is null.</exception>
        Task InsertSlowRequestsAsync(IReadOnlyList<SlowRequest> requests, CancellationToken token = default);

        /// <summary>
        /// Delete slow requests created before a cutoff, every instance's.
        /// </summary>
        /// <param name="cutoffUtc">Cutoff, UTC.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        Task<int> DeleteSlowRequestsOlderThanAsync(DateTime cutoffUtc, CancellationToken token = default);

        /// <summary>
        /// Enumerate slow requests (filters, ordering, and paging of <see cref="SlowRequestEnumerationQuery"/>).
        /// </summary>
        /// <param name="query">Query; null uses the defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="EnumerationQueryException">Thrown when a filter value is invalid.</exception>
        Task<EnumerationResult<SlowRequest>> EnumerateSlowRequestsAsync(SlowRequestEnumerationQuery? query, CancellationToken token = default);

        #endregion
    }
}
