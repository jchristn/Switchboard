#nullable enable

namespace Switchboard.Core.Database
{
    using System.Collections.Generic;

    /// <summary>
    /// The composite indexes behind the history, TCP session, management history, and slow request reads, shared by
    /// both drivers (the statements are valid SQLite and PostgreSQL). Each list or enumeration filter is the leading
    /// column, followed by the sort column and the primary key, so a filtered, ordered page and its count are index
    /// range scans instead of a sort of every matching row. Filters that compare <c>LOWER(column)</c> are indexed on
    /// that expression. They replace single-column indexes on the same filters, listed in
    /// <see cref="Superseded"/>, which the drivers drop. Every statement is idempotent. Immutable and thread-safe.
    /// </summary>
    internal static class QueryIndexes
    {
        #region Internal-Members

        /// <summary>
        /// CREATE INDEX IF NOT EXISTS statements for request history, TCP session history, and management history,
        /// run after the columns they name exist.
        /// </summary>
        internal static IReadOnlyList<string> History { get; } = new List<string>
        {
            // Time order and the time series: the success and duration columns make the per-bucket counts index-only.
            "CREATE INDEX IF NOT EXISTS idx_history_time ON request_history(timestamp_utc, request_id, success, duration_ms)",
            "CREATE INDEX IF NOT EXISTS idx_history_success_time ON request_history(success, timestamp_utc, request_id)",
            "CREATE INDEX IF NOT EXISTS idx_history_endpoint_time ON request_history(endpoint_identifier, timestamp_utc, request_id)",
            "CREATE INDEX IF NOT EXISTS idx_history_origin_time ON request_history(origin_identifier, timestamp_utc, request_id)",
            "CREATE INDEX IF NOT EXISTS idx_history_listener_time ON request_history(listener_id, timestamp_utc, request_id)",
            "CREATE INDEX IF NOT EXISTS idx_history_path_id ON request_history(request_path, request_id)",
            // Close time order and the time series: the connect time makes the open-interval read index-only.
            "CREATE INDEX IF NOT EXISTS idx_tcp_sessions_closed_id ON tcp_session_history(closed_utc, id, connected_utc)",
            "CREATE INDEX IF NOT EXISTS idx_tcp_sessions_listener_time ON tcp_session_history(LOWER(listener_id), closed_utc, id)",
            "CREATE INDEX IF NOT EXISTS idx_tcp_sessions_endpoint_time ON tcp_session_history(tcp_endpoint_identifier, closed_utc, id)",
            "CREATE INDEX IF NOT EXISTS idx_tcp_sessions_origin_time ON tcp_session_history(origin_identifier, closed_utc, id)",
            "CREATE INDEX IF NOT EXISTS idx_tcp_sessions_outcome_time ON tcp_session_history(outcome, closed_utc, id)",
            "CREATE INDEX IF NOT EXISTS idx_tcp_sessions_reason_time ON tcp_session_history(close_reason, closed_utc, id)",
            "CREATE INDEX IF NOT EXISTS idx_tcp_sessions_client_time ON tcp_session_history(client_address, closed_utc, id)",
            "CREATE INDEX IF NOT EXISTS idx_mgmt_history_time ON management_history(timestamp_utc, id)",
            "CREATE INDEX IF NOT EXISTS idx_mgmt_history_principal_time ON management_history(LOWER(principal), timestamp_utc, id)",
            "CREATE INDEX IF NOT EXISTS idx_mgmt_history_route_time ON management_history(route_template, timestamp_utc, id)"
        };

        /// <summary>
        /// CREATE INDEX IF NOT EXISTS statements for slow requests (ordered by time or by total duration).
        /// </summary>
        internal static IReadOnlyList<string> SlowRequests { get; } = new List<string>
        {
            "CREATE INDEX IF NOT EXISTS idx_analytics_slow_requests_created_id ON analytics_slow_requests(created_utc, id)",
            "CREATE INDEX IF NOT EXISTS idx_analytics_slow_requests_total_id ON analytics_slow_requests((COALESCE(total_ms, 0)), id)"
        };

        /// <summary>
        /// Single-column indexes the composite indexes replace, dropped with DROP INDEX IF EXISTS.
        /// </summary>
        internal static IReadOnlyList<string> Superseded { get; } = new List<string>
        {
            "idx_history_timestamp",
            "idx_history_endpoint",
            "idx_history_origin",
            "idx_history_listener",
            "idx_history_path",
            "idx_tcp_sessions_closed",
            "idx_tcp_sessions_listener",
            "idx_tcp_sessions_endpoint",
            "idx_tcp_sessions_origin",
            "idx_tcp_sessions_reason",
            "idx_tcp_sessions_outcome",
            "idx_mgmt_history_timestamp",
            "idx_mgmt_history_principal",
            "idx_mgmt_history_route",
            "idx_analytics_slow_requests_created",
            "idx_analytics_slow_requests_total"
        };

        #endregion
    }
}
