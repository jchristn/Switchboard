#nullable enable

namespace Switchboard.Core.Database
{
    using System;
    using System.Collections.Generic;
    using System.Data.Common;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The SQL of <c>analytics_samples</c> (gauge samples, F3) and <c>analytics_slow_requests</c> (F8).
    /// </summary>
    internal sealed partial class AnalyticsTableAccess
    {
        #region Private-Members

        private const string SampleColumns = "bucket_minutes, bucket_start_utc, instance_id, gauge, listener_id, protocol, endpoint_identifier, "
            + "origin_identifier, certificate, last_value, min_value, max_value, sum_value, sample_count";

        private const string SlowRequestColumns = "id, instance_id, created_utc, listener_id, protocol, client_http_version, endpoint_identifier, "
            + "tcp_endpoint_identifier, origin_identifier, origin_protocol, http_method, path, status_code, status_class, source, grpc_status, close_reason, "
            + "outcome, ttfb_ms, origin_ms, total_ms, bytes_in, bytes_out, client_ip, request_id, connection_guid";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Replace the sample rows of each (tier, bucket, instance) present in <paramref name="rows"/> with those rows,
        /// on a command that runs inside the caller's transaction.
        /// </summary>
        internal async Task WriteSamplesAsync(DbCommand cmd, IReadOnlyList<AnalyticsSampleRow> rows, CancellationToken token)
        {
            Dictionary<string, AnalyticsSampleRow> buckets = new Dictionary<string, AnalyticsSampleRow>(StringComparer.Ordinal);
            foreach (AnalyticsSampleRow row in rows)
            {
                string key = row.BucketMinutes.ToString(CultureInfo.InvariantCulture) + "|" + row.BucketStartUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + row.InstanceId;
                if (!buckets.ContainsKey(key)) buckets[key] = row;
            }

            foreach (AnalyticsSampleRow bucket in buckets.Values)
            {
                token.ThrowIfCancellationRequested();
                List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
                string sql = "DELETE FROM analytics_samples WHERE bucket_minutes = " + Add(p, bucket.BucketMinutes)
                    + " AND bucket_start_utc = " + Add(p, _Timestamp(bucket.BucketStartUtc)) + " AND instance_id = " + Add(p, bucket.InstanceId);
                await ExecuteAsync(cmd, sql, p, token).ConfigureAwait(false);
            }

            List<object?[]> values = new List<object?[]>();
            foreach (AnalyticsSampleRow r in rows)
            {
                if (r.SampleCount < 1) continue;
                values.Add(new object?[]
                {
                    r.BucketMinutes, _Timestamp(r.BucketStartUtc), r.InstanceId, r.Gauge, r.Listener, r.Protocol, r.Endpoint, r.Origin, r.Certificate,
                    r.Last, r.Min, r.Max, r.Sum, r.SampleCount
                });
            }
            await InsertAsync(cmd, "analytics_samples", SampleColumns, values, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read the sample rows a query selects, ordered by bucket start, gauge, and instance. The instance filter is
        /// applied to <c>Instance</c> scope gauges only.
        /// </summary>
        internal async Task<List<AnalyticsSampleRow>> ReadSamplesAsync(Func<CancellationToken, Task<DbCommand>> createCommand, AnalyticsSampleQuery query, CancellationToken token)
        {
            List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
            string sql = "SELECT " + SampleColumns + " FROM analytics_samples WHERE bucket_minutes = " + Add(p, query.BucketMinutes)
                + " AND bucket_start_utc >= " + Add(p, _Timestamp(DateTime.SpecifyKind(query.FromUtc, DateTimeKind.Utc)))
                + " AND bucket_start_utc < " + Add(p, _Timestamp(DateTime.SpecifyKind(query.ToUtc, DateTimeKind.Utc)))
                + In(p, "gauge", query.Gauges)
                + " ORDER BY bucket_start_utc, gauge, instance_id";

            List<AnalyticsSampleRow> result = new List<AnalyticsSampleRow>();
            using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
            {
                Prepare(cmd, sql, p);
                using (DbDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string gauge = Text(reader, 3) ?? "";
                        AnalyticsGaugeDefinition? definition = AnalyticsGaugeNames.Find(gauge);
                        AnalyticsSampleRow row = new AnalyticsSampleRow
                        {
                            BucketMinutes = (int)Int64(reader, 0),
                            BucketStartUtc = ReadUtc(reader.GetValue(1)),
                            InstanceId = Text(reader, 2) ?? "",
                            Gauge = gauge,
                            Scope = definition != null ? definition.Scope : GaugeScopeEnum.Instance,
                            Listener = Text(reader, 4),
                            Protocol = Text(reader, 5),
                            Endpoint = Text(reader, 6),
                            Origin = Text(reader, 7),
                            Certificate = Text(reader, 8),
                            Last = Double(reader, 9),
                            Min = Double(reader, 10),
                            Max = Double(reader, 11),
                            Sum = Double(reader, 12),
                            SampleCount = Int64(reader, 13)
                        };
                        if (!SampleMatches(row, query)) continue;
                        result.Add(row);
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// Delete a tier's sample rows that start before a cutoff, every instance's.
        /// </summary>
        internal async Task<int> PruneSamplesAsync(Func<CancellationToken, Task<DbCommand>> createCommand, int bucketMinutes, DateTime cutoffUtc, CancellationToken token)
        {
            List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
            string sql = "DELETE FROM analytics_samples WHERE bucket_minutes = " + Add(p, bucketMinutes) + " AND bucket_start_utc < " + Add(p, _Timestamp(cutoffUtc));
            using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
            {
                Prepare(cmd, sql, p);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Insert slow requests, on a command that runs inside the caller's transaction. A row whose id is already
        /// stored is skipped, so a retried batch is not stored twice.
        /// </summary>
        internal async Task InsertSlowRequestsAsync(DbCommand cmd, IReadOnlyList<SlowRequest> requests, CancellationToken token)
        {
            List<object?[]> rows = new List<object?[]>();
            foreach (SlowRequest r in requests)
            {
                rows.Add(new object?[]
                {
                    r.Id.ToString("D"), r.InstanceId, _Timestamp(DateTime.SpecifyKind(r.CreatedUtc, DateTimeKind.Utc)), r.ListenerId, r.Protocol.ToString(),
                    Name(r.ClientHttpVersion), r.EndpointIdentifier, r.TcpEndpointIdentifier, r.OriginIdentifier, Name(r.OriginProtocol), r.HttpMethod, r.Path,
                    r.StatusCode, r.StatusClass.ToString(), r.Source.HasValue ? r.Source.Value.ToString() : null, r.GrpcStatus,
                    r.CloseReason.HasValue ? r.CloseReason.Value.ToString() : null, r.Outcome.HasValue ? r.Outcome.Value.ToString() : null,
                    r.TtfbMs, r.OriginMs, r.TotalMs, r.BytesIn, r.BytesOut, r.ClientIp,
                    r.RequestId.HasValue ? r.RequestId.Value.ToString("D") : null, r.ConnectionGUID.HasValue ? r.ConnectionGUID.Value.ToString("D") : null
                });
            }
            await InsertAsync(cmd, "analytics_slow_requests", SlowRequestColumns, rows, token, " ON CONFLICT (id) DO NOTHING").ConfigureAwait(false);
        }

        /// <summary>
        /// Delete slow requests created before a cutoff, every instance's.
        /// </summary>
        internal async Task<int> PruneSlowRequestsAsync(Func<CancellationToken, Task<DbCommand>> createCommand, DateTime cutoffUtc, CancellationToken token)
        {
            List<KeyValuePair<string, object>> p = new List<KeyValuePair<string, object>>();
            string sql = "DELETE FROM analytics_slow_requests WHERE created_utc < " + Add(p, _Timestamp(cutoffUtc));
            using (DbCommand cmd = await createCommand(token).ConfigureAwait(false))
            {
                Prepare(cmd, sql, p);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Map the current row of an <c>analytics_slow_requests</c> query (columns by name).
        /// </summary>
        /// <param name="reader">Reader positioned on a row.</param>
        /// <returns>Slow request.</returns>
        internal static SlowRequest ReadSlowRequest(DbDataReader reader)
        {
            SlowRequest r = new SlowRequest
            {
                Id = Guid.Parse(Named(reader, "id") ?? ""),
                InstanceId = Named(reader, "instance_id") ?? "",
                CreatedUtc = ReadUtc(reader.GetValue(reader.GetOrdinal("created_utc"))),
                ListenerId = Named(reader, "listener_id") ?? "",
                ClientHttpVersion = ParseVersion(Named(reader, "client_http_version")),
                EndpointIdentifier = Named(reader, "endpoint_identifier"),
                TcpEndpointIdentifier = Named(reader, "tcp_endpoint_identifier"),
                OriginIdentifier = Named(reader, "origin_identifier"),
                OriginProtocol = ParseVersion(Named(reader, "origin_protocol")),
                HttpMethod = Named(reader, "http_method"),
                Path = Named(reader, "path"),
                Source = ParseSource(Named(reader, "source")),
                GrpcStatus = Named(reader, "grpc_status"),
                CloseReason = ParseCloseReason(Named(reader, "close_reason")),
                TtfbMs = NamedDouble(reader, "ttfb_ms"),
                OriginMs = NamedDouble(reader, "origin_ms"),
                TotalMs = NamedDouble(reader, "total_ms"),
                BytesIn = Int64(reader, reader.GetOrdinal("bytes_in")),
                BytesOut = Int64(reader, reader.GetOrdinal("bytes_out")),
                ClientIp = Named(reader, "client_ip")
            };
            if (Enum.TryParse<AnalyticsProtocolEnum>(Named(reader, "protocol"), out AnalyticsProtocolEnum protocol)) r.Protocol = protocol;
            if (Enum.TryParse<StatusClassEnum>(Named(reader, "status_class"), out StatusClassEnum statusClass)) r.StatusClass = statusClass;
            if (Enum.TryParse<TcpOutcomeEnum>(Named(reader, "outcome"), out TcpOutcomeEnum outcome)) r.Outcome = outcome;
            int statusOrdinal = reader.GetOrdinal("status_code");
            if (!reader.IsDBNull(statusOrdinal)) r.StatusCode = (int)Int64(reader, statusOrdinal);
            if (Guid.TryParse(Named(reader, "request_id"), out Guid requestId)) r.RequestId = requestId;
            if (Guid.TryParse(Named(reader, "connection_guid"), out Guid connectionGuid)) r.ConnectionGUID = connectionGuid;
            return r;
        }

        #endregion

        #region Private-Methods

        private static bool SampleMatches(AnalyticsSampleRow row, AnalyticsSampleQuery query)
        {
            if (row.Scope == GaugeScopeEnum.Instance && !Matches(query.Instances, row.InstanceId)) return false;
            AnalyticsGaugeDefinition? d = AnalyticsGaugeNames.Find(row.Gauge);
            if (d == null) return true;
            if (d.Dimensions.Contains(AnalyticsDimensionEnum.Listener) && !Matches(query.Listeners, row.Listener)) return false;
            if (d.Dimensions.Contains(AnalyticsDimensionEnum.Protocol) && !Matches(query.Protocols, row.Protocol)) return false;
            if (d.Dimensions.Contains(AnalyticsDimensionEnum.Endpoint) && !Matches(query.Endpoints, row.Endpoint)) return false;
            if (d.Dimensions.Contains(AnalyticsDimensionEnum.Origin) && !Matches(query.Origins, row.Origin)) return false;
            if (d.Dimensions.Contains(AnalyticsDimensionEnum.Certificate) && !Matches(query.Certificates, row.Certificate)) return false;
            return true;
        }

        private static bool Matches(List<string>? values, string? value)
        {
            if (values == null || values.Count == 0) return true;
            if (value == null) return false;
            foreach (string v in values)
            {
                if (String.Equals(v, value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static double Double(DbDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) return 0;
            return Convert.ToDouble(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        private static string? Named(DbDataReader reader, string column)
        {
            return Text(reader, reader.GetOrdinal(column));
        }

        private static double? NamedDouble(DbDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            if (reader.IsDBNull(ordinal)) return null;
            return Convert.ToDouble(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
