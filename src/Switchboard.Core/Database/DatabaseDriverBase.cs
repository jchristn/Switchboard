#nullable enable

namespace Switchboard.Core.Database
{
    using System;
    using System.Collections.Generic;
    using System.Data.Common;
    using System.Diagnostics;
    using System.Linq;
    using System.Linq.Expressions;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Services;

    /// <summary>
    /// Base class for database drivers.
    /// Provides common functionality for all database implementations, including the shared SQL builder for
    /// enumeration (<see cref="EnumerateAsync{T}(EnumerationQuery, CancellationToken)"/>): parameterized filters,
    /// deterministic ordering with a primary-key tie-break, offset or keyset paging in SQL, and a COUNT(*) over the
    /// same WHERE clause. Drivers supply the dialect hooks (command creation, record mapping, the paging clause, and
    /// parameter representations).
    /// </summary>
    public abstract class DatabaseDriverBase : IDatabaseDriver
    {
        #region Public-Members

        /// <inheritdoc />
        public IReadOnlyDictionary<string, int> OrphanRowsRemoved
        {
            get
            {
                lock (Lock)
                {
                    return new Dictionary<string, int>(_OrphanRowsRemoved, StringComparer.Ordinal);
                }
            }
        }

        /// <summary>
        /// Gets whether the database connection is open.
        /// </summary>
        public abstract bool IsOpen { get; }

        /// <summary>
        /// Gets the database type.
        /// </summary>
        public abstract DatabaseTypeEnum DatabaseType { get; }

        #endregion

        #region Private-Members

        // Bucket aggregates combined into one statement (SQLite allows at most 500 terms in a compound SELECT).
        private const int BucketsPerStatement = 100;
        private readonly Dictionary<string, int> _OrphanRowsRemoved = new Dictionary<string, int>(StringComparer.Ordinal);
        private AnalyticsTableAccess? _AnalyticsAccess = null;
        private StorageTableAccess? _StorageAccess = null;

        #endregion

        #region Protected-Members

        /// <summary>
        /// Connection string.
        /// </summary>
        protected string ConnectionString { get; set; } = string.Empty;

        /// <summary>
        /// Disposed flag.
        /// </summary>
        protected bool Disposed { get; set; } = false;

        /// <summary>
        /// Lock object for thread-safe operations.
        /// </summary>
        protected readonly object Lock = new object();

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public abstract Task OpenAsync(CancellationToken token = default);

        /// <inheritdoc />
        public abstract Task CloseAsync(CancellationToken token = default);

        /// <inheritdoc />
        public abstract Task InitializeSchemaAsync(CancellationToken token = default);

        /// <inheritdoc />
        public abstract Task<T> InsertAsync<T>(T record, CancellationToken token = default) where T : class;

        /// <inheritdoc />
        public virtual async Task<EnumerationResult<T>> EnumerateAsync<T>(EnumerationQuery query, CancellationToken token = default) where T : class
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(query);

            Stopwatch stopwatch = Stopwatch.StartNew();
            EnumerationTable table = EnumerationTable.For<T>();
            Type queryType = query.GetType();
            if (queryType != typeof(EnumerationQuery) && queryType != table.QueryType)
                throw new ArgumentException("A " + queryType.Name + " cannot enumerate " + typeof(T).Name + ".", nameof(query));

            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            List<string> clauses = new List<string>();
            bool matchesNothing = await BuildFiltersAsync(table, query, clauses, parameters, token).ConfigureAwait(false);
            if (matchesNothing)
            {
                EnumerationResult<T> empty = EnumerationResult<T>.Build(query, 0, new List<T>(), null);
                empty.TotalMs = stopwatch.Elapsed.TotalMilliseconds;
                return empty;
            }

            bool ascending = query.Ordering == EnumerationOrderEnum.CreatedAscending || query.Ordering == EnumerationOrderEnum.NameAscending;
            string sortExpression = query.Ordering == EnumerationOrderEnum.NameAscending || query.Ordering == EnumerationOrderEnum.NameDescending
                ? table.NameExpression
                : (table.CreatedColumn ?? table.PrimaryKey);
            string direction = ascending ? "ASC" : "DESC";
            string orderBy = " ORDER BY " + sortExpression + " " + direction
                + (sortExpression == table.PrimaryKey ? "" : ", " + table.PrimaryKey + " " + direction);

            string filterWhere = clauses.Count > 0 ? " WHERE " + String.Join(" AND ", clauses) : "";
            long total = await ExecuteCountAsync("SELECT COUNT(*) FROM " + table.TableName + filterWhere, parameters, token).ConfigureAwait(false);

            bool keyset = !String.IsNullOrEmpty(query.ContinuationToken);
            List<string> pageClauses = new List<string>(clauses);
            List<KeyValuePair<string, object>> pageParameters = new List<KeyValuePair<string, object>>(parameters);
            if (keyset)
            {
                string key = ContinuationTokenCodec.Decode(query.ContinuationToken!);
                object? keyValue = table.ParseKey(key);
                if (keyValue == null || !await KeyExistsAsync(table, keyValue, token).ConfigureAwait(false))
                    throw new EnumerationQueryException("continuationToken", "Invalid 'continuationToken': the record it refers to no longer exists; restart the enumeration.");
                pageClauses.Add(KeysetPredicate(table, sortExpression, ascending, AddParameter(pageParameters, keyValue)));
            }

            int offset = keyset ? 0 : query.Skip;
            string limitName = AddParameter(pageParameters, query.MaxResults);
            string offsetName = AddParameter(pageParameters, offset);
            string pageSql = "SELECT * FROM " + table.TableName
                + (pageClauses.Count > 0 ? " WHERE " + String.Join(" AND ", pageClauses) : "")
                + orderBy + " " + PageClause(limitName, offsetName);

            List<T> page = new List<T>();
            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = pageSql;
                ApplyParameters(cmd, pageParameters);
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        page.Add(MapEnumerationRecord<T>(reader));
                    }
                }
            }

            string? lastKey = page.Count > 0 ? table.KeyOf(page[page.Count - 1]) : null;
            string? nextToken = lastKey != null ? ContinuationTokenCodec.Encode(lastKey) : null;

            long remaining;
            if (!keyset)
            {
                remaining = total - ((long)offset + page.Count);
            }
            else if (page.Count < query.MaxResults || lastKey == null)
            {
                remaining = 0;
            }
            else
            {
                List<string> afterClauses = new List<string>(clauses);
                List<KeyValuePair<string, object>> afterParameters = new List<KeyValuePair<string, object>>(parameters);
                afterClauses.Add(KeysetPredicate(table, sortExpression, ascending, AddParameter(afterParameters, table.ParseKey(lastKey)!)));
                remaining = await ExecuteCountAsync(
                    "SELECT COUNT(*) FROM " + table.TableName + " WHERE " + String.Join(" AND ", afterClauses),
                    afterParameters,
                    token).ConfigureAwait(false);
            }

            EnumerationResult<T> result = EnumerationResult<T>.Build(query, offset, total, remaining, page, nextToken);
            result.TotalMs = stopwatch.Elapsed.TotalMilliseconds;
            return result;
        }

        /// <inheritdoc />
        public virtual async Task<T?> SelectFirstAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken token = default) where T : class
        {
            ArgumentNullException.ThrowIfNull(predicate);
            Func<T, bool> compiled = predicate.Compile();
            await foreach (T item in WalkAsync<T>(token).ConfigureAwait(false))
            {
                if (compiled(item)) return item;
            }
            return null;
        }

        /// <inheritdoc />
        public virtual async Task<int> DeleteRequestHistoryOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer = null, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            string cutoff = AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(olderThanUtc)));
            return await DeleteInChunksAsync("request_history", "request_id", "timestamp_utc", "timestamp_utc < " + cutoff, parameters, pacer, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public virtual async Task<int> DeleteRequestHistoryBeyondAsync(long keep, HistoryCleanupPacer? pacer = null, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            if (keep < 1) throw new ArgumentOutOfRangeException(nameof(keep), "At least one record must be kept.");

            // The oldest record to keep: the keep-th newest in list order, read from idx_history_time (timestamp_utc,
            // request_id) walked backwards, so there is no sort.
            List<KeyValuePair<string, object>> boundaryParameters = new List<KeyValuePair<string, object>>();
            string limit = AddParameter(boundaryParameters, 1);
            string offset = AddParameter(boundaryParameters, keep - 1);
            string? anchor = null;
            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = "SELECT request_id FROM request_history ORDER BY timestamp_utc DESC, request_id DESC " + PageClause(limit, offset);
                ApplyParameters(cmd, boundaryParameters);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (value != null && value != DBNull.Value) anchor = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            }

            if (anchor == null) return 0;

            // Everything strictly before the anchor in (timestamp_utc, request_id) order. The anchor's sort key is
            // resolved in SQL, so no timestamp round-trips through the client; the anchor itself is never deleted, so
            // the subquery finds it in every chunk.
            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            string anchorName = AddParameter(parameters, anchor);
            string where = "(timestamp_utc, request_id) < (SELECT timestamp_utc, request_id FROM request_history WHERE request_id = " + anchorName + ")";
            return await DeleteInChunksAsync("request_history", "request_id", "timestamp_utc", where, parameters, pacer, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public abstract Task<int> InsertRequestHistoryBatchAsync(IReadOnlyList<RequestHistory> records, CancellationToken token = default);

        /// <inheritdoc />
        public virtual async Task<int> DeleteManagementHistoryOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer = null, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            string cutoff = AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(olderThanUtc)));
            return await DeleteInChunksAsync("management_history", "id", "timestamp_utc", "timestamp_utc < " + cutoff, parameters, pacer, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public abstract Task<int> InsertManagementHistoryBatchAsync(IReadOnlyList<ManagementHistoryRecord> records, CancellationToken token = default);

        /// <inheritdoc />
        public virtual async Task<ManagementHistoryStats> GetManagementHistoryStatsAsync(DateTime? startUtc, DateTime? endUtc, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            List<string> clauses = new List<string>();
            if (startUtc.HasValue) clauses.Add("timestamp_utc >= " + AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(startUtc.Value))));
            if (endUtc.HasValue) clauses.Add("timestamp_utc < " + AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(endUtc.Value))));
            string failed = AddParameter(parameters, ToBooleanParameter(false));

            // COUNT(DISTINCT) skips NULL, so unauthenticated calls (no principal) are not counted.
            string sql = "SELECT COUNT(*), "
                + "COALESCE(SUM(CASE WHEN success = " + failed + " THEN 1 ELSE 0 END), 0), "
                + "COUNT(DISTINCT principal) "
                + "FROM management_history"
                + (clauses.Count > 0 ? " WHERE " + String.Join(" AND ", clauses) : "");

            ManagementHistoryStats stats = new ManagementHistoryStats();
            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                ApplyParameters(cmd, parameters);
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        stats.TotalRequests = Convert.ToInt64(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture);
                        stats.FailedRequests = Convert.ToInt64(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                        stats.DistinctPrincipals = Convert.ToInt64(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
                    }
                }
            }

            return stats;
        }

        /// <inheritdoc />
        public abstract Task<int> InsertTcpSessionBatchAsync(IReadOnlyList<TcpSessionRecord> records, CancellationToken token = default);

        /// <inheritdoc />
        public virtual async Task<TcpSessionRecord?> SelectTcpSessionAsync(long? id, Guid? connectionGuid, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            if (!id.HasValue && !connectionGuid.HasValue) return null;

            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            string where = id.HasValue
                ? "id = " + AddParameter(parameters, id.Value)
                : "connection_guid = " + AddParameter(parameters, connectionGuid!.Value.ToString());
            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = "SELECT * FROM tcp_session_history WHERE " + where + " ORDER BY id LIMIT 1";
                ApplyParameters(cmd, parameters);
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) return MapEnumerationRecord<TcpSessionRecord>(reader);
                }
            }

            return null;
        }

        /// <inheritdoc />
        public virtual async Task<int> DeleteTcpSessionsOlderThanAsync(DateTime olderThanUtc, HistoryCleanupPacer? pacer = null, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            string cutoff = AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(olderThanUtc)));
            return await DeleteInChunksAsync("tcp_session_history", "id", "closed_utc", "closed_utc < " + cutoff, parameters, pacer, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public virtual async Task<Dictionary<TcpOutcomeEnum, long>> CountTcpSessionsByOutcomeAsync(CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            Dictionary<TcpOutcomeEnum, long> counts = new Dictionary<TcpOutcomeEnum, long>();
            foreach (TcpOutcomeEnum outcome in Enum.GetValues<TcpOutcomeEnum>()) counts[outcome] = 0;
            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = "SELECT outcome, COUNT(*) FROM tcp_session_history GROUP BY outcome";
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        if (reader.IsDBNull(0)) continue;
                        if (!Enum.TryParse(reader.GetString(0), true, out TcpOutcomeEnum outcome) || !Enum.IsDefined(outcome)) continue;
                        counts[outcome] += Convert.ToInt64(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                    }
                }
            }

            return counts;
        }

        /// <inheritdoc />
        public virtual async Task<long> CountRequestHistoryAsync(bool? success, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            string sql = "SELECT COUNT(*) FROM request_history";
            if (success.HasValue) sql += " WHERE success = " + AddParameter(parameters, ToBooleanParameter(success.Value));
            return await ExecuteCountAsync(sql, parameters, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public virtual Task FillRequestHistoryTimeSeriesAsync(TimeSeriesAggregator aggregator, CancellationToken token = default)
        {
            return FillTimeSeriesAsync("request_history", aggregator, token);
        }

        /// <inheritdoc />
        public virtual Task FillManagementHistoryTimeSeriesAsync(TimeSeriesAggregator aggregator, CancellationToken token = default)
        {
            return FillTimeSeriesAsync("management_history", aggregator, token);
        }

        /// <inheritdoc />
        public virtual async Task FillManagementHistoryBreakdownAsync(ManagementHistoryBreakdownAggregator aggregator, DateTime startUtc, DateTime endUtc, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(aggregator);

            // Route groups are derived from the route template, so both route groupings read per route template.
            string keyColumn = aggregator.GroupBy == ManagementHistoryBreakdownAggregator.GroupByPrincipal ? "principal" : "route_template";
            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            string start = AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(startUtc)));
            string end = AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(endUtc)));
            string sql = "SELECT " + keyColumn + ", success, COUNT(*), SUM(duration_ms), MAX(timestamp_utc) FROM management_history"
                + " WHERE timestamp_utc >= " + start + " AND timestamp_utc < " + end
                + " GROUP BY " + keyColumn + ", success";

            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                ApplyParameters(cmd, parameters);
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string? key = reader.IsDBNull(0) ? null : reader.GetString(0);
                        bool success = Convert.ToBoolean(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                        long count = Convert.ToInt64(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
                        double durationSum = reader.IsDBNull(3) ? 0 : Convert.ToDouble(reader.GetValue(3), System.Globalization.CultureInfo.InvariantCulture);
                        DateTime? last = reader.IsDBNull(4) ? null : AnalyticsTableAccess.ReadUtc(reader.GetValue(4));
                        if (keyColumn == "principal") aggregator.AddGroup(null, key, success, count, durationSum, last);
                        else aggregator.AddGroup(key, null, success, count, durationSum, last);
                    }
                }
            }
        }

        /// <inheritdoc />
        public virtual async Task FillTcpSessionTimeSeriesAsync(TcpSessionTimeSeriesAggregator aggregator, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(aggregator);

            // Sessions that closed in each bucket: one range aggregate per bucket on the close time index. Sessions of
            // every outcome other than Clean are counted by name; the rest (Clean, or a value that does not parse,
            // which reads as Clean) are the remainder.
            List<TcpOutcomeEnum> named = new List<TcpOutcomeEnum>();
            foreach (TcpOutcomeEnum outcome in Enum.GetValues<TcpOutcomeEnum>())
            {
                if (outcome != TcpOutcomeEnum.Clean) named.Add(outcome);
            }

            await ReadBucketAggregatesAsync(
                "tcp_session_history",
                "closed_utc",
                aggregator.StartUtc,
                aggregator.EndUtc,
                aggregator.IntervalMinutes,
                aggregator.BucketCount,
                false,
                parameters =>
                {
                    List<string> columns = new List<string> { "COUNT(*)" };
                    foreach (TcpOutcomeEnum outcome in named)
                        columns.Add("SUM(CASE WHEN outcome = " + AddParameter(parameters, outcome.ToString()) + " THEN 1 ELSE 0 END)");
                    columns.Add("SUM(CASE WHEN bytes_from_client > 0 THEN bytes_from_client ELSE 0 END)");
                    columns.Add("SUM(CASE WHEN bytes_to_client > 0 THEN bytes_to_client ELSE 0 END)");
                    columns.Add("SUM(CASE WHEN duration_ms > 0 THEN duration_ms ELSE 0 END)");
                    columns.Add("SUM(connect_latency_ms)");
                    columns.Add("COUNT(connect_latency_ms)");
                    return String.Join(", ", columns);
                },
                (index, reader) =>
                {
                    long total = Int64Of(reader, 1);
                    if (total <= 0) return;
                    Dictionary<TcpOutcomeEnum, long> outcomes = new Dictionary<TcpOutcomeEnum, long>();
                    long others = 0;
                    for (int i = 0; i < named.Count; i++)
                    {
                        long count = Int64Of(reader, 2 + i);
                        outcomes[named[i]] = count;
                        others += count;
                    }
                    outcomes[TcpOutcomeEnum.Clean] = total - others;
                    int next = 2 + named.Count;
                    aggregator.AddClosedBucket(
                        index,
                        outcomes,
                        Int64Of(reader, next),
                        Int64Of(reader, next + 1),
                        DoubleOf(reader, next + 2),
                        DoubleOf(reader, next + 3),
                        Int64Of(reader, next + 4));
                },
                token).ConfigureAwait(false);

            // The same sessions' open intervals feed the peak and average open connections. Only the two times are
            // read, in the dialect's cheapest exact form.
            List<KeyValuePair<string, object>> intervalParameters = new List<KeyValuePair<string, object>>();
            string range = RangeClause("closed_utc", aggregator.StartUtc, aggregator.EndUtc, intervalParameters);
            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = "SELECT " + IntervalTimeExpression("connected_utc") + ", " + IntervalTimeExpression("closed_utc")
                    + " FROM tcp_session_history WHERE " + range;
                ApplyParameters(cmd, intervalParameters);
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        if (reader.IsDBNull(0) || reader.IsDBNull(1)) continue;
                        aggregator.AddOpenInterval(ReadIntervalTime(reader, 0), ReadIntervalTime(reader, 1));
                    }
                }
            }
        }

        /// <inheritdoc />
        public abstract Task<T?> SelectByIdAsync<T>(string id, CancellationToken token = default) where T : class;

        /// <inheritdoc />
        public abstract Task<T?> SelectByIdAsync<T>(int id, CancellationToken token = default) where T : class;

        /// <inheritdoc />
        public abstract Task<T?> SelectByGuidAsync<T>(Guid guid, CancellationToken token = default) where T : class;

        /// <inheritdoc />
        public abstract Task<T> UpdateAsync<T>(T record, CancellationToken token = default) where T : class;

        /// <inheritdoc />
        public abstract Task DeleteAsync<T>(T record, CancellationToken token = default) where T : class;

        /// <inheritdoc />
        public virtual async Task<int> DeleteAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken token = default) where T : class
        {
            ArgumentNullException.ThrowIfNull(predicate);
            Func<T, bool> compiled = predicate.Compile();
            EnumerationTable table = EnumerationTable.For<T>();
            EnumerationQuery query = WalkQuery();
            List<T> pending = new List<T>();
            int deleted = 0;

            while (true)
            {
                EnumerationResult<T> page = await EnumerateAsync<T>(query, token).ConfigureAwait(false);

                // The continuation token of the previous page refers to its last record, so that page's matches are
                // deleted only after the next page has been read.
                foreach (T item in pending)
                {
                    await DeleteAsync(item, token).ConfigureAwait(false);
                    deleted++;
                }
                pending.Clear();

                foreach (T item in page.Objects)
                {
                    if (compiled(item)) pending.Add(item);
                }

                if (page.EndOfResults || page.Objects.Count == 0) break;
                query.ContinuationToken = ContinuationTokenCodec.Encode(table.KeyOf(page.Objects[page.Objects.Count - 1]));
            }

            foreach (T item in pending)
            {
                await DeleteAsync(item, token).ConfigureAwait(false);
                deleted++;
            }

            return deleted;
        }

        /// <inheritdoc />
        public abstract Task<bool> ExistsAsync<T>(string id, CancellationToken token = default) where T : class;

        /// <inheritdoc />
        public abstract Task<bool> ExistsAsync<T>(int id, CancellationToken token = default) where T : class;

        /// <inheritdoc />
        public abstract Task<bool> ExistsAsync<T>(Guid guid, CancellationToken token = default) where T : class;

        /// <inheritdoc />
        public virtual async Task<bool> ExistsAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken token = default) where T : class
        {
            return await SelectFirstAsync(predicate, token).ConfigureAwait(false) != null;
        }

        /// <inheritdoc />
        public abstract Task<long> CountAsync<T>(CancellationToken token = default) where T : class;

        /// <inheritdoc />
        public virtual async Task<long> CountAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken token = default) where T : class
        {
            ArgumentNullException.ThrowIfNull(predicate);
            Func<T, bool> compiled = predicate.Compile();
            long count = 0;
            await foreach (T item in WalkAsync<T>(token).ConfigureAwait(false))
            {
                if (compiled(item)) count++;
            }
            return count;
        }

        /// <inheritdoc />
        public virtual async Task<Dictionary<string, Dictionary<string, string>>> ReadOriginLabelsAsync(IReadOnlyCollection<string> originIdentifiers, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(originIdentifiers);

            Dictionary<string, Dictionary<string, string>> result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            List<string> names = new List<string>();
            foreach (string identifier in originIdentifiers)
            {
                if (String.IsNullOrEmpty(identifier)) continue;
                names.Add(AddParameter(parameters, identifier));
            }
            if (names.Count == 0) return result;

            string sql = "SELECT origin_identifier, label_key, label_value FROM origin_labels WHERE origin_identifier IN ("
                + String.Join(", ", names) + ") ORDER BY origin_identifier, label_key";

            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                ApplyParameters(cmd, parameters);
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string origin = reader.GetString(0);
                        if (!result.TryGetValue(origin, out Dictionary<string, string>? labels))
                        {
                            labels = new Dictionary<string, string>(StringComparer.Ordinal);
                            result[origin] = labels;
                        }
                        labels[reader.GetString(1)] = reader.GetString(2);
                    }
                }
            }

            return result;
        }

        /// <inheritdoc />
        public virtual async Task<Dictionary<string, Dictionary<string, string>>> ReadRequestHistoryTagsAsync(IReadOnlyCollection<string> requestIds, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(requestIds);

            Dictionary<string, Dictionary<string, string>> result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            List<string> names = new List<string>();
            foreach (string id in requestIds)
            {
                if (String.IsNullOrEmpty(id)) continue;
                names.Add(AddParameter(parameters, id));
            }
            if (names.Count == 0) return result;

            string sql = "SELECT request_id, tag_key, tag_value FROM request_history_tags WHERE request_id IN ("
                + String.Join(", ", names) + ") ORDER BY request_id, tag_key";

            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                ApplyParameters(cmd, parameters);
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string requestId = reader.GetString(0);
                        if (!result.TryGetValue(requestId, out Dictionary<string, string>? tags))
                        {
                            tags = new Dictionary<string, string>(StringComparer.Ordinal);
                            result[requestId] = tags;
                        }
                        tags[reader.GetString(1)] = reader.GetString(2);
                    }
                }
            }

            return result;
        }

        /// <inheritdoc />
        public virtual async Task ReplaceOriginLabelsAsync(string originIdentifier, IReadOnlyDictionary<string, string>? labels, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            if (String.IsNullOrEmpty(originIdentifier)) throw new ArgumentNullException(nameof(originIdentifier));

            // One command holds the delete and the inserts, so the labels change together.
            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            string origin = AddParameter(parameters, originIdentifier);
            List<string> statements = new List<string> { "DELETE FROM origin_labels WHERE origin_identifier = " + origin };
            if (labels != null)
            {
                foreach (KeyValuePair<string, string> kvp in labels)
                {
                    if (String.IsNullOrEmpty(kvp.Key) || kvp.Value == null) continue;
                    string key = AddParameter(parameters, kvp.Key);
                    string value = AddParameter(parameters, kvp.Value);
                    statements.Add("INSERT INTO origin_labels (origin_identifier, label_key, label_value) VALUES (" + origin + ", " + key + ", " + value + ")");
                }
            }

            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = String.Join("; ", statements);
                ApplyParameters(cmd, parameters);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public virtual async Task<Dictionary<string, TcpEndpointLists>> ReadTcpEndpointListsAsync(IReadOnlyCollection<string> endpointIdentifiers, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(endpointIdentifiers);

            Dictionary<string, TcpEndpointLists> result = new Dictionary<string, TcpEndpointLists>(StringComparer.Ordinal);
            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            List<string> names = new List<string>();
            foreach (string identifier in endpointIdentifiers)
            {
                if (String.IsNullOrEmpty(identifier)) continue;
                names.Add(AddParameter(parameters, identifier));
            }
            if (names.Count == 0) return result;

            string inList = String.Join(", ", names);
            string[] queries = new string[]
            {
                "SELECT endpoint_identifier, origin_identifier FROM tcp_endpoint_origins WHERE endpoint_identifier IN (" + inList + ") ORDER BY endpoint_identifier, sort_order",
                "SELECT endpoint_identifier, cidr FROM tcp_endpoint_cidrs WHERE endpoint_identifier IN (" + inList + ") ORDER BY endpoint_identifier, sort_order"
            };

            for (int i = 0; i < queries.Length; i++)
            {
                using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
                {
                    cmd.CommandText = queries[i];
                    ApplyParameters(cmd, parameters);
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            string endpoint = reader.GetString(0);
                            if (!result.TryGetValue(endpoint, out TcpEndpointLists? lists))
                            {
                                lists = new TcpEndpointLists();
                                result[endpoint] = lists;
                            }
                            if (i == 0) lists.Origins.Add(reader.GetString(1));
                            else lists.Cidrs.Add(reader.GetString(1));
                        }
                    }
                }
            }

            return result;
        }

        /// <inheritdoc />
        public virtual async Task ReplaceTcpEndpointListsAsync(string endpointIdentifier, IReadOnlyList<string>? origins, IReadOnlyList<string>? cidrs, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            if (String.IsNullOrEmpty(endpointIdentifier)) throw new ArgumentNullException(nameof(endpointIdentifier));

            // One command holds the deletes and the inserts, so the lists change together.
            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            string endpoint = AddParameter(parameters, endpointIdentifier);
            List<string> statements = new List<string>
            {
                "DELETE FROM tcp_endpoint_origins WHERE endpoint_identifier = " + endpoint,
                "DELETE FROM tcp_endpoint_cidrs WHERE endpoint_identifier = " + endpoint
            };

            if (origins != null)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                int order = 0;
                foreach (string origin in origins)
                {
                    if (String.IsNullOrEmpty(origin) || !seen.Add(origin)) continue;
                    statements.Add("INSERT INTO tcp_endpoint_origins (endpoint_identifier, origin_identifier, sort_order) VALUES ("
                        + endpoint + ", " + AddParameter(parameters, origin) + ", " + AddParameter(parameters, order) + ")");
                    order++;
                }
            }

            if (cidrs != null)
            {
                int order = 0;
                foreach (string cidr in cidrs)
                {
                    if (String.IsNullOrWhiteSpace(cidr)) continue;
                    statements.Add("INSERT INTO tcp_endpoint_cidrs (endpoint_identifier, sort_order, cidr) VALUES ("
                        + endpoint + ", " + AddParameter(parameters, order) + ", " + AddParameter(parameters, cidr.Trim()) + ")");
                    order++;
                }
            }

            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = String.Join("; ", statements);
                ApplyParameters(cmd, parameters);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public virtual async Task<List<string>> MarkSettingsFileRowsAsync(SettingsFileTableEnum table, IReadOnlyCollection<string> keys, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(keys);

            string tableName;
            string keyColumn;
            StringComparer comparer = StringComparer.Ordinal;
            switch (table)
            {
                case SettingsFileTableEnum.Origins:
                    tableName = "origin_servers";
                    keyColumn = "identifier";
                    break;
                case SettingsFileTableEnum.Endpoints:
                    tableName = "api_endpoints";
                    keyColumn = "identifier";
                    break;
                case SettingsFileTableEnum.TcpEndpoints:
                    tableName = "tcp_endpoints";
                    keyColumn = "identifier";
                    break;
                case SettingsFileTableEnum.BlockedHeaders:
                    tableName = "blocked_headers";
                    keyColumn = "header_name";
                    comparer = StringComparer.OrdinalIgnoreCase;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(table));
            }

            HashSet<string> wanted = new HashSet<string>(comparer);
            foreach (string key in keys)
                if (!String.IsNullOrEmpty(key)) wanted.Add(key);

            List<string> cleared = new List<string>();
            await RunInTransactionAsync(async cmd =>
            {
                // Configuration tables are small, so every row's mark is read and only the rows that change are written.
                List<string> toMark = new List<string>();
                List<string> toClear = new List<string>();
                cmd.CommandText = "SELECT " + keyColumn + ", settings_file FROM " + tableName;
                cmd.Parameters.Clear();
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string key = reader.GetString(0);
                        bool marked = !reader.IsDBNull(1) && Convert.ToBoolean(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                        bool inFile = wanted.Contains(key);
                        if (inFile && !marked) toMark.Add(key);
                        else if (!inFile && marked) toClear.Add(key);
                    }
                }

                foreach (string key in toMark)
                    await SetSettingsFileMarkAsync(cmd, tableName, keyColumn, key, true, token).ConfigureAwait(false);
                foreach (string key in toClear)
                    await SetSettingsFileMarkAsync(cmd, tableName, keyColumn, key, false, token).ConfigureAwait(false);

                cleared.AddRange(toClear);
            }, token).ConfigureAwait(false);

            cleared.Sort(StringComparer.Ordinal);
            return cleared;
        }

        /// <inheritdoc />
        public virtual async Task<List<ListenerRenameResult>> RenameListenerReferencesAsync(IReadOnlyList<ListenerRename> renames, Action? beforeCommit = null, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(renames);

            List<ListenerRenameResult> results = new List<ListenerRenameResult>();
            object modified = ToDateTimeParameter(NormalizeUtc(DateTime.UtcNow));

            await RunInTransactionAsync(async cmd =>
            {
                foreach (ListenerRename rename in renames)
                {
                    if (rename == null || String.IsNullOrEmpty(rename.From) || String.IsNullOrEmpty(rename.To)) continue;
                    ListenerRenameResult result = new ListenerRenameResult { From = rename.From, To = rename.To };

                    // HTTP endpoints: the list is JSON, so candidates are found with LIKE and checked exactly here.
                    List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
                    string pattern = AddParameter(parameters, "%\"" + EscapeLikeLiteral(rename.From.ToLowerInvariant()) + "\"%");
                    cmd.CommandText = "SELECT identifier, listeners FROM api_endpoints WHERE listeners IS NOT NULL AND LOWER(listeners) LIKE " + pattern + " ESCAPE '!'";
                    cmd.Parameters.Clear();
                    ApplyParameters(cmd, parameters);
                    List<KeyValuePair<string, List<string>>> changed = new List<KeyValuePair<string, List<string>>>();
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            string identifier = reader.GetString(0);
                            List<string>? listeners = Policies.PolicyCloner.Deserialize<List<string>>(reader.IsDBNull(1) ? null : reader.GetString(1));
                            List<string>? renamed = RenameInList(listeners, rename.From, rename.To);
                            if (renamed != null) changed.Add(new KeyValuePair<string, List<string>>(identifier, renamed));
                        }
                    }

                    changed.Sort((a, b) => String.CompareOrdinal(a.Key, b.Key));
                    foreach (KeyValuePair<string, List<string>> row in changed)
                    {
                        parameters = new List<KeyValuePair<string, object>>();
                        cmd.CommandText = "UPDATE api_endpoints SET listeners = " + AddParameter(parameters, Policies.PolicyCloner.Serialize(row.Value) ?? "[]")
                            + ", modified_utc = " + AddParameter(parameters, modified)
                            + " WHERE identifier = " + AddParameter(parameters, row.Key);
                        cmd.Parameters.Clear();
                        ApplyParameters(cmd, parameters);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        result.Endpoints.Add(row.Key);
                    }

                    // TCP endpoints: one listener each.
                    parameters = new List<KeyValuePair<string, object>>();
                    string from = AddParameter(parameters, rename.From.ToLowerInvariant());
                    cmd.CommandText = "SELECT identifier FROM tcp_endpoints WHERE LOWER(listener_id) = " + from;
                    cmd.Parameters.Clear();
                    ApplyParameters(cmd, parameters);
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                            result.TcpEndpoints.Add(reader.GetString(0));
                    }
                    result.TcpEndpoints.Sort(StringComparer.Ordinal);

                    if (result.TcpEndpoints.Count > 0)
                    {
                        cmd.CommandText = "UPDATE tcp_endpoints SET listener_id = " + AddParameter(parameters, rename.To)
                            + ", modified_utc = " + AddParameter(parameters, modified)
                            + " WHERE LOWER(listener_id) = " + from;
                        cmd.Parameters.Clear();
                        ApplyParameters(cmd, parameters);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }

                    results.Add(result);
                }

                beforeCommit?.Invoke();
            }, token).ConfigureAwait(false);

            return results;
        }

        /// <inheritdoc />
        public virtual async Task ReplaceConfigurationAsync(ConfigurationReplacement replacement, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(replacement);

            object marked = ToBooleanParameter(true);
            await RunInTransactionAsync(async cmd =>
            {
                // Every route, mapping, and rewrite is replaced, so the endpoint and origin rows below can change freely.
                await ExecuteStatementAsync(cmd, "DELETE FROM endpoint_origin_mappings", null, token).ConfigureAwait(false);
                await ExecuteStatementAsync(cmd, "DELETE FROM endpoint_routes", null, token).ConfigureAwait(false);
                await ExecuteStatementAsync(cmd, "DELETE FROM url_rewrites", null, token).ConfigureAwait(false);

                // TCP endpoints: delete the ones not kept, then move the kept ones off their listener for the moment, so
                // two endpoints that trade listeners never collide on the unique listener column.
                HashSet<string> tcpKeep = new HashSet<string>(replacement.TcpEndpoints.Where(t => t != null).Select(t => t.Identifier), StringComparer.Ordinal);
                HashSet<string> tcpStored = await ReadKeysAsync(cmd, "SELECT identifier FROM tcp_endpoints", token).ConfigureAwait(false);
                foreach (string key in tcpStored.Where(k => !tcpKeep.Contains(k)).ToList())
                    await DeleteByKeyAsync(cmd, "tcp_endpoints", "identifier", key, token).ConfigureAwait(false);
                foreach (string key in tcpStored.Where(k => tcpKeep.Contains(k)).ToList())
                {
                    List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
                    string sql = "UPDATE tcp_endpoints SET listener_id = " + AddParameter(parameters, "~replacing~" + key)
                        + " WHERE identifier = " + AddParameter(parameters, key);
                    await ExecuteStatementAsync(cmd, sql, parameters, token).ConfigureAwait(false);
                }

                // Origins: a stored origin keeps its created time and its drain state.
                HashSet<string> originKeep = new HashSet<string>(replacement.Origins.Where(o => o != null).Select(o => o.Identifier), StringComparer.Ordinal);
                HashSet<string> originStored = await ReadKeysAsync(cmd, "SELECT identifier FROM origin_servers", token).ConfigureAwait(false);
                foreach (string key in originStored.Where(k => !originKeep.Contains(k)).ToList())
                    await DeleteByKeyAsync(cmd, "origin_servers", "identifier", key, token).ConfigureAwait(false);
                foreach (OriginServerConfig origin in replacement.Origins.Where(o => o != null))
                {
                    await UpsertAsync(cmd, "origin_servers", "identifier", origin.Identifier, ConfigurationColumnValues(origin), originStored.Contains(origin.Identifier),
                        new[] { "created_utc", "draining", "drain_started_utc", "drain_deadline_ms", "drain_close_websockets", "drain_websocket_close_code" }, token).ConfigureAwait(false);
                    await ExecuteStatementAsync(cmd, "DELETE FROM origin_labels WHERE origin_identifier = " + OneParameter(origin.Identifier, out List<KeyValuePair<string, object>> labelKey), labelKey, token).ConfigureAwait(false);
                    foreach (KeyValuePair<string, string> label in origin.Labels)
                    {
                        if (String.IsNullOrEmpty(label.Key) || label.Value == null) continue;
                        List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
                        string sql = "INSERT INTO origin_labels (origin_identifier, label_key, label_value) VALUES ("
                            + AddParameter(parameters, origin.Identifier) + ", " + AddParameter(parameters, label.Key) + ", " + AddParameter(parameters, label.Value) + ")";
                        await ExecuteStatementAsync(cmd, sql, parameters, token).ConfigureAwait(false);
                    }
                }

                // HTTP endpoints keep their created time; their routes, mappings, and rewrites are inserted afresh.
                HashSet<string> endpointKeep = new HashSet<string>(replacement.Endpoints.Where(e => e != null).Select(e => e.Identifier), StringComparer.Ordinal);
                HashSet<string> endpointStored = await ReadKeysAsync(cmd, "SELECT identifier FROM api_endpoints", token).ConfigureAwait(false);
                foreach (string key in endpointStored.Where(k => !endpointKeep.Contains(k)).ToList())
                    await DeleteByKeyAsync(cmd, "api_endpoints", "identifier", key, token).ConfigureAwait(false);
                foreach (ApiEndpointConfig endpoint in replacement.Endpoints.Where(e => e != null))
                {
                    await UpsertAsync(cmd, "api_endpoints", "identifier", endpoint.Identifier, ConfigurationColumnValues(endpoint), endpointStored.Contains(endpoint.Identifier),
                        new[] { "created_utc" }, token).ConfigureAwait(false);
                }
                foreach (EndpointRoute route in replacement.Routes.Where(r => r != null))
                    await InsertValuesAsync(cmd, "endpoint_routes", ConfigurationColumnValues(route), token).ConfigureAwait(false);
                foreach (EndpointOriginMapping mapping in replacement.Mappings.Where(m => m != null))
                    await InsertValuesAsync(cmd, "endpoint_origin_mappings", ConfigurationColumnValues(mapping), token).ConfigureAwait(false);
                foreach (UrlRewrite rewrite in replacement.Rewrites.Where(r => r != null))
                    await InsertValuesAsync(cmd, "url_rewrites", ConfigurationColumnValues(rewrite), token).ConfigureAwait(false);

                // TCP endpoints and their typed child lists.
                foreach (TcpEndpointConfig tcp in replacement.TcpEndpoints.Where(t => t != null))
                {
                    await UpsertAsync(cmd, "tcp_endpoints", "identifier", tcp.Identifier, ConfigurationColumnValues(tcp), tcpStored.Contains(tcp.Identifier),
                        new[] { "created_utc" }, token).ConfigureAwait(false);
                    string endpointKey = OneParameter(tcp.Identifier, out List<KeyValuePair<string, object>> listKey);
                    await ExecuteStatementAsync(cmd, "DELETE FROM tcp_endpoint_origins WHERE endpoint_identifier = " + endpointKey, listKey, token).ConfigureAwait(false);
                    await ExecuteStatementAsync(cmd, "DELETE FROM tcp_endpoint_cidrs WHERE endpoint_identifier = " + endpointKey, listKey, token).ConfigureAwait(false);
                    HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                    int order = 0;
                    foreach (string origin in tcp.OriginServers)
                    {
                        if (String.IsNullOrEmpty(origin) || !seen.Add(origin)) continue;
                        List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
                        string sql = "INSERT INTO tcp_endpoint_origins (endpoint_identifier, origin_identifier, sort_order) VALUES ("
                            + AddParameter(parameters, tcp.Identifier) + ", " + AddParameter(parameters, origin) + ", " + AddParameter(parameters, order) + ")";
                        await ExecuteStatementAsync(cmd, sql, parameters, token).ConfigureAwait(false);
                        order++;
                    }
                    order = 0;
                    foreach (string cidr in tcp.IpFilter.Cidrs)
                    {
                        if (String.IsNullOrWhiteSpace(cidr)) continue;
                        List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
                        string sql = "INSERT INTO tcp_endpoint_cidrs (endpoint_identifier, sort_order, cidr) VALUES ("
                            + AddParameter(parameters, tcp.Identifier) + ", " + AddParameter(parameters, order) + ", " + AddParameter(parameters, cidr.Trim()) + ")";
                        await ExecuteStatementAsync(cmd, sql, parameters, token).ConfigureAwait(false);
                        order++;
                    }
                }

                // Blocked headers are names only, so they are replaced as a whole.
                await ExecuteStatementAsync(cmd, "DELETE FROM blocked_headers", null, token).ConfigureAwait(false);
                HashSet<string> headers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string header in replacement.BlockedHeaders)
                {
                    if (String.IsNullOrEmpty(header) || !headers.Add(header)) continue;
                    List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
                    await ExecuteStatementAsync(cmd, "INSERT INTO blocked_headers (header_name) VALUES (" + AddParameter(parameters, header) + ")", parameters, token).ConfigureAwait(false);
                }

                // Every row left is part of the configuration the host defined.
                foreach (string table in new[] { "origin_servers", "api_endpoints", "tcp_endpoints", "blocked_headers" })
                {
                    List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
                    await ExecuteStatementAsync(cmd, "UPDATE " + table + " SET settings_file = " + AddParameter(parameters, marked), parameters, token).ConfigureAwait(false);
                }
            }, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public virtual async Task WriteAnalyticsAsync(string instanceId, string? version, int flushIntervalSeconds, DateTime flushUtc, IReadOnlyList<Analytics.AnalyticsStoredBucket> buckets, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            ArgumentNullException.ThrowIfNull(buckets);

            AnalyticsTableAccess access = AnalyticsAccess();
            await RunInTransactionAsync(cmd => access.WriteAsync(cmd, instanceId, version, flushIntervalSeconds, NormalizeUtc(flushUtc), buckets, token), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public virtual Task<List<Analytics.AnalyticsStoredBucket>> ReadAnalyticsBucketsAsync(Analytics.AnalyticsBucketQuery query, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(query);
            return AnalyticsAccess().ReadAsync(CreateEnumerationCommandAsync, query, token);
        }

        /// <inheritdoc />
        public virtual Task<List<Analytics.AnalyticsInstanceInfo>> ReadAnalyticsInstancesAsync(CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            return AnalyticsAccess().ReadInstancesAsync(CreateEnumerationCommandAsync, token);
        }

        /// <inheritdoc />
        public virtual Task<DateTime?> ReadAnalyticsOldestBucketAsync(int bucketMinutes, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            return AnalyticsAccess().ReadOldestBucketAsync(CreateEnumerationCommandAsync, bucketMinutes, token);
        }

        /// <inheritdoc />
        public virtual Task<int> DeleteAnalyticsOlderThanAsync(int bucketMinutes, DateTime cutoffUtc, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            return AnalyticsAccess().PruneAsync(CreateEnumerationCommandAsync, bucketMinutes, NormalizeUtc(cutoffUtc), token);
        }

        /// <inheritdoc />
        public virtual Task<int> DeleteAllAnalyticsAsync(CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            return AnalyticsAccess().DeleteAllAsync(CreateEnumerationCommandAsync, token);
        }

        /// <inheritdoc />
        public virtual async Task WriteAnalyticsSamplesAsync(IReadOnlyList<Analytics.AnalyticsSampleRow> rows, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(rows);
            if (rows.Count == 0) return;
            AnalyticsTableAccess access = AnalyticsAccess();
            await RunInTransactionAsync(cmd => access.WriteSamplesAsync(cmd, rows, token), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public virtual Task<List<Analytics.AnalyticsSampleRow>> ReadAnalyticsSamplesAsync(Analytics.AnalyticsSampleQuery query, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(query);
            return AnalyticsAccess().ReadSamplesAsync(CreateEnumerationCommandAsync, query, token);
        }

        /// <inheritdoc />
        public virtual Task<int> DeleteAnalyticsSamplesOlderThanAsync(int bucketMinutes, DateTime cutoffUtc, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            return AnalyticsAccess().PruneSamplesAsync(CreateEnumerationCommandAsync, bucketMinutes, NormalizeUtc(cutoffUtc), token);
        }

        /// <inheritdoc />
        public virtual async Task InsertSlowRequestsAsync(IReadOnlyList<SlowRequest> requests, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(requests);
            if (requests.Count == 0) return;
            AnalyticsTableAccess access = AnalyticsAccess();
            await RunInTransactionAsync(cmd => access.InsertSlowRequestsAsync(cmd, requests, token), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public virtual Task<int> DeleteSlowRequestsOlderThanAsync(DateTime cutoffUtc, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            return AnalyticsAccess().PruneSlowRequestsAsync(CreateEnumerationCommandAsync, NormalizeUtc(cutoffUtc), token);
        }

        /// <inheritdoc />
        public virtual Task<EnumerationResult<SlowRequest>> EnumerateSlowRequestsAsync(SlowRequestEnumerationQuery? query, CancellationToken token = default)
        {
            return EnumerateAsync<SlowRequest>(query ?? new SlowRequestEnumerationQuery(), token);
        }

        /// <inheritdoc />
        public virtual Task<long?> ReadAnalyticsStoredBytesAsync(CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            return AnalyticsAccess().ReadStoredBytesAsync(CreateEnumerationCommandAsync, DatabaseType, token);
        }

        /// <inheritdoc />
        public virtual Task<Analytics.StorageDatabaseInfo> ReadStorageDatabaseAsync(CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            return StorageAccess().ReadDatabaseAsync(CreateEnumerationCommandAsync, DatabaseType, token);
        }

        /// <inheritdoc />
        public virtual Task<long> CountStorageRowsAsync(Analytics.StorageRowQuery query, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(query);
            return StorageAccess().CountAsync(CreateEnumerationCommandAsync, query, token);
        }

        /// <inheritdoc />
        public virtual Task<DateTime?> ReadStorageOldestAsync(Analytics.StorageRowQuery query, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(query);
            return StorageAccess().OldestAsync(CreateEnumerationCommandAsync, query, token);
        }

        /// <inheritdoc />
        public virtual Task<double?> SampleStorageRowBytesAsync(Analytics.StorageRowQuery query, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(query);
            return StorageAccess().SampleRowBytesAsync(CreateEnumerationCommandAsync, DatabaseType, query, token);
        }

        /// <summary>
        /// Dispose of the database driver.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Async dispose of the database driver.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            await DisposeAsyncCore().ConfigureAwait(false);
            Dispose(false);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Serialize a history record's redaction marks for the <c>request_history.redactions</c> column (v7.4.0).
        /// </summary>
        /// <param name="marks">Marks; may be null.</param>
        /// <returns>JSON text, or null when there are none.</returns>
        protected static string? SerializeRedactions(List<HistoryRedactionMark>? marks)
        {
            if (marks == null || marks.Count == 0) return null;
            return System.Text.Json.JsonSerializer.Serialize(marks);
        }

        /// <summary>
        /// Read the <c>request_history.redactions</c> column (v7.4.0).
        /// </summary>
        /// <param name="json">Column text; may be null.</param>
        /// <returns>The marks, or null when the column is empty or unreadable.</returns>
        protected static List<HistoryRedactionMark>? DeserializeRedactions(string? json)
        {
            if (String.IsNullOrWhiteSpace(json)) return null;
            try
            {
                List<HistoryRedactionMark>? marks = System.Text.Json.JsonSerializer.Deserialize<List<HistoryRedactionMark>>(json);
                return marks == null || marks.Count == 0 ? null : marks;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Parse a stored origin <c>type</c> column value. Null, empty, or unknown text is <see cref="OriginTypeEnum.Http"/>,
        /// the default for rows written before the column existed.
        /// </summary>
        /// <param name="value">Stored value; may be null.</param>
        /// <returns>Origin type.</returns>
        protected static OriginTypeEnum ParseOriginType(string? value)
        {
            if (!String.IsNullOrEmpty(value) && Enum.TryParse(value, true, out OriginTypeEnum parsed) && Enum.IsDefined(parsed))
                return parsed;
            return OriginTypeEnum.Http;
        }

        /// <summary>
        /// Parse a stored load-balancing mode. Null, empty, or unknown text is <see cref="LoadBalancingMode.RoundRobin"/>.
        /// </summary>
        /// <param name="value">Stored value; may be null.</param>
        /// <returns>Mode.</returns>
        protected static LoadBalancingMode ParseLoadBalancing(string? value)
        {
            if (!String.IsNullOrEmpty(value) && Enum.TryParse(value, true, out LoadBalancingMode parsed) && Enum.IsDefined(parsed))
                return parsed;
            return LoadBalancingMode.RoundRobin;
        }

        /// <summary>
        /// Parse a stored PROXY protocol setting. Null, empty, or unknown text is <see cref="TcpProxyProtocolEnum.None"/>.
        /// </summary>
        /// <param name="value">Stored value; may be null.</param>
        /// <returns>Setting.</returns>
        protected static TcpProxyProtocolEnum ParseProxyProtocol(string? value)
        {
            if (!String.IsNullOrEmpty(value) && Enum.TryParse(value, true, out TcpProxyProtocolEnum parsed) && Enum.IsDefined(parsed))
                return parsed;
            return TcpProxyProtocolEnum.None;
        }

        /// <summary>
        /// Parse a stored TCP close reason. Null, empty, or unknown text is <see cref="TcpCloseReasonEnum.ClientFin"/>.
        /// </summary>
        /// <param name="value">Stored value; may be null.</param>
        /// <returns>Close reason.</returns>
        protected static TcpCloseReasonEnum ParseCloseReason(string? value)
        {
            if (!String.IsNullOrEmpty(value) && Enum.TryParse(value, true, out TcpCloseReasonEnum parsed) && Enum.IsDefined(parsed))
                return parsed;
            return TcpCloseReasonEnum.ClientFin;
        }

        /// <summary>
        /// Parse a stored TCP outcome group. Null, empty, or unknown text is <see cref="TcpOutcomeEnum.Clean"/>.
        /// </summary>
        /// <param name="value">Stored value; may be null.</param>
        /// <returns>Outcome.</returns>
        protected static TcpOutcomeEnum ParseOutcome(string? value)
        {
            if (!String.IsNullOrEmpty(value) && Enum.TryParse(value, true, out TcpOutcomeEnum parsed) && Enum.IsDefined(parsed))
                return parsed;
            return TcpOutcomeEnum.Clean;
        }

        /// <summary>
        /// Parse a stored IP filter mode. Null, empty, or unknown text is <see cref="Policies.IpFilterModeEnum.Allow"/>.
        /// </summary>
        /// <param name="value">Stored value; may be null.</param>
        /// <returns>Mode.</returns>
        protected static Policies.IpFilterModeEnum ParseIpFilterMode(string? value)
        {
            if (!String.IsNullOrEmpty(value) && Enum.TryParse(value, true, out Policies.IpFilterModeEnum parsed) && Enum.IsDefined(parsed))
                return parsed;
            return Policies.IpFilterModeEnum.Allow;
        }

        /// <summary>
        /// Add to the count of orphan rows removed from a table during schema initialization.
        /// </summary>
        /// <param name="table">Table name.</param>
        /// <param name="count">Rows removed.</param>
        protected void RecordOrphanRowsRemoved(string table, int count)
        {
            if (String.IsNullOrEmpty(table) || count <= 0) return;
            lock (Lock)
            {
                _OrphanRowsRemoved.TryGetValue(table, out int existing);
                _OrphanRowsRemoved[table] = existing + count;
            }
        }

        /// <summary>
        /// Create a command for the shared enumeration builder. A driver may wait here for exclusive use of its
        /// connection; the caller disposes the command (after any reader it opened), which ends that use.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Command; the caller disposes it.</returns>
        protected abstract Task<DbCommand> CreateEnumerationCommandAsync(CancellationToken token);

        /// <summary>
        /// Run statements in one transaction: the body gets a command bound to the transaction's connection, may run
        /// any number of statements on it, and the transaction commits when the body completes (rolls back when it
        /// throws).
        /// </summary>
        /// <param name="body">Statements to run.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        protected abstract Task RunInTransactionAsync(Func<DbCommand, Task> body, CancellationToken token);

        /// <summary>
        /// The column values the driver stores for a configuration row (an <see cref="OriginServerConfig"/>,
        /// <see cref="ApiEndpointConfig"/>, <see cref="EndpointRoute"/>, <see cref="EndpointOriginMapping"/>,
        /// <see cref="UrlRewrite"/>, or <see cref="TcpEndpointConfig"/>), by column name, in the dialect's value types:
        /// the same values its insert writes. Used by <see cref="ReplaceConfigurationAsync"/>.
        /// </summary>
        /// <param name="record">Row. Cannot be null.</param>
        /// <returns>Column values; a null value stores NULL. Never null.</returns>
        protected abstract Dictionary<string, object?> ConfigurationColumnValues(object record);

        /// <summary>
        /// The drain options stored in an origin row (7.2.0): the <c>drain_deadline_ms</c>,
        /// <c>drain_close_websockets</c>, and <c>drain_websocket_close_code</c> columns. All NULL (a drain without options,
        /// or a row written before 7.2.0) reads as null.
        /// </summary>
        /// <param name="deadlineMs">drain_deadline_ms.</param>
        /// <param name="closeWebSockets">drain_close_websockets.</param>
        /// <param name="closeCode">drain_websocket_close_code.</param>
        /// <returns>Options, or null when every column is NULL.</returns>
        protected static OriginDrainOptions? ReadDrainOptions(int? deadlineMs, bool? closeWebSockets, int? closeCode)
        {
            if (!deadlineMs.HasValue && !closeWebSockets.HasValue && !closeCode.HasValue) return null;
            OriginDrainOptions options = new OriginDrainOptions
            {
                DeadlineMs = deadlineMs,
                CloseWebSockets = closeWebSockets ?? false
            };
            if (closeCode.HasValue) options.WebSocketCloseCode = closeCode.Value;
            return options;
        }

        /// <summary>
        /// Map the current row of a reader produced by <see cref="CreateEnumerationCommandAsync"/> to a record.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="reader">Reader positioned on a row.</param>
        /// <returns>Record.</returns>
        protected abstract T MapEnumerationRecord<T>(DbDataReader reader) where T : class;

        /// <summary>
        /// The dialect's SQL expression for the time series bucket a row falls in: the whole number of
        /// <paramref name="intervalSeconds"/> between the window start and the column, as an integer. Used to read a
        /// window in one grouped query when the column's index does not cover the aggregated columns. Default: null,
        /// which reads one index range per bucket instead (cheaper on SQLite, where computing a value per row costs
        /// more than looking the row up).
        /// </summary>
        /// <param name="column">Timestamp column name (a fixed identifier, never user input).</param>
        /// <param name="startParameter">Parameter name holding the window start.</param>
        /// <param name="intervalSeconds">Bucket width in seconds.</param>
        /// <returns>SQL expression, or null.</returns>
        protected virtual string? BucketIndexExpression(string column, string startParameter, int intervalSeconds)
        {
            return null;
        }

        /// <summary>
        /// The dialect's SQL for a stored UTC timestamp column in a read of many rows' times, read back with
        /// <see cref="ReadIntervalTime"/>. Default: the column itself.
        /// </summary>
        /// <param name="column">Timestamp column name (a fixed identifier, never user input).</param>
        /// <returns>SQL expression.</returns>
        protected virtual string IntervalTimeExpression(string column)
        {
            return column;
        }

        /// <summary>
        /// Read a value selected with <see cref="IntervalTimeExpression"/> as a UTC time, exact to the stored
        /// precision. Default: the provider's <see cref="DateTime"/>, marked UTC.
        /// </summary>
        /// <param name="reader">Reader positioned on a row.</param>
        /// <param name="ordinal">Column ordinal; the value is not NULL.</param>
        /// <returns>UTC time.</returns>
        protected virtual DateTime ReadIntervalTime(DbDataReader reader, int ordinal)
        {
            return DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc);
        }

        /// <summary>
        /// The dialect's paging clause, appended after ORDER BY. Default: <c>LIMIT {limit} OFFSET {offset}</c>
        /// (SQLite and PostgreSQL).
        /// </summary>
        /// <param name="limitParameter">Parameter name holding the page size.</param>
        /// <param name="offsetParameter">Parameter name holding the offset.</param>
        /// <returns>SQL fragment.</returns>
        protected virtual string PageClause(string limitParameter, string offsetParameter)
        {
            return "LIMIT " + limitParameter + " OFFSET " + offsetParameter;
        }

        /// <summary>
        /// A DELETE of the rows whose primary key a bounded SELECT returns (one chunk of a history cleanup). Default:
        /// <c>DELETE FROM {table} WHERE {key} IN ({select})</c>, which SQLite runs as primary key lookups.
        /// </summary>
        /// <param name="table">Table name.</param>
        /// <param name="primaryKey">Primary key column.</param>
        /// <param name="select">SELECT of at most one chunk of primary keys.</param>
        /// <returns>SQL statement.</returns>
        protected virtual string ChunkDeleteStatement(string table, string primaryKey, string select)
        {
            return "DELETE FROM " + table + " WHERE " + primaryKey + " IN (" + select + ")";
        }

        /// <summary>
        /// Representation of a UTC timestamp parameter compared against timestamp columns. Default: the
        /// <see cref="DateTime"/> itself (UTC kind).
        /// </summary>
        /// <param name="utc">UTC timestamp.</param>
        /// <returns>Parameter value.</returns>
        protected virtual object ToDateTimeParameter(DateTime utc)
        {
            return utc;
        }

        /// <summary>
        /// Representation of a boolean parameter compared against boolean columns. Default: the
        /// <see cref="bool"/> itself.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Parameter value.</returns>
        protected virtual object ToBooleanParameter(bool value)
        {
            return value;
        }

        /// <summary>
        /// Adjust a generated enumeration parameter (for example its DbType) for the dialect. Default: no change.
        /// </summary>
        /// <param name="parameter">Parameter, with its name and value already set.</param>
        /// <param name="value">Value.</param>
        protected virtual void ConfigureEnumerationParameter(DbParameter parameter, object value)
        {
        }

        /// <summary>
        /// Escape LIKE wildcards in a literal so it matches itself. The escape character is <c>!</c> (every
        /// generated LIKE uses <c>ESCAPE '!'</c>). Default escapes <c>!</c>, <c>%</c>, and <c>_</c>.
        /// </summary>
        /// <param name="literal">Literal text.</param>
        /// <returns>Escaped text.</returns>
        protected virtual string EscapeLikeLiteral(string literal)
        {
            return literal.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");
        }

        /// <summary>
        /// Visit every record of a type, page by page (1000 records per query, keyset paging in creation order).
        /// For in-process work that must see every row; never collect the output into a single response.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records.</returns>
        protected async IAsyncEnumerable<T> WalkAsync<T>([EnumeratorCancellation] CancellationToken token = default) where T : class
        {
            EnumerationTable table = EnumerationTable.For<T>();
            EnumerationQuery query = WalkQuery();
            while (true)
            {
                EnumerationResult<T> page = await EnumerateAsync<T>(query, token).ConfigureAwait(false);
                foreach (T item in page.Objects) yield return item;
                if (page.EndOfResults || page.Objects.Count == 0) yield break;
                query.ContinuationToken = ContinuationTokenCodec.Encode(table.KeyOf(page.Objects[page.Objects.Count - 1]));
            }
        }

        /// <summary>
        /// Dispose pattern implementation.
        /// </summary>
        /// <param name="disposing">Whether disposing managed resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!Disposed)
            {
                if (disposing)
                {
                    // Dispose managed resources
                }
                Disposed = true;
            }
        }

        /// <summary>
        /// Async dispose implementation.
        /// </summary>
        protected virtual async ValueTask DisposeAsyncCore()
        {
            await CloseAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Throws if the driver has been disposed.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown if disposed.</exception>
        protected void ThrowIfDisposed()
        {
            if (Disposed)
                throw new ObjectDisposedException(GetType().Name);
        }

        /// <summary>
        /// Throws if the connection is not open.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown if not connected.</exception>
        protected void ThrowIfNotConnected()
        {
            if (!IsOpen)
                throw new InvalidOperationException("Database connection is not open.");
        }

        #endregion

        #region Private-Methods

        private static EnumerationQuery WalkQuery()
        {
            EnumerationQuery query = new EnumerationQuery();
            query.MaxResults = EnumerationQuery.MaximumMaxResults;
            query.Ordering = EnumerationOrderEnum.CreatedAscending;
            return query;
        }

        /// <summary>
        /// Normalize a timestamp to UTC before it is stored or compared. A local time is converted; an
        /// unspecified time is taken to be UTC already.
        /// </summary>
        /// <param name="value">Timestamp.</param>
        /// <returns>The same instant with <see cref="DateTimeKind.Utc"/>.</returns>
        protected static DateTime NormalizeUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            if (value.Kind == DateTimeKind.Unspecified) return DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return value;
        }

        /// <summary>
        /// Normalize an optional timestamp to UTC before it is stored or compared.
        /// </summary>
        /// <param name="value">Timestamp, or null.</param>
        /// <returns>The same instant with <see cref="DateTimeKind.Utc"/>, or null.</returns>
        protected static DateTime? NormalizeUtc(DateTime? value)
        {
            if (value == null) return null;
            return NormalizeUtc(value.Value);
        }

        private StorageTableAccess StorageAccess()
        {
            StorageTableAccess? access = _StorageAccess;
            if (access == null)
            {
                access = new StorageTableAccess(ToDateTimeParameter, ConfigureEnumerationParameter);
                _StorageAccess = access;
            }
            return access;
        }

        private AnalyticsTableAccess AnalyticsAccess()
        {
            AnalyticsTableAccess? access = _AnalyticsAccess;
            if (access == null)
            {
                access = new AnalyticsTableAccess(ToDateTimeParameter, ConfigureEnumerationParameter);
                _AnalyticsAccess = access;
            }
            return access;
        }

        // Requests (or management API calls) in the aggregator's window counted per bucket by the database: one range
        // aggregate per bucket on the raw timestamp column, so each is an index range scan and no rows are read here.
        private Task FillTimeSeriesAsync(string table, TimeSeriesAggregator aggregator, CancellationToken token)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(aggregator);

            return ReadBucketAggregatesAsync(
                table,
                "timestamp_utc",
                aggregator.StartUtc,
                aggregator.EndUtc,
                aggregator.IntervalMinutes,
                aggregator.BucketCount,
                true,
                parameters => "COUNT(*), SUM(CASE WHEN success = " + AddParameter(parameters, ToBooleanParameter(true)) + " THEN 1 ELSE 0 END), SUM(duration_ms)",
                (index, reader) => aggregator.AddBucket(index, Int64Of(reader, 1), Int64Of(reader, 2), DoubleOf(reader, 3)),
                token);
        }

        // Runs one aggregate per bucket of [startUtc, endUtc) (bucket i covers start + i * interval up to the next
        // boundary or the end), combined with UNION ALL in groups of BucketsPerStatement. Bucket boundaries are
        // parameters compared with the raw column, so every aggregate is an index range scan; this is much cheaper than
        // computing a bucket number per row and grouping by it. Column 0 of each row is the bucket index; the
        // aggregates the select list builds (with its own parameters) follow. When the column's index does not cover
        // the aggregated columns, every row is a table lookup through the index; a dialect with a bucket expression
        // (PostgreSQL, whose parallel scan is far cheaper than those lookups) then reads the window in one grouped
        // query instead.
        private async Task ReadBucketAggregatesAsync(
            string table,
            string column,
            DateTime startUtc,
            DateTime endUtc,
            int intervalMinutes,
            int bucketCount,
            bool indexCovers,
            Func<List<KeyValuePair<string, object>>, string> selectList,
            Action<long, DbDataReader> onBucket,
            CancellationToken token)
        {
            DateTime start = NormalizeUtc(startUtc);
            DateTime end = NormalizeUtc(endUtc);
            long intervalTicks = TimeSpan.FromMinutes(Math.Max(1, intervalMinutes)).Ticks;
            if (!indexCovers && bucketCount > 0)
            {
                List<KeyValuePair<string, object>> grouped = new List<KeyValuePair<string, object>>();
                string startParameter = AddParameter(grouped, ToDateTimeParameter(start));
                string? bucket = BucketIndexExpression(column, startParameter, Math.Max(1, intervalMinutes) * 60);
                if (bucket != null)
                {
                    string aggregates = selectList(grouped);
                    using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
                    {
                        cmd.CommandText = "SELECT " + bucket + ", " + aggregates + " FROM " + table
                            + " WHERE " + RangeClause(column, start, end, grouped) + " GROUP BY 1";
                        ApplyParameters(cmd, grouped);
                        using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                onBucket(Math.Clamp(Int64Of(reader, 0), 0, bucketCount - 1), reader);
                            }
                        }
                    }
                    return;
                }
            }
            for (int first = 0; first < bucketCount; first += BucketsPerStatement)
            {
                int last = Math.Min(bucketCount, first + BucketsPerStatement);
                List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
                string aggregates = selectList(parameters);
                List<string> arms = new List<string>();
                for (int i = first; i < last; i++)
                {
                    DateTime bucketStart = start.AddTicks(intervalTicks * i);
                    if (bucketStart >= end) break;
                    DateTime bucketEnd = start.AddTicks(intervalTicks * (i + 1));
                    if (bucketEnd > end) bucketEnd = end;
                    arms.Add("SELECT " + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", " + aggregates
                        + " FROM " + table + " WHERE " + RangeClause(column, bucketStart, bucketEnd, parameters));
                }
                if (arms.Count == 0) break;

                using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
                {
                    cmd.CommandText = String.Join(" UNION ALL ", arms);
                    ApplyParameters(cmd, parameters);
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            onBucket(Int64Of(reader, 0), reader);
                        }
                    }
                }
            }
        }

        private static long Int64Of(DbDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? 0 : Convert.ToInt64(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);
        }

        private static double DoubleOf(DbDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? 0 : Convert.ToDouble(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);
        }

        private string RangeClause(string column, DateTime startUtc, DateTime endUtc, List<KeyValuePair<string, object>> parameters)
        {
            return column + " >= " + AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(startUtc)))
                + " AND " + column + " < " + AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(endUtc)));
        }

        // The list with the first entry naming from (or to) replaced by to and later ones dropped, so to appears once;
        // null when the list does not name from.
        private static List<string>? RenameInList(List<string>? listeners, string from, string to)
        {
            if (listeners == null) return null;
            bool names = false;
            foreach (string id in listeners)
            {
                if (String.Equals(id, from, StringComparison.OrdinalIgnoreCase)) names = true;
            }
            if (!names) return null;

            List<string> result = new List<string>();
            bool placed = false;
            foreach (string id in listeners)
            {
                if (String.Equals(id, from, StringComparison.OrdinalIgnoreCase) || String.Equals(id, to, StringComparison.OrdinalIgnoreCase))
                {
                    if (!placed) result.Add(to);
                    placed = true;
                    continue;
                }
                result.Add(id);
            }
            return result;
        }

        private async Task SetSettingsFileMarkAsync(DbCommand cmd, string tableName, string keyColumn, string key, bool marked, CancellationToken token)
        {
            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            cmd.CommandText = "UPDATE " + tableName + " SET settings_file = " + AddParameter(parameters, ToBooleanParameter(marked))
                + " WHERE " + keyColumn + " = " + AddParameter(parameters, key);
            cmd.Parameters.Clear();
            ApplyParameters(cmd, parameters);
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        private static string OneParameter(object value, out List<KeyValuePair<string, object>> parameters)
        {
            parameters = new List<KeyValuePair<string, object>>();
            return AddParameter(parameters, value);
        }

        private async Task<int> ExecuteStatementAsync(DbCommand cmd, string sql, List<KeyValuePair<string, object>>? parameters, CancellationToken token)
        {
            cmd.CommandText = sql;
            cmd.Parameters.Clear();
            if (parameters != null) ApplyParameters(cmd, parameters);
            return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        private static async Task<HashSet<string>> ReadKeysAsync(DbCommand cmd, string sql, CancellationToken token)
        {
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            cmd.CommandText = sql;
            cmd.Parameters.Clear();
            using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                    if (!reader.IsDBNull(0)) keys.Add(reader.GetString(0));
            }
            return keys;
        }

        private async Task DeleteByKeyAsync(DbCommand cmd, string table, string keyColumn, string key, CancellationToken token)
        {
            string name = OneParameter(key, out List<KeyValuePair<string, object>> parameters);
            await ExecuteStatementAsync(cmd, "DELETE FROM " + table + " WHERE " + keyColumn + " = " + name, parameters, token).ConfigureAwait(false);
        }

        private async Task InsertValuesAsync(DbCommand cmd, string table, Dictionary<string, object?> values, CancellationToken token)
        {
            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            List<string> columns = new List<string>();
            List<string> names = new List<string>();
            foreach (KeyValuePair<string, object?> kvp in values)
            {
                columns.Add(kvp.Key);
                names.Add(AddParameter(parameters, kvp.Value ?? DBNull.Value));
            }
            await ExecuteStatementAsync(cmd, "INSERT INTO " + table + " (" + String.Join(", ", columns) + ") VALUES (" + String.Join(", ", names) + ")", parameters, token).ConfigureAwait(false);
        }

        // Update the stored row in place (leaving the key and the kept columns alone), or insert it when it is new.
        private async Task UpsertAsync(DbCommand cmd, string table, string keyColumn, string key, Dictionary<string, object?> values, bool stored, string[] keep, CancellationToken token)
        {
            if (!stored)
            {
                await InsertValuesAsync(cmd, table, values, token).ConfigureAwait(false);
                return;
            }

            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            List<string> assignments = new List<string>();
            foreach (KeyValuePair<string, object?> kvp in values)
            {
                if (String.Equals(kvp.Key, keyColumn, StringComparison.Ordinal) || keep.Contains(kvp.Key, StringComparer.Ordinal)) continue;
                assignments.Add(kvp.Key + " = " + AddParameter(parameters, kvp.Value ?? DBNull.Value));
            }
            string sql = "UPDATE " + table + " SET " + String.Join(", ", assignments) + " WHERE " + keyColumn + " = " + AddParameter(parameters, key);
            await ExecuteStatementAsync(cmd, sql, parameters, token).ConfigureAwait(false);
        }

        private static string AddParameter(List<KeyValuePair<string, object>> parameters, object value)
        {
            string name = "@e" + parameters.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            parameters.Add(new KeyValuePair<string, object>(name, value));
            return name;
        }

        private void ApplyParameters(DbCommand cmd, List<KeyValuePair<string, object>> parameters)
        {
            foreach (KeyValuePair<string, object> kvp in parameters)
            {
                DbParameter parameter = cmd.CreateParameter();
                parameter.ParameterName = kvp.Key;
                parameter.Value = kvp.Value;
                ConfigureEnumerationParameter(parameter, kvp.Value);
                cmd.Parameters.Add(parameter);
            }
        }

        private async Task<long> ExecuteCountAsync(string sql, List<KeyValuePair<string, object>> parameters, CancellationToken token)
        {
            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                ApplyParameters(cmd, parameters);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result is DBNull ? 0 : Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        private async Task<bool> KeyExistsAsync(EnumerationTable table, object keyValue, CancellationToken token)
        {
            List<KeyValuePair<string, object>> parameters = new List<KeyValuePair<string, object>>();
            string name = AddParameter(parameters, keyValue);
            long count = await ExecuteCountAsync(
                "SELECT COUNT(*) FROM " + table.TableName + " WHERE " + table.PrimaryKey + " = " + name,
                parameters,
                token).ConfigureAwait(false);
            return count > 0;
        }

        // Deletes the rows matching the WHERE clause, oldest first (time column, then primary key: the order of the
        // composite history indexes, so each chunk is an index range scan), one statement per chunk, each committing on
        // its own. The pacer chooses each chunk's size and the waits between statements, so the history writers (which
        // share the SQLite connection) get the database most of the time; it stops when a statement deletes fewer rows
        // than asked. Null uses a new default pacer (time-budgeted chunks and pauses, no writer queue to watch).
        private async Task<int> DeleteInChunksAsync(
            string table,
            string primaryKey,
            string timeColumn,
            string where,
            List<KeyValuePair<string, object>> parameters,
            HistoryCleanupPacer? pacer,
            CancellationToken token)
        {
            HistoryCleanupPacer effective = pacer ?? new HistoryCleanupPacer();
            return await effective.RunAsync(async (chunkSize, chunkToken) =>
            {
                List<KeyValuePair<string, object>> chunkParameters = new List<KeyValuePair<string, object>>(parameters);
                string limit = AddParameter(chunkParameters, chunkSize);
                string sql = ChunkDeleteStatement(table, primaryKey, "SELECT " + primaryKey + " FROM " + table
                    + " WHERE " + where + " ORDER BY " + timeColumn + ", " + primaryKey + " LIMIT " + limit);
                using (DbCommand cmd = await CreateEnumerationCommandAsync(chunkToken).ConfigureAwait(false))
                {
                    cmd.CommandText = sql;
                    ApplyParameters(cmd, chunkParameters);
                    return await cmd.ExecuteNonQueryAsync(chunkToken).ConfigureAwait(false);
                }
            }, token).ConfigureAwait(false);
        }

        // Rows strictly after the record whose primary key is in keyParameter, in the given order. The record's sort
        // key is resolved in SQL with a scalar subquery, so no value round-trips through the client.
        private static string KeysetPredicate(EnumerationTable table, string sortExpression, bool ascending, string keyParameter)
        {
            string op = ascending ? ">" : "<";
            if (sortExpression == table.PrimaryKey) return table.PrimaryKey + " " + op + " " + keyParameter;

            string anchor = "(SELECT " + sortExpression + " FROM " + table.TableName + " WHERE " + table.PrimaryKey + " = " + keyParameter + ")";
            return "(" + sortExpression + " " + op + " " + anchor
                + " OR (" + sortExpression + " = " + anchor + " AND " + table.PrimaryKey + " " + op + " " + keyParameter + "))";
        }

        // Adds the WHERE clauses for the query's base and typed filters. Returns true when the query can match
        // nothing (an unknown endpoint or origin GUID), so the caller can skip the database round trips.
        private async Task<bool> BuildFiltersAsync(
            EnumerationTable table,
            EnumerationQuery query,
            List<string> clauses,
            List<KeyValuePair<string, object>> parameters,
            CancellationToken token)
        {
            if (table.CreatedColumn != null)
            {
                if (query.CreatedAfterUtc.HasValue)
                    clauses.Add(table.CreatedColumn + " >= " + AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(query.CreatedAfterUtc.Value))));
                if (query.CreatedBeforeUtc.HasValue)
                    clauses.Add(table.CreatedColumn + " < " + AddParameter(parameters, ToDateTimeParameter(NormalizeUtc(query.CreatedBeforeUtc.Value))));
            }

            if (!String.IsNullOrEmpty(query.Search) && table.SearchColumns.Count > 0)
            {
                string pattern = AddParameter(parameters, "%" + EscapeLikeLiteral(query.Search.ToLowerInvariant()) + "%");
                List<string> alternatives = new List<string>();
                foreach (string column in table.SearchColumns)
                    alternatives.Add("LOWER(" + column + ") LIKE " + pattern + " ESCAPE '!'");
                clauses.Add("(" + String.Join(" OR ", alternatives) + ")");
            }

            switch (query)
            {
                case OriginEnumerationQuery origin:
                    if (origin.Type.HasValue)
                    {
                        if (!Enum.IsDefined(typeof(OriginTypeEnum), origin.Type.Value))
                            throw new EnumerationQueryException("type", "Invalid 'type': '" + origin.Type.Value + "' is not one of Http, Tcp.");
                        AddEquals(clauses, parameters, "type", origin.Type.Value.ToString());
                    }
                    break;

                case RouteEnumerationQuery route:
                    AddEquals(clauses, parameters, "endpoint_identifier", route.EndpointIdentifier);
                    AddMethod(clauses, parameters, route.HttpMethod);
                    break;

                case MappingEnumerationQuery mapping:
                    AddEquals(clauses, parameters, "endpoint_identifier", mapping.EndpointIdentifier);
                    AddEquals(clauses, parameters, "origin_identifier", mapping.OriginIdentifier);
                    break;

                case RewriteEnumerationQuery rewrite:
                    AddEquals(clauses, parameters, "endpoint_identifier", rewrite.EndpointIdentifier);
                    AddMethod(clauses, parameters, rewrite.HttpMethod);
                    break;

                case UserEnumerationQuery user:
                    if (user.Active.HasValue)
                        clauses.Add("active = " + AddParameter(parameters, ToBooleanParameter(user.Active.Value)));
                    break;

                case CredentialEnumerationQuery credential:
                    if (credential.UserGUID.HasValue)
                        clauses.Add("user_guid = " + AddParameter(parameters, credential.UserGUID.Value.ToString()));
                    if (credential.Active.HasValue)
                        clauses.Add("active = " + AddParameter(parameters, ToBooleanParameter(credential.Active.Value)));
                    break;

                case RequestHistoryEnumerationQuery history:
                    AddEquals(clauses, parameters, "endpoint_identifier", history.EndpointIdentifier);
                    AddEquals(clauses, parameters, "origin_identifier", history.OriginIdentifier);
                    AddEquals(clauses, parameters, "listener_id", history.ListenerId);
                    if (history.EndpointGUID.HasValue)
                    {
                        Guid guid = history.EndpointGUID.Value;
                        ApiEndpointConfig? endpoint = await SelectFirstAsync<ApiEndpointConfig>(e => e.GUID == guid, token).ConfigureAwait(false);
                        string? identifier = endpoint?.Identifier
                            ?? await ResolveHistoryIdentifierAsync("endpoint_identifier", guid, token).ConfigureAwait(false);
                        if (identifier == null) return true;
                        AddEquals(clauses, parameters, "endpoint_identifier", identifier);
                    }
                    if (history.OriginGUID.HasValue)
                    {
                        Guid guid = history.OriginGUID.Value;
                        OriginServerConfig? origin = await SelectFirstAsync<OriginServerConfig>(o => o.GUID == guid, token).ConfigureAwait(false);
                        string? identifier = origin?.Identifier
                            ?? await ResolveHistoryIdentifierAsync("origin_identifier", guid, token).ConfigureAwait(false);
                        if (identifier == null) return true;
                        AddEquals(clauses, parameters, "origin_identifier", identifier);
                    }
                    AddMethod(clauses, parameters, history.HttpMethod);
                    if (history.Success.HasValue)
                        clauses.Add("success = " + AddParameter(parameters, ToBooleanParameter(history.Success.Value)));
                    if (!String.IsNullOrWhiteSpace(history.StatusFilter))
                    {
                        if (!StatusCodeFilter.TryParse(history.StatusFilter, out StatusCodeFilter? filter, out string? invalidTerm) || filter == null)
                            throw new EnumerationQueryException("status", "Invalid 'status' filter: '" + invalidTerm + "' is not an exact code (200), range (403-429), class (4xx), comparison (>=200), or exclusion (!2xx).");
                        AddStatusFilter(clauses, parameters, filter);
                    }
                    if (history.Tags != null && history.Tags.Count > 0)
                    {
                        string? tagsError = RequestHistoryEnumerationQuery.ValidateTags(history.Tags);
                        if (tagsError != null) throw new EnumerationQueryException("tags", tagsError);
                        foreach (KeyValuePair<string, string?> tag in history.Tags)
                        {
                            string subquery = "SELECT t.request_id FROM request_history_tags t WHERE t.tag_key = " + AddParameter(parameters, tag.Key);
                            if (tag.Value != null) subquery += " AND t.tag_value = " + AddParameter(parameters, tag.Value);
                            clauses.Add("request_id IN (" + subquery + ")");
                        }
                    }
                    break;

                case ManagementHistoryEnumerationQuery management:
                    if (!String.IsNullOrWhiteSpace(management.Principal))
                        clauses.Add("LOWER(principal) = " + AddParameter(parameters, management.Principal.Trim().ToLowerInvariant()));
                    AddEquals(clauses, parameters, "route_template", String.IsNullOrWhiteSpace(management.RouteTemplate) ? null : management.RouteTemplate.Trim());
                    AddMethod(clauses, parameters, management.HttpMethod);
                    if (management.Success.HasValue)
                        clauses.Add("success = " + AddParameter(parameters, ToBooleanParameter(management.Success.Value)));
                    if (!String.IsNullOrWhiteSpace(management.StatusFilter))
                    {
                        if (!StatusCodeFilter.TryParse(management.StatusFilter, out StatusCodeFilter? managementFilter, out string? managementInvalid) || managementFilter == null)
                            throw new EnumerationQueryException("status", "Invalid 'status' filter: '" + managementInvalid + "' is not an exact code (200), range (403-429), class (4xx), comparison (>=200), or exclusion (!2xx).");
                        AddStatusFilter(clauses, parameters, managementFilter);
                    }
                    break;

                case SlowRequestEnumerationQuery slow:
                    AddEquals(clauses, parameters, "instance_id", String.IsNullOrWhiteSpace(slow.InstanceId) ? null : slow.InstanceId.Trim());
                    if (!String.IsNullOrWhiteSpace(slow.ListenerId))
                        clauses.Add("LOWER(listener_id) = " + AddParameter(parameters, slow.ListenerId.Trim().ToLowerInvariant()));
                    AddEquals(clauses, parameters, "endpoint_identifier", slow.EndpointIdentifier);
                    AddEquals(clauses, parameters, "tcp_endpoint_identifier", slow.TcpEndpointIdentifier);
                    AddEquals(clauses, parameters, "origin_identifier", slow.OriginIdentifier);
                    AddEnumIn<AnalyticsProtocolEnum>(clauses, parameters, "protocol", "protocol", slow.Protocol);
                    AddEnumIn<StatusClassEnum>(clauses, parameters, "status_class", "statusClass", slow.StatusClass);
                    AddEnumIn<ResponseSourceEnum>(clauses, parameters, "source", "source", slow.Source);
                    if (!String.IsNullOrWhiteSpace(slow.ExcludeStatus))
                    {
                        List<string> codes = new List<string>();
                        foreach (string part in slow.ExcludeStatus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (!Int32.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int code) || code < 400 || code > 599)
                                throw new EnumerationQueryException("excludeStatus", "Invalid 'excludeStatus': '" + part + "' is not a status code from 400 to 599.");
                            codes.Add(AddParameter(parameters, code));
                        }
                        if (codes.Count > 0) clauses.Add("(status_code IS NULL OR status_code NOT IN (" + String.Join(", ", codes) + "))");
                    }
                    break;

                case TlsCertificateEnumerationQuery certificate:
                    if (certificate.Issuer.HasValue)
                    {
                        if (!Enum.IsDefined(typeof(Switchboard.Core.Settings.CertificateIssuerEnum), certificate.Issuer.Value))
                            throw new EnumerationQueryException("issuer", "Invalid 'issuer': '" + certificate.Issuer.Value + "' is not one of Acme, Internal.");
                        AddEquals(clauses, parameters, "issuer", certificate.Issuer.Value.ToString());
                    }
                    if (certificate.Source.HasValue)
                    {
                        if (!Enum.IsDefined(typeof(CertificateSourceEnum), certificate.Source.Value))
                            throw new EnumerationQueryException("source", "Invalid 'source': '" + certificate.Source.Value + "' is not one of Configured, OnDemand.");
                        AddEquals(clauses, parameters, "source", certificate.Source.Value.ToString());
                    }
                    break;

                case TcpSessionEnumerationQuery session:
                    if (!String.IsNullOrWhiteSpace(session.ListenerId))
                        clauses.Add("LOWER(listener_id) = " + AddParameter(parameters, session.ListenerId.Trim().ToLowerInvariant()));
                    AddEquals(clauses, parameters, "tcp_endpoint_identifier", session.TcpEndpointIdentifier);
                    AddEquals(clauses, parameters, "origin_identifier", session.OriginIdentifier);
                    AddEquals(clauses, parameters, "client_address", session.ClientIp);
                    if (!String.IsNullOrWhiteSpace(session.CloseReason))
                    {
                        List<string> names = new List<string>();
                        foreach (string part in session.CloseReason.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (!TcpCloseReasons.TryParse(part, out TcpCloseReasonEnum reason))
                                throw new EnumerationQueryException("closeReason", "Invalid 'closeReason': '" + part + "' is not one of " + String.Join(", ", Enum.GetNames<TcpCloseReasonEnum>()) + ".");
                            names.Add(AddParameter(parameters, reason.ToString()));
                        }
                        if (names.Count > 0) clauses.Add("close_reason IN (" + String.Join(", ", names) + ")");
                    }
                    if (!String.IsNullOrWhiteSpace(session.Outcome))
                    {
                        List<string> names = new List<string>();
                        foreach (string part in session.Outcome.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (!TcpCloseReasons.TryParseOutcome(part, out TcpOutcomeEnum outcome))
                                throw new EnumerationQueryException("outcome", "Invalid 'outcome': '" + part + "' is not one of " + String.Join(", ", Enum.GetNames<TcpOutcomeEnum>()) + ".");
                            names.Add(AddParameter(parameters, outcome.ToString()));
                        }
                        if (names.Count > 0) clauses.Add("outcome IN (" + String.Join(", ", names) + ")");
                    }
                    if (session.MinDurationMs.HasValue)
                    {
                        if (session.MinDurationMs.Value < 0 || Double.IsNaN(session.MinDurationMs.Value))
                            throw new EnumerationQueryException("minDurationMs", "Invalid 'minDurationMs': '" + session.MinDurationMs.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "' is not a number of 0 or more.");
                        clauses.Add("duration_ms >= " + AddParameter(parameters, session.MinDurationMs.Value));
                    }
                    if (session.MinBytes.HasValue)
                    {
                        if (session.MinBytes.Value < 0)
                            throw new EnumerationQueryException("minBytes", "Invalid 'minBytes': '" + session.MinBytes.Value + "' is not a non-negative integer.");
                        clauses.Add("(bytes_from_client + bytes_to_client) >= " + AddParameter(parameters, session.MinBytes.Value));
                    }
                    break;
            }

            return false;
        }

        // History can reference endpoints and origins that are not (or no longer) in the database, such as ones
        // defined only in the configuration file. GUIDs are derived from identifiers, so the distinct identifiers
        // recorded in history (one per endpoint or origin, streamed rather than held) are matched in turn.
        private async Task<string?> ResolveHistoryIdentifierAsync(string column, Guid guid, CancellationToken token)
        {
            using (DbCommand cmd = await CreateEnumerationCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = "SELECT DISTINCT " + column + " FROM request_history WHERE " + column + " IS NOT NULL";
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string identifier = reader.GetString(0);
                        if (DeterministicGuid.FromString(identifier) == guid) return identifier;
                    }
                }
            }

            return null;
        }

        private static void AddEquals(List<string> clauses, List<KeyValuePair<string, object>> parameters, string column, string? value)
        {
            if (value == null) return;
            clauses.Add(column + " = " + AddParameter(parameters, value));
        }

        private static void AddEnumIn<TEnum>(List<string> clauses, List<KeyValuePair<string, object>> parameters, string column, string name, string? csv) where TEnum : struct, Enum
        {
            if (String.IsNullOrWhiteSpace(csv)) return;
            List<string> names = new List<string>();
            foreach (string part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Enum.TryParse<TEnum>(part, true, out TEnum value) || !Enum.IsDefined(value) || Int32.TryParse(part, out int _))
                    throw new EnumerationQueryException(name, "Invalid '" + name + "': '" + part + "' is not one of " + String.Join(", ", Enum.GetNames<TEnum>()) + ".");
                names.Add(AddParameter(parameters, value.ToString()));
            }
            if (names.Count > 0) clauses.Add(column + " IN (" + String.Join(", ", names) + ")");
        }

        private static void AddMethod(List<string> clauses, List<KeyValuePair<string, object>> parameters, string? method)
        {
            if (String.IsNullOrWhiteSpace(method)) return;
            clauses.Add("UPPER(http_method) = " + AddParameter(parameters, method.Trim().ToUpperInvariant()));
        }

        private static void AddStatusFilter(List<string> clauses, List<KeyValuePair<string, object>> parameters, StatusCodeFilter filter)
        {
            if (filter.Alternatives.Count > 0)
            {
                List<string> alternatives = new List<string>();
                foreach (StatusCodeRange range in filter.Alternatives)
                    alternatives.Add("status_code BETWEEN " + AddParameter(parameters, range.Low) + " AND " + AddParameter(parameters, range.High));
                clauses.Add("(" + String.Join(" OR ", alternatives) + ")");
            }

            foreach (StatusCodeRange range in filter.Exclusions)
                clauses.Add("NOT (status_code BETWEEN " + AddParameter(parameters, range.Low) + " AND " + AddParameter(parameters, range.High) + ")");
        }

        #endregion
    }
}
