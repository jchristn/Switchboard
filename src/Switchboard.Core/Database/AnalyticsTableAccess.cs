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
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The SQL of the analytics tables, shared by both drivers (ANALYTICS.md, Tiers, retention, and resolution):
    /// <c>analytics_rollups</c>, <c>analytics_setup_rollups</c>, <c>analytics_counters</c>,
    /// <c>analytics_dimension_counts</c>, and <c>analytics_instances</c>. Histograms are stored in the binary layout of
    /// <see cref="AnalyticsHistogramCodec"/>. Statements are parameterized; the driver supplies the command, the
    /// transaction for writes, and the timestamp representation.
    /// </summary>
    internal sealed partial class AnalyticsTableAccess
    {
        #region Private-Members

        private const int RowsPerInsert = 40;

        private static readonly string[] _Tables = new string[]
        {
            "analytics_rollups",
            "analytics_setup_rollups",
            "analytics_counters",
            "analytics_dimension_counts"
        };

        private const string RollupColumns = "bucket_minutes, bucket_start_utc, instance_id, listener_id, protocol, client_http_version, endpoint_identifier, "
            + "tcp_endpoint_identifier, origin_identifier, origin_protocol, status_class, status_code, source, close_reason, request_count, bytes_in, bytes_out, "
            + "total_histogram, ttfb_histogram, origin_histogram, overhead_histogram, request_size_histogram, response_size_histogram, peak_concurrent";

        private const string SetupColumns = "bucket_minutes, bucket_start_utc, instance_id, kind, listener_id, tcp_endpoint_identifier, origin_identifier, protocol, "
            + "tls_version, cipher_suite, setup_count, unmeasured_count, histogram";

        private const string CounterColumns = "bucket_minutes, bucket_start_utc, instance_id, name, listener_id, endpoint_identifier, tcp_endpoint_identifier, "
            + "origin_identifier, counter_value";

        private const string DimensionColumns = "bucket_minutes, bucket_start_utc, instance_id, kind, listener_id, endpoint_identifier, tcp_endpoint_identifier, "
            + "origin_identifier, dimension_value, request_count, success_count, client_error_count, server_error_count";

        private readonly Func<DateTime, object> _Timestamp;
        private readonly Action<DbParameter, object> _Configure;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for a dialect.
        /// </summary>
        /// <param name="timestamp">Representation of a UTC timestamp parameter.</param>
        /// <param name="configure">Adjusts a parameter for the dialect.</param>
        internal AnalyticsTableAccess(Func<DateTime, object> timestamp, Action<DbParameter, object> configure)
        {
            _Timestamp = timestamp ?? throw new ArgumentNullException(nameof(timestamp));
            _Configure = configure ?? throw new ArgumentNullException(nameof(configure));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Replace this instance's rows of each bucket and record the flush, on a command that runs inside the
        /// caller's transaction.
        /// </summary>
        internal async Task WriteAsync(DbCommand cmd, string instanceId, string? version, int flushIntervalSeconds, DateTime flushUtc, IReadOnlyList<AnalyticsStoredBucket> buckets, CancellationToken token)
        {
            foreach (AnalyticsStoredBucket bucket in buckets)
            {
                token.ThrowIfCancellationRequested();
                object start = _Timestamp(bucket.BucketStartUtc);
                foreach (string table in _Tables)
                {
                    List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
                    string sql = "DELETE FROM " + table + " WHERE bucket_minutes = " + Add(p, bucket.BucketMinutes)
                        + " AND bucket_start_utc = " + Add(p, start) + " AND instance_id = " + Add(p, instanceId);
                    await ExecuteAsync(cmd, sql, p, token).ConfigureAwait(false);
                }

                List<object?[]> rows = new List<object?[]>();
                foreach (AnalyticsSeriesRollup r in bucket.Rollups.Series.Values)
                {
                    AnalyticsSeriesKey k = r.Key;
                    rows.Add(new object?[]
                    {
                        bucket.BucketMinutes, start, instanceId, k.Listener, k.Protocol.ToString(), Name(k.ClientHttpVersion), k.Endpoint,
                        k.TcpEndpoint, k.Origin, Name(k.OriginProtocol), k.StatusClass.ToString(), k.StatusCode == 0 ? null : (object)k.StatusCode,
                        k.Source.HasValue ? k.Source.Value.ToString() : null, k.CloseReason.HasValue ? k.CloseReason.Value.ToString() : null, r.Count, r.BytesIn, r.BytesOut,
                        AnalyticsHistogramCodec.Encode(r.Total), AnalyticsHistogramCodec.Encode(r.Ttfb), AnalyticsHistogramCodec.Encode(r.Origin),
                        AnalyticsHistogramCodec.Encode(r.Overhead), AnalyticsHistogramCodec.Encode(r.RequestSize), AnalyticsHistogramCodec.Encode(r.ResponseSize),
                        r.PeakConcurrent
                    });
                }
                await InsertAsync(cmd, "analytics_rollups", RollupColumns, rows, token).ConfigureAwait(false);

                rows.Clear();
                foreach (AnalyticsSetupRollup r in bucket.Rollups.Setup.Values)
                {
                    AnalyticsSetupKey k = r.Key;
                    rows.Add(new object?[]
                    {
                        bucket.BucketMinutes, start, instanceId, k.Kind.ToString(), k.Listener, k.TcpEndpoint, k.Origin, k.Protocol,
                        k.TlsVersion, k.CipherSuite, r.Histogram.Count, r.Unmeasured, AnalyticsHistogramCodec.Encode(r.Histogram)
                    });
                }
                await InsertAsync(cmd, "analytics_setup_rollups", SetupColumns, rows, token).ConfigureAwait(false);

                rows.Clear();
                foreach (KeyValuePair<AnalyticsCounterKey, long> kvp in bucket.Rollups.Counters)
                {
                    AnalyticsCounterKey k = kvp.Key;
                    rows.Add(new object?[] { bucket.BucketMinutes, start, instanceId, k.Name, k.Listener, k.Endpoint, k.TcpEndpoint, k.Origin, kvp.Value });
                }
                await InsertAsync(cmd, "analytics_counters", CounterColumns, rows, token).ConfigureAwait(false);

                rows.Clear();
                foreach (KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount> kvp in bucket.Rollups.Dimensions)
                {
                    AnalyticsCounterKey k = kvp.Key;
                    AnalyticsDimensionCount c = kvp.Value;
                    rows.Add(new object?[]
                    {
                        bucket.BucketMinutes, start, instanceId, k.Name, k.Listener, k.Endpoint, k.TcpEndpoint, k.Origin, k.Value ?? "", c.Count,
                        c.SuccessCount, c.ClientErrorCount, c.ServerErrorCount
                    });
                }
                await InsertAsync(cmd, "analytics_dimension_counts", DimensionColumns, rows, token).ConfigureAwait(false);
            }

            List<KeyValuePair<string, object>> ip = new List<KeyValuePair<string, object>>();
            string upsert = "INSERT INTO analytics_instances (instance_id, last_flush_utc, version, flush_interval_seconds) VALUES ("
                + Add(ip, instanceId) + ", " + Add(ip, _Timestamp(flushUtc)) + ", " + Add(ip, (object?)version ?? DBNull.Value) + ", " + Add(ip, flushIntervalSeconds) + ") "
                + "ON CONFLICT (instance_id) DO UPDATE SET last_flush_utc = excluded.last_flush_utc, version = excluded.version, "
                + "flush_interval_seconds = excluded.flush_interval_seconds";
            await ExecuteAsync(cmd, upsert, ip, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read the buckets a query selects, one per bucket start and instance, ordered by bucket start.
        /// </summary>
        internal async Task<List<AnalyticsStoredBucket>> ReadAsync(Func<CancellationToken, Task<DbCommand>> createCommand, AnalyticsBucketQuery query, CancellationToken token)
        {
            Dictionary<string, AnalyticsStoredBucket> buckets = new Dictionary<string, AnalyticsStoredBucket>(StringComparer.Ordinal);

            if (query.IncludeSeries)
            {
                List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
                string sql = "SELECT " + RollupColumns + " FROM analytics_rollups WHERE " + Window(p, query)
                    + In(p, "listener_id", query.Listeners) + In(p, "endpoint_identifier", query.Endpoints) + In(p, "tcp_endpoint_identifier", query.TcpEndpoints)
                    + In(p, "origin_identifier", query.Origins) + In(p, "protocol", query.Protocols);
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, sql, p);
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            AnalyticsStoredBucket bucket = BucketFor(buckets, reader);
                            AnalyticsSeriesKey key = new AnalyticsSeriesKey(
                                Text(reader, 3),
                                Enum.Parse<AnalyticsProtocolEnum>(Text(reader, 4) ?? "Http11"),
                                ParseVersion(Text(reader, 5)),
                                Text(reader, 6),
                                Text(reader, 7),
                                Text(reader, 8),
                                ParseVersion(Text(reader, 9)),
                                Enum.Parse<StatusClassEnum>(Text(reader, 10) ?? "Success"),
                                reader.IsDBNull(11) ? 0 : Convert.ToInt32(reader.GetValue(11), CultureInfo.InvariantCulture),
                                ParseSource(Text(reader, 12)),
                                ParseCloseReason(Text(reader, 13)));
                            AnalyticsSeriesRollup rollup = new AnalyticsSeriesRollup(key);
                            rollup.Count = Int64(reader, 14);
                            rollup.BytesIn = Int64(reader, 15);
                            rollup.BytesOut = Int64(reader, 16);
                            rollup.Total = AnalyticsHistogramCodec.DecodeHistogram(Bytes(reader, 17));
                            rollup.Ttfb = AnalyticsHistogramCodec.DecodeHistogram(Bytes(reader, 18));
                            rollup.Origin = AnalyticsHistogramCodec.DecodeHistogram(Bytes(reader, 19));
                            rollup.Overhead = AnalyticsHistogramCodec.DecodeHistogram(Bytes(reader, 20));
                            rollup.RequestSize = AnalyticsHistogramCodec.DecodeSizeHistogram(Bytes(reader, 21));
                            rollup.ResponseSize = AnalyticsHistogramCodec.DecodeSizeHistogram(Bytes(reader, 22));
                            rollup.PeakConcurrent = Int64(reader, 23);
                            bucket.Rollups.Add(rollup);
                        }
                    }
                }
            }

            if (query.IncludeSetup)
            {
                List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
                string sql = "SELECT " + SetupColumns + " FROM analytics_setup_rollups WHERE " + Window(p, query)
                    + In(p, "listener_id", query.Listeners) + In(p, "tcp_endpoint_identifier", query.TcpEndpoints) + In(p, "origin_identifier", query.Origins);
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, sql, p);
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            if (!Enum.TryParse<LatencyKindEnum>(Text(reader, 3), out LatencyKindEnum kind)) continue;
                            AnalyticsStoredBucket bucket = BucketFor(buckets, reader);
                            AnalyticsSetupKey key = new AnalyticsSetupKey(kind, Text(reader, 4), Text(reader, 5), Text(reader, 6), Text(reader, 7), Text(reader, 8), Text(reader, 9));
                            AnalyticsSetupRollup rollup = new AnalyticsSetupRollup(key);
                            rollup.Unmeasured = Int64(reader, 11);
                            rollup.Histogram = AnalyticsHistogramCodec.DecodeHistogram(Bytes(reader, 12));
                            bucket.Rollups.Add(rollup);
                        }
                    }
                }
            }

            if (query.IncludeCounters)
            {
                List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
                string sql = "SELECT " + CounterColumns + " FROM analytics_counters WHERE " + Window(p, query)
                    + In(p, "listener_id", query.Listeners) + In(p, "endpoint_identifier", query.Endpoints) + In(p, "tcp_endpoint_identifier", query.TcpEndpoints)
                    + In(p, "origin_identifier", query.Origins);
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, sql, p);
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            AnalyticsStoredBucket bucket = BucketFor(buckets, reader);
                            AnalyticsCounterKey key = new AnalyticsCounterKey(Text(reader, 3) ?? "", Text(reader, 4), Text(reader, 5), Text(reader, 6), Text(reader, 7));
                            bucket.Rollups.AddCounter(key, Int64(reader, 8));
                        }
                    }
                }
            }

            if (query.IncludeDimensions)
            {
                List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
                string sql = "SELECT " + DimensionColumns + " FROM analytics_dimension_counts WHERE " + Window(p, query)
                    + In(p, "listener_id", query.Listeners) + In(p, "endpoint_identifier", query.Endpoints) + In(p, "tcp_endpoint_identifier", query.TcpEndpoints)
                    + In(p, "origin_identifier", query.Origins);
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, sql, p);
                    using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            AnalyticsStoredBucket bucket = BucketFor(buckets, reader);
                            AnalyticsCounterKey key = new AnalyticsCounterKey(Text(reader, 3) ?? "", Text(reader, 4), Text(reader, 5), Text(reader, 6), Text(reader, 7), Text(reader, 8));
                            bucket.Rollups.AddDimension(key, Int64(reader, 9), Int64(reader, 10), Int64(reader, 11), Int64(reader, 12));
                        }
                    }
                }
            }

            List<AnalyticsStoredBucket> result = new List<AnalyticsStoredBucket>(buckets.Values);
            result.Sort(CompareBuckets);
            return result;
        }

        /// <summary>
        /// Read every instance that has flushed.
        /// </summary>
        internal async Task<List<AnalyticsInstanceInfo>> ReadInstancesAsync(Func<CancellationToken, Task<DbCommand>> createCommand, CancellationToken token)
        {
            List<AnalyticsInstanceInfo> result = new List<AnalyticsInstanceInfo>();
            using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
            {
                Prepare(cmd, "SELECT instance_id, last_flush_utc, version, flush_interval_seconds FROM analytics_instances ORDER BY instance_id", new List<KeyValuePair<string, object>>());
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        result.Add(new AnalyticsInstanceInfo
                        {
                            InstanceId = Text(reader, 0) ?? "",
                            LastFlushUtc = ReadUtc(reader.GetValue(1)),
                            Version = Text(reader, 2),
                            FlushIntervalSeconds = (int)Int64(reader, 3)
                        });
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// The oldest stored bucket start of a tier, or null when the tier is empty.
        /// </summary>
        internal async Task<DateTime?> ReadOldestBucketAsync(Func<CancellationToken, Task<DbCommand>> createCommand, int bucketMinutes, CancellationToken token)
        {
            List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
            string sql = "SELECT MIN(bucket_start_utc) FROM analytics_rollups WHERE bucket_minutes = " + Add(p, bucketMinutes);
            using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
            {
                Prepare(cmd, sql, p);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (value == null || value is DBNull) return null;
                return ReadUtc(value);
            }
        }

        /// <summary>
        /// Delete a tier's buckets that start before a cutoff, every instance's.
        /// </summary>
        internal async Task<int> PruneAsync(Func<CancellationToken, Task<DbCommand>> createCommand, int bucketMinutes, DateTime cutoffUtc, CancellationToken token)
        {
            int deleted = 0;
            foreach (string table in _Tables)
            {
                List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
                string sql = "DELETE FROM " + table + " WHERE bucket_minutes = " + Add(p, bucketMinutes) + " AND bucket_start_utc < " + Add(p, _Timestamp(cutoffUtc));
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, sql, p);
                    deleted += await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            return deleted;
        }

        /// <summary>
        /// Delete every analytics row, every instance's: rollups, samples, slow requests, and instances.
        /// </summary>
        internal async Task<int> DeleteAllAsync(Func<CancellationToken, Task<DbCommand>> createCommand, CancellationToken token)
        {
            List<string> tables = new List<string>(_Tables);
            tables.Add("analytics_samples");
            tables.Add("analytics_slow_requests");
            tables.Add("analytics_instances");
            int deleted = 0;
            foreach (string table in tables)
            {
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, "DELETE FROM " + table, new List<KeyValuePair<string, object>>());
                    deleted += await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            return deleted;
        }

        /// <summary>
        /// Approximate bytes of the analytics tables and their indexes: the <c>dbstat</c> virtual table on SQLite,
        /// <c>pg_total_relation_size</c> on PostgreSQL. Null when the database cannot report it.
        /// </summary>
        internal async Task<long?> ReadStoredBytesAsync(Func<CancellationToken, Task<DbCommand>> createCommand, DatabaseTypeEnum type, CancellationToken token)
        {
            string sql;
            switch (type)
            {
                case DatabaseTypeEnum.Sqlite:
                    sql = "SELECT SUM(d.pgsize) FROM dbstat d JOIN sqlite_master m ON m.name = d.name WHERE m.tbl_name LIKE 'analytics%'";
                    break;
                case DatabaseTypeEnum.Postgres:
                    sql = "SELECT SUM(pg_total_relation_size(c.oid)) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace "
                        + "WHERE c.relkind = 'r' AND c.relname LIKE 'analytics%' AND n.nspname = current_schema()";
                    break;
                default:
                    return null;
            }
            try
            {
                using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
                {
                    Prepare(cmd, sql, new List<KeyValuePair<string, object>>());
                    object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (value == null || value is DBNull) return 0;
                    return Convert.ToInt64(value, CultureInfo.InvariantCulture);
                }
            }
            catch (DbException)
            {
                // SQLite builds without the dbstat virtual table cannot report it.
                return null;
            }
        }

        /// <summary>
        /// Parse a stored timestamp: round-trip text (SQLite) or a timestamp without time zone holding UTC (PostgreSQL).
        /// </summary>
        /// <param name="value">Column value.</param>
        /// <returns>UTC time.</returns>
        internal static DateTime ReadUtc(object value)
        {
            if (value is DateTime dt)
            {
                if (dt.Kind == DateTimeKind.Local) return dt.ToUniversalTime();
                return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            }
            string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            return DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        }

        #endregion

        #region Private-Methods

        private async Task InsertAsync(DbCommand cmd, string table, string columns, List<object?[]> rows, CancellationToken token, string suffix = "")
        {
            for (int offset = 0; offset < rows.Count; offset += RowsPerInsert)
            {
                int end = Math.Min(rows.Count, offset + RowsPerInsert);
                List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
                StringBuilder sql = new StringBuilder("INSERT INTO " + table + " (" + columns + ") VALUES ");
                for (int i = offset; i < end; i++)
                {
                    if (i > offset) sql.Append(", ");
                    sql.Append('(');
                    object?[] row = rows[i];
                    for (int c = 0; c < row.Length; c++)
                    {
                        if (c > 0) sql.Append(", ");
                        sql.Append(Add(p, row[c] ?? DBNull.Value));
                    }
                    sql.Append(')');
                }
                sql.Append(suffix);
                await ExecuteAsync(cmd, sql.ToString(), p, token).ConfigureAwait(false);
            }
        }

        private async Task ExecuteAsync(DbCommand cmd, string sql, List<KeyValuePair<string, object>> parameters, CancellationToken token)
        {
            Prepare(cmd, sql, parameters);
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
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

        private string Window(List<KeyValuePair<string, object>> p, AnalyticsBucketQuery query)
        {
            string sql = "bucket_minutes = " + Add(p, query.BucketMinutes)
                + " AND bucket_start_utc >= " + Add(p, _Timestamp(DateTime.SpecifyKind(query.FromUtc, DateTimeKind.Utc)))
                + " AND bucket_start_utc < " + Add(p, _Timestamp(DateTime.SpecifyKind(query.ToUtc, DateTimeKind.Utc)));
            return sql + In(p, "instance_id", query.Instances);
        }

        private static string In(List<KeyValuePair<string, object>> p, string column, List<string>? values)
        {
            if (values == null || values.Count == 0) return "";
            List<string> names = new List<string>();
            foreach (string value in values)
            {
                if (value == null) continue;
                names.Add(Add(p, value));
            }
            if (names.Count == 0) return "";
            return " AND " + column + " IN (" + String.Join(", ", names) + ")";
        }

        private static string Add(List<KeyValuePair<string, object>> p, object value)
        {
            string name = "@a" + p.Count.ToString(CultureInfo.InvariantCulture);
            p.Add(new KeyValuePair<string, object>(name, value));
            return name;
        }

        private static AnalyticsStoredBucket BucketFor(Dictionary<string, AnalyticsStoredBucket> buckets, DbDataReader reader)
        {
            int minutes = (int)Int64(reader, 0);
            DateTime start = ReadUtc(reader.GetValue(1));
            string instance = Text(reader, 2) ?? "";
            string key = start.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + instance;
            if (!buckets.TryGetValue(key, out AnalyticsStoredBucket? bucket))
            {
                bucket = new AnalyticsStoredBucket(minutes, start, instance, null);
                buckets[key] = bucket;
            }
            return bucket;
        }

        private static int CompareBuckets(AnalyticsStoredBucket a, AnalyticsStoredBucket b)
        {
            int c = a.BucketStartUtc.CompareTo(b.BucketStartUtc);
            return c != 0 ? c : String.CompareOrdinal(a.InstanceId, b.InstanceId);
        }

        private static string? Text(DbDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) return null;
            return Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        private static long Int64(DbDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) return 0;
            return Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        private static byte[] Bytes(DbDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) return Array.Empty<byte>();
            return (byte[])reader.GetValue(ordinal);
        }

        private static string? Name(ClientHttpVersionEnum? version)
        {
            return version.HasValue ? version.Value.ToString() : null;
        }

        private static ClientHttpVersionEnum? ParseVersion(string? value)
        {
            if (value != null && Enum.TryParse<ClientHttpVersionEnum>(value, out ClientHttpVersionEnum parsed)) return parsed;
            return null;
        }

        private static ResponseSourceEnum? ParseSource(string? value)
        {
            if (value != null && Enum.TryParse<ResponseSourceEnum>(value, out ResponseSourceEnum parsed)) return parsed;
            return null;
        }

        private static TcpCloseReasonEnum? ParseCloseReason(string? value)
        {
            if (value != null && Enum.TryParse<TcpCloseReasonEnum>(value, out TcpCloseReasonEnum parsed)) return parsed;
            return null;
        }

        #endregion
    }
}
