#nullable enable

namespace Switchboard.Core.Database
{
    using System;
    using System.Collections.Generic;
    using System.Data.Common;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Analytics;

    /// <summary>
    /// The SQL of a storage measurement (<c>GET /analytics/storage</c>), shared by both drivers: the database and table
    /// sizes, row counts over a time window, the oldest row, and an average row size from a small sample. Every call is
    /// one short statement (or a few in a row), each on its own command, so on SQLite the shared connection is held only
    /// briefly. Table and column names come from <see cref="StorageRowQuery"/>, which admits plain identifiers only.
    /// </summary>
    internal sealed class StorageTableAccess
    {
        #region Private-Members

        private const int SampleRows = 200;

        private readonly Func<DateTime, object> _Timestamp;
        private readonly Action<DbParameter, object> _Configure;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for a dialect.
        /// </summary>
        /// <param name="timestamp">Representation of a UTC timestamp parameter.</param>
        /// <param name="configure">Adjusts a parameter for the dialect.</param>
        internal StorageTableAccess(Func<DateTime, object> timestamp, Action<DbParameter, object> configure)
        {
            _Timestamp = timestamp ?? throw new ArgumentNullException(nameof(timestamp));
            _Configure = configure ?? throw new ArgumentNullException(nameof(configure));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The database size and its tables.
        /// </summary>
        internal async Task<StorageDatabaseInfo> ReadDatabaseAsync(Func<CancellationToken, Task<DbCommand>> createCommand, DatabaseTypeEnum type, CancellationToken token)
        {
            StorageDatabaseInfo info = new StorageDatabaseInfo();
            if (type == DatabaseTypeEnum.Sqlite)
            {
                long pageCount = await ScalarLongAsync(createCommand, "PRAGMA page_count", token).ConfigureAwait(false);
                long pageSize = await ScalarLongAsync(createCommand, "PRAGMA page_size", token).ConfigureAwait(false);
                long freePages = await ScalarLongAsync(createCommand, "PRAGMA freelist_count", token).ConfigureAwait(false);
                info.DatabaseBytes = pageCount * pageSize;
                info.UnusedBytes = freePages * pageSize;
                info.PageSize = pageSize;
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, "SELECT file FROM pragma_database_list WHERE name = 'main'", new List<KeyValuePair<string, object>>());
                    object? file = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    string? path = file == null || file is DBNull ? null : Convert.ToString(file, CultureInfo.InvariantCulture);
                    info.FilePath = String.IsNullOrEmpty(path) ? null : path;
                }

                Dictionary<string, int> indexes = new Dictionary<string, int>(StringComparer.Ordinal);
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, "SELECT tbl_name, COUNT(*) FROM sqlite_master WHERE type = 'index' GROUP BY tbl_name", new List<KeyValuePair<string, object>>());
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                            indexes[reader.GetString(0)] = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
                    }
                }
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite!_%' ESCAPE '!' ORDER BY name", new List<KeyValuePair<string, object>>());
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            string name = reader.GetString(0);
                            indexes.TryGetValue(name, out int count);
                            info.Tables.Add(new StorageTableInfo { Name = name, IndexCount = count });
                        }
                    }
                }
            }
            else
            {
                info.DatabaseBytes = await ScalarLongAsync(createCommand, "SELECT pg_database_size(current_database())", token).ConfigureAwait(false);
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, "SELECT c.relname, pg_total_relation_size(c.oid), (SELECT COUNT(*) FROM pg_index i WHERE i.indrelid = c.oid) "
                        + "FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace "
                        + "WHERE c.relkind = 'r' AND n.nspname = current_schema() ORDER BY c.relname", new List<KeyValuePair<string, object>>());
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            info.Tables.Add(new StorageTableInfo
                            {
                                Name = reader.GetString(0),
                                Bytes = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                                IndexCount = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture)
                            });
                        }
                    }
                }
            }
            return info;
        }

        /// <summary>
        /// Rows matching the query.
        /// </summary>
        internal async Task<long> CountAsync(Func<CancellationToken, Task<DbCommand>> createCommand, StorageRowQuery query, CancellationToken token)
        {
            List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
            string sql = "SELECT COUNT(*) FROM " + Checked(query) + Where(p, query, true);
            using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
            {
                Prepare(cmd, sql, p);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (value == null || value is DBNull) return 0;
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// The oldest value of the query's time column among its rows (the window is ignored); null when there are none.
        /// </summary>
        internal async Task<DateTime?> OldestAsync(Func<CancellationToken, Task<DbCommand>> createCommand, StorageRowQuery query, CancellationToken token)
        {
            if (String.IsNullOrEmpty(query.TimeColumn)) throw new ArgumentException("The query has no time column.", nameof(query));
            List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
            string sql = "SELECT MIN(" + query.TimeColumn + ") FROM " + Checked(query) + Where(p, query, false);
            using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
            {
                Prepare(cmd, sql, p);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (value == null || value is DBNull) return null;
                return AnalyticsTableAccess.ReadUtc(value);
            }
        }

        /// <summary>
        /// Average bytes of a row from up to 200 rows (the window is ignored): on SQLite the column lengths plus each
        /// index's columns, from the most recent rows; on PostgreSQL <c>pg_column_size</c> of the row. Null when the table
        /// has no matching rows.
        /// </summary>
        internal async Task<double?> SampleRowBytesAsync(Func<CancellationToken, Task<DbCommand>> createCommand, DatabaseTypeEnum type, StorageRowQuery query, CancellationToken token)
        {
            string table = Checked(query);
            List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
            string where = Where(p, query, false);
            string sql;
            if (type == DatabaseTypeEnum.Sqlite)
            {
                List<string> columns = new List<string>();
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    List<KeyValuePair<string, object>> tp = new List<KeyValuePair<string, object>>();
                    Prepare(cmd, "SELECT name FROM pragma_table_info(" + Add(tp, table) + ")", tp);
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) columns.Add(reader.GetString(0));
                    }
                }
                if (columns.Count == 0) return null;

                Dictionary<string, List<string>> indexColumns = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    List<KeyValuePair<string, object>> tp = new List<KeyValuePair<string, object>>();
                    Prepare(cmd, "SELECT il.name, ii.name FROM pragma_index_list(" + Add(tp, table) + ") AS il, pragma_index_info(il.name) AS ii", tp);
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            if (reader.IsDBNull(0) || reader.IsDBNull(1)) continue;
                            string index = reader.GetString(0);
                            if (!indexColumns.TryGetValue(index, out List<string>? list))
                            {
                                list = new List<string>();
                                indexColumns[index] = list;
                            }
                            list.Add(reader.GetString(1));
                        }
                    }
                }

                // A cell: the record header byte per column plus the value; integers average about 4 bytes on disk,
                // reals 8. About 12 bytes per row or index entry for the cell pointer, header, and rowid.
                StringBuilder expr = new StringBuilder("12");
                foreach (string column in columns) expr.Append(" + ").Append(ColumnBytes(column));
                foreach (List<string> indexed in indexColumns.Values)
                {
                    expr.Append(" + 12");
                    foreach (string column in indexed) expr.Append(" + ").Append(ColumnBytes(column));
                }
                sql = "SELECT AVG(x) FROM (SELECT " + expr + " AS x FROM " + table + where + " ORDER BY rowid DESC LIMIT " + SampleRows + ")";
            }
            else
            {
                sql = "SELECT AVG(pg_column_size(s.*)) FROM (SELECT * FROM " + table + where + " LIMIT " + SampleRows + ") s";
            }

            using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
            {
                Prepare(cmd, sql, p);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (value == null || value is DBNull) return null;
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
        }

        #endregion

        #region Private-Methods

        private static string Checked(StorageRowQuery query)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (!query.IsKnown()) throw new ArgumentException("Unknown storage table, column, or filter.", nameof(query));
            return query.Table;
        }

        private static string ColumnBytes(string column)
        {
            string quoted = "\"" + column.Replace("\"", "\"\"") + "\"";
            return "(CASE typeof(" + quoted + ") WHEN 'null' THEN 1 WHEN 'integer' THEN 5 WHEN 'real' THEN 9 ELSE 1 + length(CAST(" + quoted + " AS BLOB)) END)";
        }

        private string Where(List<KeyValuePair<string, object>> p, StorageRowQuery query, bool window)
        {
            List<string> clauses = new List<string>();
            if (query.BucketMinutes.HasValue) clauses.Add("bucket_minutes = " + Add(p, query.BucketMinutes.Value));
            if (window && !String.IsNullOrEmpty(query.TimeColumn))
            {
                if (query.FromUtc.HasValue) clauses.Add(query.TimeColumn + " >= " + Add(p, _Timestamp(Utc(query.FromUtc.Value))));
                if (query.ToUtc.HasValue) clauses.Add(query.TimeColumn + " < " + Add(p, _Timestamp(Utc(query.ToUtc.Value))));
            }
            switch (query.Filter)
            {
                case StorageRowFilterEnum.ClientDimensions:
                    clauses.Add("kind IN (" + Add(p, AnalyticsDimensionKinds.ClientIp) + ", " + Add(p, AnalyticsDimensionKinds.UserAgent) + ", " + Add(p, AnalyticsDimensionKinds.Credential) + ")");
                    break;
                case StorageRowFilterEnum.HistoryErrors:
                    clauses.Add("status_code >= 400 AND status_code <= 599");
                    break;
            }
            return clauses.Count == 0 ? "" : " WHERE " + String.Join(" AND ", clauses);
        }

        private static DateTime Utc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        private static string Add(List<KeyValuePair<string, object>> p, object value)
        {
            string name = "@s" + p.Count.ToString(CultureInfo.InvariantCulture);
            p.Add(new KeyValuePair<string, object>(name, value));
            return name;
        }

        private async Task<long> ScalarLongAsync(Func<CancellationToken, Task<DbCommand>> createCommand, string sql, CancellationToken token)
        {
            using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
            {
                Prepare(cmd, sql, new List<KeyValuePair<string, object>>());
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (value == null || value is DBNull) return 0;
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
        }

        private void Prepare(DbCommand cmd, string sql, List<KeyValuePair<string, object>> parameters)
        {
            cmd.Parameters.Clear();
            cmd.CommandText = sql;
            foreach (KeyValuePair<string, object> kvp in parameters)
            {
                DbParameter parameter = cmd.CreateParameter();
                parameter.ParameterName = kvp.Key;
                parameter.Value = kvp.Value;
                if (!(kvp.Value is DBNull)) _Configure(parameter, kvp.Value);
                cmd.Parameters.Add(parameter);
            }
        }

        #endregion
    }
}
