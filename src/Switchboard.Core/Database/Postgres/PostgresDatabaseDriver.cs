#nullable enable

namespace Switchboard.Core.Database.Postgres
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Data.Common;
    using System.Linq;
    using System.Linq.Expressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;

    /// <summary>
    /// PostgreSQL database driver implementation.
    /// </summary>
    public class PostgresDatabaseDriver : DatabaseDriverBase
    {
        #region Public-Members

        /// <inheritdoc />
        public override bool IsOpen => _DataSource != null;

        /// <inheritdoc />
        public override DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.Postgres;

        #endregion

        #region Private-Members

        private NpgsqlDataSource? _DataSource = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate PostgreSQL database driver with connection string.
        /// </summary>
        /// <param name="connectionString">PostgreSQL connection string.</param>
        public PostgresDatabaseDriver(string connectionString)
        {
            if (String.IsNullOrWhiteSpace(connectionString))
                throw new ArgumentNullException(nameof(connectionString));

            ConnectionString = connectionString;
        }

        /// <summary>
        /// Instantiate PostgreSQL database driver with individual parameters.
        /// </summary>
        /// <param name="host">Database host.</param>
        /// <param name="port">Database port.</param>
        /// <param name="database">Database name.</param>
        /// <param name="username">Username.</param>
        /// <param name="password">Password.</param>
        /// <param name="sslMode">SSL mode (Disable, Prefer, Require).</param>
        public PostgresDatabaseDriver(string host, int port, string database, string username, string password, string sslMode = "Prefer")
        {
            if (String.IsNullOrWhiteSpace(host)) throw new ArgumentNullException(nameof(host));
            if (String.IsNullOrWhiteSpace(database)) throw new ArgumentNullException(nameof(database));
            if (String.IsNullOrWhiteSpace(username)) throw new ArgumentNullException(nameof(username));

            NpgsqlConnectionStringBuilder builder = new NpgsqlConnectionStringBuilder
            {
                Host = host,
                Port = port,
                Database = database,
                Username = username,
                Password = password ?? string.Empty,
                SslMode = Enum.Parse<SslMode>(sslMode, true)
            };

            ConnectionString = builder.ConnectionString;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override async Task OpenAsync(CancellationToken token = default)
        {
            ThrowIfDisposed();

            if (IsOpen) return;

            // A pooled data source: every command runs on its own pooled connection, so concurrent operations
            // (request-history capture alongside management API calls, for example) never share a connection.
            NpgsqlDataSource dataSource = NpgsqlDataSource.Create(WithUtcSession(ConnectionString));
            try
            {
                await using (NpgsqlConnection probe = await dataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                {
                }
            }
            catch
            {
                await dataSource.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            _DataSource = dataSource;
            await InitializeSchemaAsync(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public override async Task CloseAsync(CancellationToken token = default)
        {
            if (_DataSource != null)
            {
                await _DataSource.DisposeAsync().ConfigureAwait(false);
                _DataSource = null;
            }
        }

        /// <inheritdoc />
        public override async Task InitializeSchemaAsync(CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            string sql = @"
                -- Schema version tracking
                CREATE TABLE IF NOT EXISTS schema_version (
                    version INTEGER PRIMARY KEY,
                    applied_utc TIMESTAMP NOT NULL,
                    description VARCHAR(500)
                );

                -- User master
                CREATE TABLE IF NOT EXISTS user_master (
                    guid VARCHAR(36) PRIMARY KEY,
                    username VARCHAR(255) NOT NULL UNIQUE,
                    email VARCHAR(255),
                    first_name VARCHAR(255),
                    last_name VARCHAR(255),
                    active BOOLEAN NOT NULL DEFAULT TRUE,
                    is_admin BOOLEAN NOT NULL DEFAULT FALSE,
                    created_utc TIMESTAMP NOT NULL,
                    modified_utc TIMESTAMP,
                    last_login_utc TIMESTAMP,
                    password_hash TEXT,
                    must_change_password BOOLEAN NOT NULL DEFAULT FALSE,
                    password_changed_utc TIMESTAMP
                );

                -- Credentials (bearer tokens)
                CREATE TABLE IF NOT EXISTS credentials (
                    guid VARCHAR(36) PRIMARY KEY,
                    user_guid VARCHAR(36) NOT NULL REFERENCES user_master(guid) ON DELETE CASCADE,
                    name VARCHAR(255),
                    description TEXT,
                    bearer_token_hash VARCHAR(255) NOT NULL,
                    active BOOLEAN NOT NULL DEFAULT TRUE,
                    is_read_only BOOLEAN NOT NULL DEFAULT FALSE,
                    created_utc TIMESTAMP NOT NULL,
                    expires_utc TIMESTAMP,
                    last_used_utc TIMESTAMP,
                    bearer_token_encrypted TEXT
                );

                -- Origin servers
                CREATE TABLE IF NOT EXISTS origin_servers (
                    identifier VARCHAR(255) PRIMARY KEY,
                    name VARCHAR(255),
                    hostname VARCHAR(255) NOT NULL,
                    port INTEGER NOT NULL,
                    ssl BOOLEAN NOT NULL DEFAULT FALSE,
                    health_check_interval_ms INTEGER NOT NULL DEFAULT 5000,
                    health_check_method VARCHAR(10) NOT NULL DEFAULT 'GET',
                    health_check_url VARCHAR(1000) NOT NULL DEFAULT '/',
                    unhealthy_threshold INTEGER NOT NULL DEFAULT 2,
                    healthy_threshold INTEGER NOT NULL DEFAULT 2,
                    max_parallel_requests INTEGER NOT NULL DEFAULT 10,
                    rate_limit_requests_threshold INTEGER NOT NULL DEFAULT 30,
                    log_request BOOLEAN NOT NULL DEFAULT FALSE,
                    log_request_body BOOLEAN NOT NULL DEFAULT FALSE,
                    log_response BOOLEAN NOT NULL DEFAULT FALSE,
                    log_response_body BOOLEAN NOT NULL DEFAULT FALSE,
                    capture_request_body BOOLEAN NOT NULL DEFAULT FALSE,
                    capture_response_body BOOLEAN NOT NULL DEFAULT FALSE,
                    capture_request_headers BOOLEAN NOT NULL DEFAULT TRUE,
                    capture_response_headers BOOLEAN NOT NULL DEFAULT TRUE,
                    max_capture_request_body_size INTEGER NOT NULL DEFAULT 65536,
                    max_capture_response_body_size INTEGER NOT NULL DEFAULT 65536,
                    slow_start_ms INTEGER NOT NULL DEFAULT 0,
                    max_failures INTEGER NOT NULL DEFAULT 5,
                    ejection_duration_ms INTEGER NOT NULL DEFAULT 30000,
                    max_ejection_duration_ms INTEGER NOT NULL DEFAULT 300000,
                    ejection_backoff_window_ms INTEGER NOT NULL DEFAULT 60000,
                    type VARCHAR(16) NOT NULL DEFAULT 'Http',
                    health_from VARCHAR(255),
                    draining BOOLEAN NOT NULL DEFAULT FALSE,
                    drain_started_utc TIMESTAMP,
                    drain_deadline_ms INTEGER,
                    drain_close_websockets BOOLEAN,
                    drain_websocket_close_code INTEGER,
                    settings_file BOOLEAN NOT NULL DEFAULT FALSE,
                    created_utc TIMESTAMP NOT NULL,
                    modified_utc TIMESTAMP
                );

                -- Origin telemetry labels (v7.0.0), at most 4 per origin
                CREATE TABLE IF NOT EXISTS origin_labels (
                    origin_identifier VARCHAR(255) NOT NULL REFERENCES origin_servers(identifier) ON DELETE CASCADE,
                    label_key VARCHAR(32) NOT NULL,
                    label_value VARCHAR(64) NOT NULL,
                    PRIMARY KEY (origin_identifier, label_key)
                );

                -- API endpoints
                CREATE TABLE IF NOT EXISTS api_endpoints (
                    identifier VARCHAR(255) PRIMARY KEY,
                    name VARCHAR(255),
                    timeout_ms INTEGER NOT NULL DEFAULT 60000,
                    load_balancing_mode VARCHAR(50) NOT NULL DEFAULT 'RoundRobin',
                    block_http10 BOOLEAN NOT NULL DEFAULT FALSE,
                    preserve_host BOOLEAN NOT NULL DEFAULT FALSE,
                    preserve_path_dot_segments BOOLEAN NOT NULL DEFAULT FALSE,
                    max_request_body_size BIGINT NOT NULL DEFAULT 536870912,
                    log_request_full BOOLEAN NOT NULL DEFAULT FALSE,
                    log_request_body BOOLEAN NOT NULL DEFAULT FALSE,
                    log_response_body BOOLEAN NOT NULL DEFAULT FALSE,
                    include_auth_context_header BOOLEAN NOT NULL DEFAULT TRUE,
                    auth_context_header VARCHAR(255) DEFAULT 'x-sb-auth-context',
                    use_global_blocked_headers BOOLEAN NOT NULL DEFAULT TRUE,
                    capture_request_body BOOLEAN NOT NULL DEFAULT FALSE,
                    capture_response_body BOOLEAN NOT NULL DEFAULT FALSE,
                    capture_request_headers BOOLEAN NOT NULL DEFAULT TRUE,
                    capture_response_headers BOOLEAN NOT NULL DEFAULT TRUE,
                    max_capture_request_body_size INTEGER NOT NULL DEFAULT 65536,
                    max_capture_response_body_size INTEGER NOT NULL DEFAULT 65536,
                    sticky_session_enabled BOOLEAN NOT NULL DEFAULT FALSE,
                    sticky_session_header VARCHAR(255),
                    max_retries INTEGER NOT NULL DEFAULT 0,
                    retry_on_5xx BOOLEAN NOT NULL DEFAULT TRUE,
                    listeners TEXT,
                    settings_file BOOLEAN NOT NULL DEFAULT FALSE,
                    created_utc TIMESTAMP NOT NULL,
                    modified_utc TIMESTAMP
                );

                -- Endpoint-origin mappings
                CREATE TABLE IF NOT EXISTS endpoint_origin_mappings (
                    id SERIAL PRIMARY KEY,
                    endpoint_identifier VARCHAR(255) NOT NULL REFERENCES api_endpoints(identifier) ON DELETE CASCADE,
                    origin_identifier VARCHAR(255) NOT NULL REFERENCES origin_servers(identifier) ON DELETE CASCADE,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    weight INTEGER NOT NULL DEFAULT 100,
                    priority INTEGER NOT NULL DEFAULT 0,
                    canary_header VARCHAR(255),
                    canary_value VARCHAR(255),
                    UNIQUE (endpoint_identifier, origin_identifier)
                );

                -- Endpoint routes
                CREATE TABLE IF NOT EXISTS endpoint_routes (
                    id SERIAL PRIMARY KEY,
                    endpoint_identifier VARCHAR(255) NOT NULL REFERENCES api_endpoints(identifier) ON DELETE CASCADE,
                    http_method VARCHAR(10) NOT NULL,
                    url_pattern VARCHAR(1000) NOT NULL,
                    requires_authentication BOOLEAN NOT NULL DEFAULT FALSE,
                    sort_order INTEGER NOT NULL DEFAULT 0
                );

                -- URL rewrite rules
                CREATE TABLE IF NOT EXISTS url_rewrites (
                    id SERIAL PRIMARY KEY,
                    endpoint_identifier VARCHAR(255) NOT NULL REFERENCES api_endpoints(identifier) ON DELETE CASCADE,
                    http_method VARCHAR(10) NOT NULL,
                    source_pattern VARCHAR(1000) NOT NULL,
                    target_pattern VARCHAR(1000) NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0
                );

                -- Blocked headers
                CREATE TABLE IF NOT EXISTS blocked_headers (
                    id SERIAL PRIMARY KEY,
                    header_name VARCHAR(255) NOT NULL UNIQUE,
                    settings_file BOOLEAN NOT NULL DEFAULT FALSE
                );

                -- ACME account, certificate, and pending challenges (values are JSON; secrets inside are encrypted)
                CREATE TABLE IF NOT EXISTS acme_records (
                    id VARCHAR(255) PRIMARY KEY,
                    value TEXT NOT NULL,
                    updated_utc TIMESTAMP(6) NOT NULL
                );

                -- Per-name TLS certificates (7.4.0): one row per host name, wildcard, or IP; value is the encrypted PKCS#12
                CREATE TABLE IF NOT EXISTS tls_certificates (
                    name VARCHAR(255) PRIMARY KEY,
                    host_names TEXT NOT NULL,
                    issuer VARCHAR(255) NOT NULL,
                    source VARCHAR(255) NOT NULL,
                    thumbprint VARCHAR(255) NOT NULL,
                    serial_number VARCHAR(255) NOT NULL,
                    not_before_utc TIMESTAMP(6) NOT NULL,
                    not_after_utc TIMESTAMP(6) NOT NULL,
                    created_utc TIMESTAMP(6) NOT NULL,
                    updated_utc TIMESTAMP(6) NOT NULL,
                    last_used_utc TIMESTAMP(6),
                    renew_at_utc TIMESTAMP(6),
                    renewal_info_check_utc TIMESTAMP(6),
                    last_attempt_utc TIMESTAMP(6),
                    last_error TEXT,
                    value TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_tls_certificates_created ON tls_certificates(created_utc);

                -- TCP endpoints (v7.0.0): one per TCP listener
                CREATE TABLE IF NOT EXISTS tcp_endpoints (
                    identifier VARCHAR(255) PRIMARY KEY,
                    name VARCHAR(255),
                    listener_id VARCHAR(64) NOT NULL,
                    load_balancing_mode VARCHAR(50) NOT NULL DEFAULT 'RoundRobin',
                    connect_timeout_ms INTEGER NOT NULL DEFAULT 5000,
                    idle_timeout_ms INTEGER NOT NULL DEFAULT 0,
                    max_connection_lifetime_ms BIGINT NOT NULL DEFAULT 0,
                    drain_timeout_ms INTEGER NOT NULL DEFAULT 30000,
                    ip_filter_enabled BOOLEAN NOT NULL DEFAULT FALSE,
                    ip_filter_mode VARCHAR(16) NOT NULL DEFAULT 'Allow',
                    proxy_protocol VARCHAR(16) NOT NULL DEFAULT 'None',
                    history_enabled BOOLEAN,
                    history_sample_rate DOUBLE PRECISION,
                    history_always_record_errors BOOLEAN,
                    handler VARCHAR(64),
                    settings_file BOOLEAN NOT NULL DEFAULT FALSE,
                    created_utc TIMESTAMP NOT NULL,
                    modified_utc TIMESTAMP
                );

                -- TCP endpoint origins (v7.0.0), in order, at most 64 per endpoint
                CREATE TABLE IF NOT EXISTS tcp_endpoint_origins (
                    endpoint_identifier VARCHAR(255) NOT NULL REFERENCES tcp_endpoints(identifier) ON DELETE CASCADE,
                    origin_identifier VARCHAR(255) NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (endpoint_identifier, origin_identifier)
                );

                -- TCP endpoint IP filter entries (v7.0.0), in order, at most 256 per endpoint
                CREATE TABLE IF NOT EXISTS tcp_endpoint_cidrs (
                    endpoint_identifier VARCHAR(255) NOT NULL REFERENCES tcp_endpoints(identifier) ON DELETE CASCADE,
                    sort_order INTEGER NOT NULL,
                    cidr VARCHAR(128) NOT NULL,
                    PRIMARY KEY (endpoint_identifier, sort_order)
                );

                -- Request history
                CREATE TABLE IF NOT EXISTS request_history (
                    request_id VARCHAR(36) PRIMARY KEY,
                    timestamp_utc TIMESTAMP(6) NOT NULL,
                    http_method VARCHAR(10) NOT NULL,
                    request_path VARCHAR(2000) NOT NULL,
                    query_string TEXT,
                    endpoint_identifier VARCHAR(255),
                    origin_identifier VARCHAR(255),
                    client_ip VARCHAR(45),
                    request_body_size BIGINT NOT NULL DEFAULT 0,
                    request_body TEXT,
                    request_headers TEXT,
                    status_code INTEGER NOT NULL,
                    response_body_size BIGINT NOT NULL DEFAULT 0,
                    response_body TEXT,
                    response_headers TEXT,
                    duration_ms BIGINT NOT NULL,
                    was_authenticated BOOLEAN NOT NULL DEFAULT FALSE,
                    error_message TEXT,
                    success BOOLEAN NOT NULL DEFAULT FALSE,
                    listener_id VARCHAR(64),
                    redactions TEXT
                );

                -- Request history tags (v7.1.0), at most 8 per record, set by the decision hook; deleted with the record
                CREATE TABLE IF NOT EXISTS request_history_tags (
                    request_id VARCHAR(36) NOT NULL REFERENCES request_history(request_id) ON DELETE CASCADE,
                    tag_key VARCHAR(32) NOT NULL,
                    tag_value VARCHAR(128) NOT NULL,
                    PRIMARY KEY (request_id, tag_key)
                );

                -- TCP session history (v7, F11): one row per connection accepted on a TCP listener, written at close
                CREATE TABLE IF NOT EXISTS tcp_session_history (
                    id BIGSERIAL PRIMARY KEY,
                    connection_guid VARCHAR(36) NOT NULL,
                    instance_id VARCHAR(255),
                    listener_id VARCHAR(64) NOT NULL,
                    tcp_endpoint_identifier VARCHAR(255),
                    origin_identifier VARCHAR(255),
                    client_address VARCHAR(45),
                    client_port INTEGER NOT NULL DEFAULT 0,
                    origin_address VARCHAR(45),
                    origin_port INTEGER,
                    connected_utc TIMESTAMP(6) NOT NULL,
                    origin_connected_utc TIMESTAMP(6),
                    closed_utc TIMESTAMP(6) NOT NULL,
                    connect_latency_ms DOUBLE PRECISION,
                    dns_ms DOUBLE PRECISION,
                    tcp_connect_ms DOUBLE PRECISION,
                    proxy_header_ms DOUBLE PRECISION,
                    connect_attempts INTEGER NOT NULL DEFAULT 0,
                    duration_ms DOUBLE PRECISION NOT NULL DEFAULT 0,
                    bytes_from_client BIGINT NOT NULL DEFAULT 0,
                    bytes_to_client BIGINT NOT NULL DEFAULT 0,
                    close_reason VARCHAR(32) NOT NULL,
                    outcome VARCHAR(32) NOT NULL,
                    proxy_protocol BOOLEAN NOT NULL DEFAULT FALSE,
                    sni_hostname VARCHAR(255),
                    peer_address VARCHAR(45),
                    proxy_protocol_received BOOLEAN NOT NULL DEFAULT FALSE
                );

                -- Indexes
                CREATE INDEX IF NOT EXISTS idx_credentials_user_guid ON credentials(user_guid);
                CREATE INDEX IF NOT EXISTS idx_credentials_token_hash ON credentials(bearer_token_hash);
                CREATE INDEX IF NOT EXISTS idx_endpoint_origin_endpoint ON endpoint_origin_mappings(endpoint_identifier);
                CREATE INDEX IF NOT EXISTS idx_endpoint_routes_endpoint ON endpoint_routes(endpoint_identifier);
                CREATE INDEX IF NOT EXISTS idx_url_rewrites_endpoint ON url_rewrites(endpoint_identifier);
                CREATE INDEX IF NOT EXISTS idx_history_status ON request_history(status_code);
                CREATE INDEX IF NOT EXISTS idx_history_tags_key_value ON request_history_tags(tag_key, tag_value, request_id);

                -- Indexes backing the enumeration orderings and filters
                CREATE INDEX IF NOT EXISTS idx_user_master_created ON user_master(created_utc);
                CREATE INDEX IF NOT EXISTS idx_credentials_created ON credentials(created_utc);
                CREATE INDEX IF NOT EXISTS idx_origin_servers_created ON origin_servers(created_utc);
                CREATE INDEX IF NOT EXISTS idx_api_endpoints_created ON api_endpoints(created_utc);
                CREATE INDEX IF NOT EXISTS idx_endpoint_routes_pattern ON endpoint_routes(url_pattern);
                CREATE INDEX IF NOT EXISTS idx_url_rewrites_source ON url_rewrites(source_pattern);
                CREATE INDEX IF NOT EXISTS idx_tcp_endpoints_created ON tcp_endpoints(created_utc);
                CREATE UNIQUE INDEX IF NOT EXISTS idx_tcp_endpoints_listener ON tcp_endpoints(listener_id);
                CREATE INDEX IF NOT EXISTS idx_tcp_endpoint_origins_origin ON tcp_endpoint_origins(origin_identifier);
                CREATE INDEX IF NOT EXISTS idx_tcp_sessions_guid ON tcp_session_history(connection_guid);
            ";

            string[] statements = sql.Split(new[] { ";\r\n", ";\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string statement in statements)
            {
                string trimmed = statement.Trim();
                if (String.IsNullOrEmpty(trimmed)) continue;

                using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
                {
                    cmd.CommandText = trimmed;
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            // Insert initial schema version
            try
            {
                using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
                {
                    cmd.CommandText = "INSERT INTO schema_version (version, applied_utc, description) VALUES (1, NOW(), 'Initial schema') ON CONFLICT DO NOTHING";
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Ignore if already exists
            }

            // Schema migration: Add is_read_only column if not exists
            await AddColumnIfNotExistsAsync("credentials", "is_read_only", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);

            // Schema migrations (v5.0.0): intelligent routing / load-balancing columns. Each ALTER runs
            // only when the column is absent, so existing databases are upgraded on startup.
            await AddColumnIfNotExistsAsync("origin_servers", "slow_start_ms", "INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("origin_servers", "max_failures", "INTEGER NOT NULL DEFAULT 5", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("origin_servers", "ejection_duration_ms", "INTEGER NOT NULL DEFAULT 30000", token).ConfigureAwait(false);
            // Schema migrations (v7.0.0, K1): passive ejection backoff cap and window.
            await AddColumnIfNotExistsAsync("origin_servers", "max_ejection_duration_ms", "INTEGER NOT NULL DEFAULT 300000", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("origin_servers", "ejection_backoff_window_ms", "INTEGER NOT NULL DEFAULT 60000", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("api_endpoints", "sticky_session_enabled", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("api_endpoints", "sticky_session_header", "VARCHAR(255)", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("api_endpoints", "max_retries", "INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("api_endpoints", "retry_on_5xx", "BOOLEAN NOT NULL DEFAULT TRUE", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("api_endpoints", "policies_json", "TEXT", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("origin_servers", "policies_json", "TEXT", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("credentials", "api_key_endpoints", "TEXT", token).ConfigureAwait(false);
            // v7.0.0: the HTTP listeners an endpoint serves (JSON list; NULL or empty serves every listener).
            await AddColumnIfNotExistsAsync("api_endpoints", "listeners", "TEXT", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("endpoint_origin_mappings", "weight", "INTEGER NOT NULL DEFAULT 100", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("endpoint_origin_mappings", "priority", "INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("endpoint_origin_mappings", "canary_header", "VARCHAR(255)", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("endpoint_origin_mappings", "canary_value", "VARCHAR(255)", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("url_rewrites", "sort_order", "INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("credentials", "bearer_token_encrypted", "TEXT", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("user_master", "password_hash", "TEXT", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("user_master", "must_change_password", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("user_master", "password_changed_utc", "TIMESTAMP", token).ConfigureAwait(false);

            // Schema migration (v7.0.0, H1): endpoint PreserveHost.
            await AddColumnIfNotExistsAsync("api_endpoints", "preserve_host", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);
            // v7.0.0: origin Type and HealthFrom. The origin_labels table is created with the schema above.
            await AddColumnIfNotExistsAsync("origin_servers", "type", "VARCHAR(16) NOT NULL DEFAULT 'Http'", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("origin_servers", "health_from", "VARCHAR(255)", token).ConfigureAwait(false);
            // v7.0.0 (O3): origin drain state.
            await AddColumnIfNotExistsAsync("origin_servers", "draining", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("origin_servers", "drain_started_utc", "TIMESTAMP", token).ConfigureAwait(false);
            // Schema migrations (v7.2.0, SB-7): the options a drain was started with (all NULL for a drain without them).
            await AddColumnIfNotExistsAsync("origin_servers", "drain_deadline_ms", "INTEGER", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("origin_servers", "drain_close_websockets", "BOOLEAN", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("origin_servers", "drain_websocket_close_code", "INTEGER", token).ConfigureAwait(false);
            // v7.0.0 (L4.4): the HTTP listener that received a request (NULL for older rows). The index behind the history
            // listener filter is created with the other history indexes below, after the column exists.
            await AddColumnIfNotExistsAsync("request_history", "listener_id", "VARCHAR(64)", token).ConfigureAwait(false);
            // v7.4.0: the values redaction rules changed (JSON list of marks; NULL when none).
            await AddColumnIfNotExistsAsync("request_history", "redactions", "TEXT", token).ConfigureAwait(false);
            // v7.0.0 (H2.4): the TCP endpoint's connection log policy (all NULL when it inherits).
            await AddColumnIfNotExistsAsync("tcp_endpoints", "history_enabled", "BOOLEAN", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("tcp_endpoints", "history_sample_rate", "DOUBLE PRECISION", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("tcp_endpoints", "history_always_record_errors", "BOOLEAN", token).ConfigureAwait(false);

            // v7.0.0: which rows the settings file defines (SettingsImportService, MarkSettingsFileRowsAsync).
            await AddColumnIfNotExistsAsync("origin_servers", "settings_file", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("api_endpoints", "settings_file", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("tcp_endpoints", "settings_file", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("blocked_headers", "settings_file", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);
            // Schema migrations (v7.1.0, E9): the load balancer's address and whether an inbound PROXY header was read.
            await AddColumnIfNotExistsAsync("tcp_session_history", "peer_address", "VARCHAR(45)", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("tcp_session_history", "proxy_protocol_received", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);
            // Schema migration (v7.1.0, E8): the key of the TCP endpoint's session handler (NULL relays bytes).
            await AddColumnIfNotExistsAsync("tcp_endpoints", "handler", "VARCHAR(64)", token).ConfigureAwait(false);
            // Schema migration (v7.2.0, SB-6): endpoint PreservePathDotSegments.
            await AddColumnIfNotExistsAsync("api_endpoints", "preserve_path_dot_segments", "BOOLEAN NOT NULL DEFAULT FALSE", token).ConfigureAwait(false);

            // v7.0.0 (F10): management API history. IF NOT EXISTS, so it runs on new and existing databases alike.
            using (NpgsqlCommand managementCmd = _DataSource!.CreateCommand())
            {
                managementCmd.CommandText = ManagementHistoryTableSql;
                await managementCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            await InitializeAnalyticsSchemaAsync(token).ConfigureAwait(false);

            // v7.0.0 (query performance): composite indexes matching the history (its listener filter included), TCP
            // session, management history, and slow request filters and orderings (QueryIndexes), replacing the
            // single-column indexes on the same filters. Every statement is idempotent; on a large database the first
            // start builds them (docs/V6_TO_V7_MIGRATION.md has measured times).
            List<string> indexStatements = new List<string>(QueryIndexes.History);
            indexStatements.AddRange(QueryIndexes.SlowRequests);
            foreach (string name in QueryIndexes.Superseded) indexStatements.Add("DROP INDEX IF EXISTS " + name);
            foreach (string statement in indexStatements)
            {
                using (NpgsqlCommand indexCmd = _DataSource!.CreateCommand())
                {
                    indexCmd.CommandText = statement;
                    await indexCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        // Analytics tables (v7.0.0, F2 and F7). New tables only, so CREATE ... IF NOT EXISTS is the guard.
        private async Task InitializeAnalyticsSchemaAsync(CancellationToken token)
        {
            string sql = @"
                -- Analytics (v7.0.0, F2): one row per tier, bucket, instance, and series. Histograms use the layout of AnalyticsHistogramCodec.
                CREATE TABLE IF NOT EXISTS analytics_rollups (
                    bucket_minutes INTEGER NOT NULL,
                    bucket_start_utc TIMESTAMP(6) NOT NULL,
                    instance_id VARCHAR(255) NOT NULL,
                    listener_id VARCHAR(255) NOT NULL,
                    protocol VARCHAR(64) NOT NULL,
                    client_http_version VARCHAR(64),
                    endpoint_identifier VARCHAR(255),
                    tcp_endpoint_identifier VARCHAR(255),
                    origin_identifier VARCHAR(255),
                    origin_protocol VARCHAR(64),
                    status_class VARCHAR(64) NOT NULL,
                    status_code INTEGER,
                    source VARCHAR(64),
                    close_reason VARCHAR(64),
                    request_count BIGINT NOT NULL,
                    bytes_in BIGINT NOT NULL,
                    bytes_out BIGINT NOT NULL,
                    total_histogram BYTEA NOT NULL,
                    ttfb_histogram BYTEA NOT NULL,
                    origin_histogram BYTEA NOT NULL,
                    overhead_histogram BYTEA NOT NULL,
                    request_size_histogram BYTEA NOT NULL,
                    response_size_histogram BYTEA NOT NULL,
                    peak_concurrent BIGINT NOT NULL DEFAULT 0
                );

                -- Analytics connection setup histograms (v7.0.0, F1.6), by setup kind and the kind's dimensions
                CREATE TABLE IF NOT EXISTS analytics_setup_rollups (
                    bucket_minutes INTEGER NOT NULL,
                    bucket_start_utc TIMESTAMP(6) NOT NULL,
                    instance_id VARCHAR(255) NOT NULL,
                    kind VARCHAR(64) NOT NULL,
                    listener_id VARCHAR(255),
                    tcp_endpoint_identifier VARCHAR(255),
                    origin_identifier VARCHAR(255),
                    protocol VARCHAR(64),
                    tls_version VARCHAR(64),
                    cipher_suite VARCHAR(255),
                    setup_count BIGINT NOT NULL,
                    unmeasured_count BIGINT NOT NULL,
                    histogram BYTEA NOT NULL
                );

                -- Analytics named counters (v7.0.0)
                CREATE TABLE IF NOT EXISTS analytics_counters (
                    bucket_minutes INTEGER NOT NULL,
                    bucket_start_utc TIMESTAMP(6) NOT NULL,
                    instance_id VARCHAR(255) NOT NULL,
                    name VARCHAR(64) NOT NULL,
                    listener_id VARCHAR(255),
                    endpoint_identifier VARCHAR(255),
                    tcp_endpoint_identifier VARCHAR(255),
                    origin_identifier VARCHAR(255),
                    counter_value BIGINT NOT NULL
                );

                -- Analytics dimension counts (v7.0.0): values outside the series key, such as the gRPC status
                CREATE TABLE IF NOT EXISTS analytics_dimension_counts (
                    bucket_minutes INTEGER NOT NULL,
                    bucket_start_utc TIMESTAMP(6) NOT NULL,
                    instance_id VARCHAR(255) NOT NULL,
                    kind VARCHAR(64) NOT NULL,
                    listener_id VARCHAR(255),
                    endpoint_identifier VARCHAR(255),
                    tcp_endpoint_identifier VARCHAR(255),
                    origin_identifier VARCHAR(255),
                    dimension_value VARCHAR(255) NOT NULL,
                    request_count BIGINT NOT NULL,
                    success_count BIGINT NOT NULL DEFAULT 0,
                    client_error_count BIGINT NOT NULL DEFAULT 0,
                    server_error_count BIGINT NOT NULL DEFAULT 0
                );

                -- Analytics instances (v7.0.0, F7): last flush of each instance writing to this database
                CREATE TABLE IF NOT EXISTS analytics_instances (
                    instance_id VARCHAR(255) PRIMARY KEY,
                    last_flush_utc TIMESTAMP(6) NOT NULL,
                    version VARCHAR(64),
                    flush_interval_seconds INTEGER NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_analytics_rollups_bucket ON analytics_rollups(bucket_minutes, bucket_start_utc, instance_id);
                CREATE INDEX IF NOT EXISTS idx_analytics_rollups_listener ON analytics_rollups(listener_id);
                CREATE INDEX IF NOT EXISTS idx_analytics_rollups_endpoint ON analytics_rollups(endpoint_identifier);
                CREATE INDEX IF NOT EXISTS idx_analytics_rollups_tcp_endpoint ON analytics_rollups(tcp_endpoint_identifier);
                CREATE INDEX IF NOT EXISTS idx_analytics_rollups_origin ON analytics_rollups(origin_identifier);
                CREATE INDEX IF NOT EXISTS idx_analytics_rollups_protocol ON analytics_rollups(protocol);
                CREATE INDEX IF NOT EXISTS idx_analytics_setup_bucket ON analytics_setup_rollups(bucket_minutes, bucket_start_utc, instance_id);
                CREATE INDEX IF NOT EXISTS idx_analytics_counters_bucket ON analytics_counters(bucket_minutes, bucket_start_utc, instance_id);
                CREATE INDEX IF NOT EXISTS idx_analytics_dimensions_bucket ON analytics_dimension_counts(bucket_minutes, bucket_start_utc, instance_id);

                -- Analytics gauge samples (v7.0.0, F3): readings folded per bucket, gauge, and dimension values
                CREATE TABLE IF NOT EXISTS analytics_samples (
                    bucket_minutes INTEGER NOT NULL,
                    bucket_start_utc TIMESTAMP(6) NOT NULL,
                    instance_id TEXT NOT NULL,
                    gauge TEXT NOT NULL,
                    listener_id TEXT,
                    protocol TEXT,
                    endpoint_identifier TEXT,
                    origin_identifier TEXT,
                    certificate TEXT,
                    last_value DOUBLE PRECISION NOT NULL,
                    min_value DOUBLE PRECISION NOT NULL,
                    max_value DOUBLE PRECISION NOT NULL,
                    sum_value DOUBLE PRECISION NOT NULL,
                    sample_count BIGINT NOT NULL
                );

                -- Analytics slow requests (v7.0.0, F8)
                CREATE TABLE IF NOT EXISTS analytics_slow_requests (
                    id TEXT PRIMARY KEY,
                    instance_id TEXT NOT NULL,
                    created_utc TIMESTAMP(6) NOT NULL,
                    listener_id TEXT NOT NULL,
                    protocol TEXT NOT NULL,
                    client_http_version TEXT,
                    endpoint_identifier TEXT,
                    tcp_endpoint_identifier TEXT,
                    origin_identifier TEXT,
                    origin_protocol TEXT,
                    http_method TEXT,
                    path TEXT,
                    status_code INTEGER,
                    status_class TEXT NOT NULL,
                    source TEXT,
                    grpc_status TEXT,
                    close_reason TEXT,
                    outcome TEXT,
                    ttfb_ms DOUBLE PRECISION,
                    origin_ms DOUBLE PRECISION,
                    total_ms DOUBLE PRECISION,
                    bytes_in BIGINT NOT NULL,
                    bytes_out BIGINT NOT NULL,
                    client_ip TEXT,
                    request_id TEXT,
                    connection_guid TEXT
                );

                CREATE INDEX IF NOT EXISTS idx_analytics_samples_bucket ON analytics_samples(bucket_minutes, bucket_start_utc, gauge);
            ";

            string[] statements = sql.Split(new[] { ";\r\n", ";\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string statement in statements)
            {
                string trimmed = statement.Trim();
                if (String.IsNullOrEmpty(trimmed)) continue;

                using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
                {
                    cmd.CommandText = trimmed;
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            // Analytics rollups made before peak concurrency was stored (v7.0.0 development databases).
            await AddColumnIfNotExistsAsync("analytics_rollups", "peak_concurrent", "BIGINT NOT NULL DEFAULT 0", token).ConfigureAwait(false);

            // Dimension counts made before status was kept per value (v7.0.0 development databases): 0 in every class.
            await AddColumnIfNotExistsAsync("analytics_dimension_counts", "success_count", "BIGINT NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("analytics_dimension_counts", "client_error_count", "BIGINT NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await AddColumnIfNotExistsAsync("analytics_dimension_counts", "server_error_count", "BIGINT NOT NULL DEFAULT 0", token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        protected override Dictionary<string, object?> ConfigurationColumnValues(object record)
        {
            ArgumentNullException.ThrowIfNull(record);
            return GetColumnValues(record);
        }

        /// <inheritdoc />
        protected override async Task RunInTransactionAsync(Func<DbCommand, Task> body, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(body);
            using (NpgsqlConnection connection = await _DataSource!.OpenConnectionAsync(token).ConfigureAwait(false))
            using (NpgsqlTransaction transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            using (NpgsqlCommand cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                try
                {
                    await body(cmd).ConfigureAwait(false);
                    await transaction.CommitAsync(token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    try
                    {
                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // The transaction is already gone; nothing was committed.
                    }
                    throw;
                }
            }
        }

        private const string ManagementHistoryTableSql = @"
            CREATE TABLE IF NOT EXISTS management_history (
                id BIGSERIAL PRIMARY KEY,
                guid VARCHAR(36) NOT NULL UNIQUE,
                timestamp_utc TIMESTAMP(6) NOT NULL,
                instance_id VARCHAR(255),
                http_method VARCHAR(10) NOT NULL,
                route_template VARCHAR(2000) NOT NULL,
                request_path VARCHAR(2000) NOT NULL,
                status_code INTEGER NOT NULL,
                success BOOLEAN NOT NULL DEFAULT FALSE,
                duration_ms DOUBLE PRECISION NOT NULL DEFAULT 0,
                principal VARCHAR(255),
                auth_method VARCHAR(16) NOT NULL DEFAULT 'None',
                client_ip VARCHAR(45),
                request_body_size BIGINT NOT NULL DEFAULT 0,
                request_body TEXT
            )";

        private async Task AddColumnIfNotExistsAsync(string tableName, string columnName, string columnDefinition, CancellationToken token)
        {
            try
            {
                using (NpgsqlCommand checkCmd = _DataSource!.CreateCommand())
                {
                    checkCmd.CommandText = $"SELECT COUNT(*) FROM information_schema.columns WHERE table_name = '{tableName}' AND column_name = '{columnName}'";
                    object? result = await checkCmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (result != null && Convert.ToInt64(result) == 0)
                    {
                        using (NpgsqlCommand alterCmd = _DataSource!.CreateCommand())
                        {
                            alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition}";
                            await alterCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch
            {
                // Ignore errors, column may already exist
            }
        }

        /// <inheritdoc />
        public override async Task<T> InsertAsync<T>(T record, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(record);

            // A history record with tags is written with its request_history_tags rows in one transaction.
            if (record is RequestHistory tagged && tagged.Tags.Count > 0)
            {
                await InsertBatchAsync(new List<RequestHistory> { tagged }, token).ConfigureAwait(false);
                return record;
            }

            string tableName = GetTableName<T>();
            Dictionary<string, object?> values = GetColumnValues(record);

            List<string> columns = values.Keys.ToList();
            List<string> parameters = columns.Select(c => "@" + c).ToList();

            // Handle SERIAL columns for auto-increment
            bool hasAutoIncrement = record is EndpointOriginMapping or EndpointRoute or UrlRewrite or BlockedHeader or TcpSessionRecord;
            string returningClause = hasAutoIncrement ? " RETURNING id" : "";

            string sql = $"INSERT INTO {tableName} ({String.Join(", ", columns)}) VALUES ({String.Join(", ", parameters)}){returningClause}";

            using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
            {
                cmd.CommandText = sql;
                foreach (KeyValuePair<string, object?> kvp in values)
                {
                    cmd.Parameters.AddWithValue("@" + kvp.Key, kvp.Value ?? DBNull.Value);
                }

                if (hasAutoIncrement)
                {
                    object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (record is TcpSessionRecord session)
                    {
                        session.Id = Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
                        return record;
                    }

                    int newId = Convert.ToInt32(result);

                    if (record is EndpointOriginMapping mapping)
                        mapping.Id = newId;
                    else if (record is EndpointRoute route)
                        route.Id = newId;
                    else if (record is UrlRewrite rewrite)
                        rewrite.Id = newId;
                    else if (record is BlockedHeader header)
                        header.Id = newId;
                }
                else
                {
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            return record;
        }

        /// <inheritdoc />
        public override async Task<int> InsertRequestHistoryBatchAsync(IReadOnlyList<RequestHistory> records, CancellationToken token = default)
        {
            return await InsertBatchAsync(records, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public override async Task<int> InsertManagementHistoryBatchAsync(IReadOnlyList<ManagementHistoryRecord> records, CancellationToken token = default)
        {
            return await InsertBatchAsync(records, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public override async Task<int> InsertTcpSessionBatchAsync(IReadOnlyList<TcpSessionRecord> records, CancellationToken token = default)
        {
            return await InsertBatchAsync(records, token).ConfigureAwait(false);
        }

        // One INSERT per record, sent together as one batch (one round trip) inside one transaction.
        private async Task<int> InsertBatchAsync<T>(IReadOnlyList<T> records, CancellationToken token) where T : class
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(records);
            if (records.Any(r => r == null)) throw new ArgumentNullException(nameof(records), "The batch contains a null record.");
            if (records.Count == 0) return 0;

            List<string> columns = GetColumnValues(records[0]).Keys.ToList();
            string sql = "INSERT INTO " + GetTableName<T>() + " (" + String.Join(", ", columns) + ") VALUES ("
                + String.Join(", ", Enumerable.Range(1, columns.Count).Select(i => "$" + i)) + ")";

            await using (NpgsqlConnection connection = await _DataSource!.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            await using (NpgsqlBatch batch = new NpgsqlBatch(connection, transaction))
            {
                foreach (T record in records)
                {
                    Dictionary<string, object?> values = GetColumnValues(record);
                    NpgsqlBatchCommand command = new NpgsqlBatchCommand(sql);
                    foreach (string column in columns)
                    {
                        command.Parameters.Add(new NpgsqlParameter { Value = values[column] ?? DBNull.Value });
                    }
                    batch.BatchCommands.Add(command);

                    // request_history_tags rows go in the same batch and transaction, after their record.
                    if (record is RequestHistory history && history.Tags.Count > 0)
                    {
                        string requestId = history.RequestId.ToString();
                        foreach (KeyValuePair<string, string> tag in history.Tags)
                        {
                            NpgsqlBatchCommand tagCommand = new NpgsqlBatchCommand("INSERT INTO request_history_tags (request_id, tag_key, tag_value) VALUES ($1, $2, $3)");
                            tagCommand.Parameters.Add(new NpgsqlParameter { Value = requestId });
                            tagCommand.Parameters.Add(new NpgsqlParameter { Value = tag.Key });
                            tagCommand.Parameters.Add(new NpgsqlParameter { Value = tag.Value ?? "" });
                            batch.BatchCommands.Add(tagCommand);
                        }
                    }
                }

                // Disposing the transaction without a commit rolls it back, so a failed batch stores nothing.
                await batch.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                await transaction.CommitAsync(token).ConfigureAwait(false);
            }

            return records.Count;
        }

        /// <inheritdoc />
        public override async Task<T?> SelectByIdAsync<T>(string id, CancellationToken token = default) where T : class
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            if (String.IsNullOrEmpty(id)) return null;

            string tableName = GetTableName<T>();
            string idColumn = GetIdColumnName<T>();
            string sql = $"SELECT * FROM {tableName} WHERE {idColumn} = @id";

            using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@id", id);

                using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        return MapReaderToObject<T>(reader);
                    }
                }
            }

            return null;
        }

        /// <inheritdoc />
        public override async Task<T?> SelectByIdAsync<T>(int id, CancellationToken token = default) where T : class
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            string tableName = GetTableName<T>();
            string idColumn = GetIdColumnName<T>();
            string sql = $"SELECT * FROM {tableName} WHERE {idColumn} = @id";

            using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@id", id);

                using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        return MapReaderToObject<T>(reader);
                    }
                }
            }

            return null;
        }

        /// <inheritdoc />
        public override async Task<T?> SelectByGuidAsync<T>(Guid guid, CancellationToken token = default) where T : class
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            if (guid == Guid.Empty) return null;

            string tableName = GetTableName<T>();
            string guidColumn = GetGuidColumnName<T>();
            string sql = $"SELECT * FROM {tableName} WHERE {guidColumn} = @guid";

            using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@guid", guid.ToString());

                using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        return MapReaderToObject<T>(reader);
                    }
                }
            }

            return null;
        }

        /// <inheritdoc />
        public override async Task<T> UpdateAsync<T>(T record, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(record);

            string tableName = GetTableName<T>();
            string idColumn = GetIdColumnName<T>();
            Dictionary<string, object?> values = GetColumnValues(record);
            object? idValue = values[idColumn];
            values.Remove(idColumn);

            List<string> setClauses = values.Keys.Select(c => $"{c} = @{c}").ToList();
            string sql = $"UPDATE {tableName} SET {String.Join(", ", setClauses)} WHERE {idColumn} = @id";

            using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@id", idValue ?? DBNull.Value);
                foreach (KeyValuePair<string, object?> kvp in values)
                {
                    cmd.Parameters.AddWithValue("@" + kvp.Key, kvp.Value ?? DBNull.Value);
                }
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            return record;
        }

        /// <inheritdoc />
        public override async Task DeleteAsync<T>(T record, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(record);

            string tableName = GetTableName<T>();
            string idColumn = GetIdColumnName<T>();
            Dictionary<string, object?> values = GetColumnValues(record);
            object? idValue = values[idColumn];

            string sql = $"DELETE FROM {tableName} WHERE {idColumn} = @id";

            using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@id", idValue ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public override async Task<bool> ExistsAsync<T>(string id, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            if (String.IsNullOrEmpty(id)) return false;

            string tableName = GetTableName<T>();
            string idColumn = GetIdColumnName<T>();
            string sql = $"SELECT COUNT(*) FROM {tableName} WHERE {idColumn} = @id";

            using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@id", id);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return Convert.ToInt64(result) > 0;
            }
        }

        /// <inheritdoc />
        public override async Task<bool> ExistsAsync<T>(int id, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            string tableName = GetTableName<T>();
            string idColumn = GetIdColumnName<T>();
            string sql = $"SELECT COUNT(*) FROM {tableName} WHERE {idColumn} = @id";

            using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@id", id);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return Convert.ToInt64(result) > 0;
            }
        }

        /// <inheritdoc />
        public override async Task<bool> ExistsAsync<T>(Guid guid, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            if (guid == Guid.Empty) return false;

            string tableName = GetTableName<T>();
            string guidColumn = GetGuidColumnName<T>();
            string sql = $"SELECT COUNT(*) FROM {tableName} WHERE {guidColumn} = @guid";

            using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@guid", guid.ToString());
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return Convert.ToInt64(result) > 0;
            }
        }

        /// <inheritdoc />
        public override async Task<long> CountAsync<T>(CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            string tableName = GetTableName<T>();
            string sql = $"SELECT COUNT(*) FROM {tableName}";

            using (NpgsqlCommand cmd = _DataSource!.CreateCommand())
            {
                cmd.CommandText = sql;
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return Convert.ToInt64(result);
            }
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc />
        protected override Task<DbCommand> CreateEnumerationCommandAsync(CancellationToken token)
        {
            return Task.FromResult<DbCommand>(_DataSource!.CreateCommand());
        }

        /// <summary>
        /// Whole buckets between the window start and the column. The difference is an interval shorter than the
        /// window (at most 1000 buckets), so its seconds as double precision are exact to the stored microsecond and
        /// FLOOR never moves a row across a bucket edge.
        /// </summary>
        /// <param name="column">Timestamp column name.</param>
        /// <param name="startParameter">Parameter name holding the window start.</param>
        /// <param name="intervalSeconds">Bucket width in seconds.</param>
        /// <returns>SQL expression.</returns>
        protected override string? BucketIndexExpression(string column, string startParameter, int intervalSeconds)
        {
            return "CAST(FLOOR(date_part('epoch', " + column + " - " + startParameter + ") / "
                + intervalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + ") AS BIGINT)";
        }

        /// <summary>
        /// <c>DELETE FROM {table} WHERE {key} = ANY(ARRAY({select}))</c>: the keys are collected first and deleted
        /// through the primary key index. PostgreSQL plans the <c>IN (subquery)</c> form as a hash semi join over a
        /// sequential scan of the whole table, once per chunk.
        /// </summary>
        /// <param name="table">Table name.</param>
        /// <param name="primaryKey">Primary key column.</param>
        /// <param name="select">SELECT of at most one chunk of primary keys.</param>
        /// <returns>SQL statement.</returns>
        protected override string ChunkDeleteStatement(string table, string primaryKey, string select)
        {
            return "DELETE FROM " + table + " WHERE " + primaryKey + " = ANY(ARRAY(" + select + "))";
        }

        /// <inheritdoc />
        protected override T MapEnumerationRecord<T>(DbDataReader reader)
        {
            if (typeof(T) == typeof(SlowRequest)) return (AnalyticsTableAccess.ReadSlowRequest(reader) as T)!;
            return MapReaderToObject<T>((NpgsqlDataReader)reader);
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (!Disposed)
            {
                if (disposing)
                {
                    _DataSource?.Dispose();
                    _DataSource = null;
                }
            }
            base.Dispose(disposing);
        }

        /// <inheritdoc />
        protected override async ValueTask DisposeAsyncCore()
        {
            if (_DataSource != null)
            {
                await _DataSource.DisposeAsync().ConfigureAwait(false);
                _DataSource = null;
            }
            await base.DisposeAsyncCore().ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static string GetTableName<T>()
        {
            Type type = typeof(T);
            return type.Name switch
            {
                nameof(UserMaster) => "user_master",
                nameof(Credential) => "credentials",
                nameof(OriginServerConfig) => "origin_servers",
                nameof(ApiEndpointConfig) => "api_endpoints",
                nameof(EndpointOriginMapping) => "endpoint_origin_mappings",
                nameof(EndpointRoute) => "endpoint_routes",
                nameof(UrlRewrite) => "url_rewrites",
                nameof(BlockedHeader) => "blocked_headers",
                nameof(RequestHistory) => "request_history",
                nameof(ManagementHistoryRecord) => "management_history",
                nameof(SchemaVersion) => "schema_version",
                nameof(AcmeRecord) => "acme_records",
                nameof(TlsCertificateRecord) => "tls_certificates",
                nameof(TcpEndpointConfig) => "tcp_endpoints",
                nameof(TcpSessionRecord) => "tcp_session_history",
                _ => throw new NotSupportedException($"Type {type.Name} is not supported.")
            };
        }

        private static string GetIdColumnName<T>()
        {
            Type type = typeof(T);
            return type.Name switch
            {
                nameof(UserMaster) => "guid",
                nameof(Credential) => "guid",
                nameof(OriginServerConfig) => "identifier",
                nameof(ApiEndpointConfig) => "identifier",
                nameof(EndpointOriginMapping) => "id",
                nameof(EndpointRoute) => "id",
                nameof(UrlRewrite) => "id",
                nameof(BlockedHeader) => "id",
                nameof(RequestHistory) => "request_id",
                nameof(ManagementHistoryRecord) => "id",
                nameof(SchemaVersion) => "version",
                nameof(AcmeRecord) => "id",
                nameof(TlsCertificateRecord) => "name",
                nameof(TcpEndpointConfig) => "identifier",
                nameof(TcpSessionRecord) => "id",
                _ => throw new NotSupportedException($"Type {type.Name} is not supported.")
            };
        }

        private static string GetGuidColumnName<T>()
        {
            Type type = typeof(T);
            return type.Name switch
            {
                nameof(UserMaster) => "guid",
                nameof(Credential) => "guid",
                nameof(RequestHistory) => "request_id",
                nameof(TcpSessionRecord) => "connection_guid",
                _ => "guid"
            };
        }

        private static Dictionary<string, object?> GetColumnValues<T>(T record)
        {
            Dictionary<string, object?> values = new Dictionary<string, object?>();

            switch (record)
            {
                case UserMaster u:
                    values["guid"] = u.GUID.ToString();
                    values["username"] = u.Username;
                    values["email"] = u.Email;
                    values["first_name"] = u.FirstName;
                    values["last_name"] = u.LastName;
                    values["active"] = u.Active;
                    values["is_admin"] = u.IsAdmin;
                    values["created_utc"] = NormalizeUtc(u.CreatedUtc);
                    values["modified_utc"] = NormalizeUtc(u.ModifiedUtc);
                    values["last_login_utc"] = NormalizeUtc(u.LastLoginUtc);
                    values["password_hash"] = u.PasswordHash;
                    values["must_change_password"] = u.MustChangePassword;
                    values["password_changed_utc"] = NormalizeUtc(u.PasswordChangedUtc);
                    break;

                case Credential c:
                    values["guid"] = c.GUID.ToString();
                    values["user_guid"] = c.UserGUID.ToString();
                    values["name"] = c.Name;
                    values["description"] = c.Description;
                    values["bearer_token_hash"] = c.BearerTokenHash;
                    values["active"] = c.Active;
                    values["is_read_only"] = c.IsReadOnly;
                    values["api_key_endpoints"] = PolicyCloner.Serialize(c.ApiKeyEndpoints);
                    values["created_utc"] = NormalizeUtc(c.CreatedUtc);
                    values["expires_utc"] = NormalizeUtc(c.ExpiresUtc);
                    values["last_used_utc"] = NormalizeUtc(c.LastUsedUtc);
                    values["bearer_token_encrypted"] = c.BearerTokenEncrypted;
                    break;

                case OriginServerConfig o:
                    values["identifier"] = o.Identifier;
                    values["name"] = o.Name;
                    values["hostname"] = o.Hostname;
                    values["port"] = o.Port;
                    values["ssl"] = o.Ssl;
                    values["health_check_interval_ms"] = o.HealthCheckIntervalMs;
                    values["health_check_method"] = o.HealthCheckMethod;
                    values["health_check_url"] = o.HealthCheckUrl;
                    values["unhealthy_threshold"] = o.UnhealthyThreshold;
                    values["healthy_threshold"] = o.HealthyThreshold;
                    values["max_parallel_requests"] = o.MaxParallelRequests;
                    values["rate_limit_requests_threshold"] = o.RateLimitRequestsThreshold;
                    values["log_request"] = o.LogRequest;
                    values["log_request_body"] = o.LogRequestBody;
                    values["log_response"] = o.LogResponse;
                    values["log_response_body"] = o.LogResponseBody;
                    values["capture_request_body"] = o.CaptureRequestBody;
                    values["capture_response_body"] = o.CaptureResponseBody;
                    values["capture_request_headers"] = o.CaptureRequestHeaders;
                    values["capture_response_headers"] = o.CaptureResponseHeaders;
                    values["max_capture_request_body_size"] = o.MaxCaptureRequestBodySize;
                    values["max_capture_response_body_size"] = o.MaxCaptureResponseBodySize;
                    values["slow_start_ms"] = o.SlowStartMs;
                    values["max_failures"] = o.MaxFailures;
                    values["ejection_duration_ms"] = o.EjectionDurationMs;
                    values["max_ejection_duration_ms"] = o.MaxEjectionDurationMs;
                    values["ejection_backoff_window_ms"] = o.EjectionBackoffWindowMs;
                    values["type"] = o.Type.ToString();
                    values["health_from"] = o.HealthFrom;
                    values["draining"] = o.Draining;
                    values["drain_started_utc"] = NormalizeUtc(o.DrainStartedUtc);
                    values["drain_deadline_ms"] = o.DrainOptions?.DeadlineMs;
                    values["drain_close_websockets"] = o.DrainOptions?.CloseWebSockets;
                    values["drain_websocket_close_code"] = o.DrainOptions?.WebSocketCloseCode;
                    values["policies_json"] = OriginPolicySet.ToJson(o);
                    values["created_utc"] = NormalizeUtc(o.CreatedUtc);
                    values["modified_utc"] = NormalizeUtc(o.ModifiedUtc);
                    break;

                case ApiEndpointConfig e:
                    values["identifier"] = e.Identifier;
                    values["name"] = e.Name;
                    values["timeout_ms"] = e.TimeoutMs;
                    values["load_balancing_mode"] = e.LoadBalancingMode;
                    values["block_http10"] = e.BlockHttp10;
                    values["preserve_host"] = e.PreserveHost;
                    values["preserve_path_dot_segments"] = e.PreservePathDotSegments;
                    values["max_request_body_size"] = e.MaxRequestBodySize;
                    values["log_request_full"] = e.LogRequestFull;
                    values["log_request_body"] = e.LogRequestBody;
                    values["log_response_body"] = e.LogResponseBody;
                    values["include_auth_context_header"] = e.IncludeAuthContextHeader;
                    values["auth_context_header"] = e.AuthContextHeader;
                    values["use_global_blocked_headers"] = e.UseGlobalBlockedHeaders;
                    values["capture_request_body"] = e.CaptureRequestBody;
                    values["capture_response_body"] = e.CaptureResponseBody;
                    values["capture_request_headers"] = e.CaptureRequestHeaders;
                    values["capture_response_headers"] = e.CaptureResponseHeaders;
                    values["max_capture_request_body_size"] = e.MaxCaptureRequestBodySize;
                    values["max_capture_response_body_size"] = e.MaxCaptureResponseBodySize;
                    values["sticky_session_enabled"] = e.StickySessionEnabled;
                    values["sticky_session_header"] = e.StickySessionHeader;
                    values["max_retries"] = e.MaxRetries;
                    values["retry_on_5xx"] = e.RetryOn5xx;
                    values["listeners"] = PolicyCloner.Serialize(e.Listeners);
                    values["policies_json"] = EndpointPolicySet.ToJson(e);
                    values["created_utc"] = NormalizeUtc(e.CreatedUtc);
                    values["modified_utc"] = NormalizeUtc(e.ModifiedUtc);
                    break;

                case EndpointOriginMapping m:
                    if (m.Id > 0) values["id"] = m.Id;
                    values["endpoint_identifier"] = m.EndpointIdentifier;
                    values["origin_identifier"] = m.OriginIdentifier;
                    values["sort_order"] = m.SortOrder;
                    values["weight"] = m.Weight;
                    values["priority"] = m.Priority;
                    values["canary_header"] = m.CanaryHeader;
                    values["canary_value"] = m.CanaryValue;
                    break;

                case EndpointRoute r:
                    if (r.Id > 0) values["id"] = r.Id;
                    values["endpoint_identifier"] = r.EndpointIdentifier;
                    values["http_method"] = r.HttpMethod;
                    values["url_pattern"] = r.UrlPattern;
                    values["requires_authentication"] = r.RequiresAuthentication;
                    values["sort_order"] = r.SortOrder;
                    break;

                case UrlRewrite w:
                    if (w.Id > 0) values["id"] = w.Id;
                    values["endpoint_identifier"] = w.EndpointIdentifier;
                    values["http_method"] = w.HttpMethod;
                    values["source_pattern"] = w.SourcePattern;
                    values["target_pattern"] = w.TargetPattern;
                    values["sort_order"] = w.SortOrder;
                    break;

                case BlockedHeader h:
                    if (h.Id > 0) values["id"] = h.Id;
                    values["header_name"] = h.HeaderName;
                    break;

                case TlsCertificateRecord tc:
                    values["name"] = tc.Name;
                    values["host_names"] = System.Text.Json.JsonSerializer.Serialize(tc.HostNames);
                    values["issuer"] = tc.Issuer.ToString();
                    values["source"] = tc.Source.ToString();
                    values["thumbprint"] = tc.Thumbprint;
                    values["serial_number"] = tc.SerialNumber;
                    values["not_before_utc"] = NormalizeUtc(tc.NotBeforeUtc);
                    values["not_after_utc"] = NormalizeUtc(tc.NotAfterUtc);
                    values["created_utc"] = NormalizeUtc(tc.CreatedUtc);
                    values["updated_utc"] = NormalizeUtc(tc.UpdatedUtc);
                    values["last_used_utc"] = NormalizeUtc(tc.LastUsedUtc);
                    values["renew_at_utc"] = NormalizeUtc(tc.RenewAtUtc);
                    values["renewal_info_check_utc"] = NormalizeUtc(tc.RenewalInfoCheckUtc);
                    values["last_attempt_utc"] = NormalizeUtc(tc.LastAttemptUtc);
                    values["last_error"] = tc.LastError;
                    values["value"] = tc.EncryptedPfx;
                    break;

                case AcmeRecord ar:
                    values["id"] = ar.Id;
                    values["value"] = ar.Value;
                    values["updated_utc"] = NormalizeUtc(ar.UpdatedUtc);
                    break;

                case TcpEndpointConfig t:
                    // The origin list and the IP filter entries live in child tables (ReplaceTcpEndpointListsAsync).
                    values["identifier"] = t.Identifier;
                    values["name"] = t.Name;
                    values["listener_id"] = t.Listener ?? "";
                    values["load_balancing_mode"] = t.LoadBalancing.ToString();
                    values["connect_timeout_ms"] = t.ConnectTimeoutMs;
                    values["idle_timeout_ms"] = t.IdleTimeoutMs;
                    values["max_connection_lifetime_ms"] = t.MaxConnectionLifetimeMs;
                    values["drain_timeout_ms"] = t.DrainTimeoutMs;
                    values["ip_filter_enabled"] = t.IpFilter.Enabled;
                    values["ip_filter_mode"] = t.IpFilter.Mode.ToString();
                    values["proxy_protocol"] = t.ProxyProtocol.ToString();
                    values["history_enabled"] = t.History?.Enabled;
                    values["history_sample_rate"] = t.History?.SampleRate;
                    values["history_always_record_errors"] = t.History?.AlwaysRecordErrors;
                    values["handler"] = t.Handler;
                    values["created_utc"] = NormalizeUtc(t.CreatedUtc);
                    values["modified_utc"] = NormalizeUtc(t.ModifiedUtc);
                    break;

                case RequestHistory rh:
                    values["request_id"] = rh.RequestId.ToString();
                    values["timestamp_utc"] = NormalizeUtc(rh.TimestampUtc);
                    values["http_method"] = rh.HttpMethod;
                    values["request_path"] = rh.RequestPath;
                    values["query_string"] = rh.QueryString;
                    values["endpoint_identifier"] = rh.EndpointIdentifier;
                    values["origin_identifier"] = rh.OriginIdentifier;
                    values["client_ip"] = rh.ClientIp;
                    values["listener_id"] = rh.ListenerId;
                    values["request_body_size"] = rh.RequestBodySize;
                    values["request_body"] = rh.RequestBody;
                    values["request_headers"] = rh.RequestHeaders;
                    values["status_code"] = rh.StatusCode;
                    values["response_body_size"] = rh.ResponseBodySize;
                    values["response_body"] = rh.ResponseBody;
                    values["response_headers"] = rh.ResponseHeaders;
                    values["duration_ms"] = rh.DurationMs;
                    values["was_authenticated"] = rh.WasAuthenticated;
                    values["error_message"] = rh.ErrorMessage;
                    values["success"] = rh.Success;
                    values["redactions"] = SerializeRedactions(rh.Redactions);
                    break;

                case ManagementHistoryRecord mh:
                    // id is assigned by the database.
                    values["guid"] = mh.GUID.ToString();
                    values["timestamp_utc"] = NormalizeUtc(mh.TimestampUtc);
                    values["instance_id"] = mh.InstanceId;
                    values["http_method"] = mh.HttpMethod;
                    values["route_template"] = mh.RouteTemplate;
                    values["request_path"] = mh.RequestPath;
                    values["status_code"] = mh.StatusCode;
                    values["success"] = mh.Success;
                    values["duration_ms"] = mh.DurationMs;
                    values["principal"] = mh.Principal;
                    values["auth_method"] = mh.AuthMethod;
                    values["client_ip"] = mh.ClientIp;
                    values["request_body_size"] = mh.RequestBodySize;
                    values["request_body"] = mh.RequestBody;
                    break;

                case TcpSessionRecord ts:
                    // id is assigned by the database.
                    values["connection_guid"] = ts.ConnectionGUID.ToString();
                    values["instance_id"] = ts.InstanceId;
                    values["listener_id"] = ts.ListenerId;
                    values["tcp_endpoint_identifier"] = ts.TcpEndpointIdentifier;
                    values["origin_identifier"] = ts.OriginIdentifier;
                    values["client_address"] = ts.ClientAddress;
                    values["client_port"] = ts.ClientPort;
                    values["origin_address"] = ts.OriginAddress;
                    values["origin_port"] = ts.OriginPort;
                    values["connected_utc"] = NormalizeUtc(ts.ConnectedUtc);
                    values["origin_connected_utc"] = NormalizeUtc(ts.OriginConnectedUtc);
                    values["closed_utc"] = NormalizeUtc(ts.ClosedUtc);
                    values["connect_latency_ms"] = ts.ConnectLatencyMs;
                    values["dns_ms"] = ts.DnsMs;
                    values["tcp_connect_ms"] = ts.TcpConnectMs;
                    values["proxy_header_ms"] = ts.ProxyHeaderMs;
                    values["connect_attempts"] = ts.ConnectAttempts;
                    values["duration_ms"] = ts.DurationMs;
                    values["bytes_from_client"] = ts.BytesFromClient;
                    values["bytes_to_client"] = ts.BytesToClient;
                    values["close_reason"] = ts.CloseReason.ToString();
                    values["outcome"] = ts.Outcome.ToString();
                    values["proxy_protocol"] = ts.ProxyProtocol;
                    values["sni_hostname"] = ts.SniHostname;
                    values["peer_address"] = ts.PeerAddress;
                    values["proxy_protocol_received"] = ts.ProxyProtocolReceived;
                    break;

                case SchemaVersion sv:
                    values["version"] = sv.Version;
                    values["applied_utc"] = NormalizeUtc(sv.AppliedUtc);
                    values["description"] = sv.Description;
                    break;

                default:
                    throw new NotSupportedException($"Type {typeof(T).Name} is not supported.");
            }

            return values;
        }

        private static T MapReaderToObject<T>(NpgsqlDataReader reader) where T : class
        {
            Type type = typeof(T);

            if (type == typeof(UserMaster))
            {
                UserMaster u = new UserMaster
                {
                    GUID = Guid.Parse(reader.GetString(reader.GetOrdinal("guid"))),
                    Username = reader.GetString(reader.GetOrdinal("username")),
                    Active = reader.GetBoolean(reader.GetOrdinal("active")),
                    IsAdmin = reader.GetBoolean(reader.GetOrdinal("is_admin")),
                    CreatedUtc = ReadUtc(reader, "created_utc")
                };
                if (!reader.IsDBNull(reader.GetOrdinal("email")))
                    u.Email = reader.GetString(reader.GetOrdinal("email"));
                if (!reader.IsDBNull(reader.GetOrdinal("first_name")))
                    u.FirstName = reader.GetString(reader.GetOrdinal("first_name"));
                if (!reader.IsDBNull(reader.GetOrdinal("last_name")))
                    u.LastName = reader.GetString(reader.GetOrdinal("last_name"));
                if (!reader.IsDBNull(reader.GetOrdinal("modified_utc")))
                    u.ModifiedUtc = ReadUtc(reader, "modified_utc");
                if (!reader.IsDBNull(reader.GetOrdinal("last_login_utc")))
                    u.LastLoginUtc = ReadUtc(reader, "last_login_utc");
                u.PasswordHash = ReadNullableString(reader, "password_hash");
                u.MustChangePassword = reader.GetBoolean(reader.GetOrdinal("must_change_password"));
                if (!reader.IsDBNull(reader.GetOrdinal("password_changed_utc")))
                    u.PasswordChangedUtc = ReadUtc(reader, "password_changed_utc");
                return (u as T)!;
            }

            if (type == typeof(Credential))
            {
                Credential c = new Credential
                {
                    GUID = Guid.Parse(reader.GetString(reader.GetOrdinal("guid"))),
                    UserGUID = Guid.Parse(reader.GetString(reader.GetOrdinal("user_guid"))),
                    Active = reader.GetBoolean(reader.GetOrdinal("active")),
                    IsReadOnly = reader.GetBoolean(reader.GetOrdinal("is_read_only")),
                    CreatedUtc = ReadUtc(reader, "created_utc")
                };
                c.BearerTokenHash = reader.GetString(reader.GetOrdinal("bearer_token_hash"));
                if (!reader.IsDBNull(reader.GetOrdinal("name")))
                    c.Name = reader.GetString(reader.GetOrdinal("name"));
                if (!reader.IsDBNull(reader.GetOrdinal("description")))
                    c.Description = reader.GetString(reader.GetOrdinal("description"));
                if (!reader.IsDBNull(reader.GetOrdinal("expires_utc")))
                    c.ExpiresUtc = ReadUtc(reader, "expires_utc");
                if (!reader.IsDBNull(reader.GetOrdinal("last_used_utc")))
                    c.LastUsedUtc = ReadUtc(reader, "last_used_utc");
                c.ApiKeyEndpoints = PolicyCloner.Deserialize<List<string>>(ReadNullableString(reader, "api_key_endpoints")) ?? new List<string>();
                c.BearerTokenEncrypted = ReadNullableString(reader, "bearer_token_encrypted");
                return (c as T)!;
            }

            if (type == typeof(OriginServerConfig))
            {
                OriginServerConfig o = new OriginServerConfig
                {
                    Identifier = reader.GetString(reader.GetOrdinal("identifier")),
                    Hostname = reader.GetString(reader.GetOrdinal("hostname")),
                    Port = reader.GetInt32(reader.GetOrdinal("port")),
                    Ssl = reader.GetBoolean(reader.GetOrdinal("ssl")),
                    HealthCheckIntervalMs = reader.GetInt32(reader.GetOrdinal("health_check_interval_ms")),
                    HealthCheckMethod = reader.GetString(reader.GetOrdinal("health_check_method")),
                    HealthCheckUrl = reader.GetString(reader.GetOrdinal("health_check_url")),
                    UnhealthyThreshold = reader.GetInt32(reader.GetOrdinal("unhealthy_threshold")),
                    HealthyThreshold = reader.GetInt32(reader.GetOrdinal("healthy_threshold")),
                    MaxParallelRequests = reader.GetInt32(reader.GetOrdinal("max_parallel_requests")),
                    RateLimitRequestsThreshold = reader.GetInt32(reader.GetOrdinal("rate_limit_requests_threshold")),
                    LogRequest = reader.GetBoolean(reader.GetOrdinal("log_request")),
                    LogRequestBody = reader.GetBoolean(reader.GetOrdinal("log_request_body")),
                    LogResponse = reader.GetBoolean(reader.GetOrdinal("log_response")),
                    LogResponseBody = reader.GetBoolean(reader.GetOrdinal("log_response_body")),
                    CaptureRequestBody = reader.GetBoolean(reader.GetOrdinal("capture_request_body")),
                    CaptureResponseBody = reader.GetBoolean(reader.GetOrdinal("capture_response_body")),
                    CaptureRequestHeaders = reader.GetBoolean(reader.GetOrdinal("capture_request_headers")),
                    CaptureResponseHeaders = reader.GetBoolean(reader.GetOrdinal("capture_response_headers")),
                    MaxCaptureRequestBodySize = reader.GetInt32(reader.GetOrdinal("max_capture_request_body_size")),
                    MaxCaptureResponseBodySize = reader.GetInt32(reader.GetOrdinal("max_capture_response_body_size")),
                    SlowStartMs = reader.GetInt32(reader.GetOrdinal("slow_start_ms")),
                    MaxFailures = reader.GetInt32(reader.GetOrdinal("max_failures")),
                    EjectionDurationMs = reader.GetInt32(reader.GetOrdinal("ejection_duration_ms")),
                    MaxEjectionDurationMs = reader.GetInt32(reader.GetOrdinal("max_ejection_duration_ms")),
                    EjectionBackoffWindowMs = reader.GetInt32(reader.GetOrdinal("ejection_backoff_window_ms")),
                    CreatedUtc = ReadUtc(reader, "created_utc")
                };
                if (!reader.IsDBNull(reader.GetOrdinal("name")))
                    o.Name = reader.GetString(reader.GetOrdinal("name"));
                if (!reader.IsDBNull(reader.GetOrdinal("modified_utc")))
                    o.ModifiedUtc = ReadUtc(reader, "modified_utc");
                o.Type = ParseOriginType(ReadNullableString(reader, "type"));
                o.HealthFrom = ReadNullableString(reader, "health_from");
                o.Draining = reader.GetBoolean(reader.GetOrdinal("draining"));
                if (!reader.IsDBNull(reader.GetOrdinal("drain_started_utc")))
                    o.DrainStartedUtc = ReadUtc(reader, "drain_started_utc");
                int closeWebSocketsOrdinal = reader.GetOrdinal("drain_close_websockets");
                o.DrainOptions = ReadDrainOptions(
                    ReadNullableInt(reader, "drain_deadline_ms"),
                    reader.IsDBNull(closeWebSocketsOrdinal) ? null : reader.GetBoolean(closeWebSocketsOrdinal),
                    ReadNullableInt(reader, "drain_websocket_close_code"));
                OriginPolicySet.ApplyJson(ReadNullableString(reader, "policies_json"), o);
                return (o as T)!;
            }

            if (type == typeof(ApiEndpointConfig))
            {
                ApiEndpointConfig e = new ApiEndpointConfig
                {
                    Identifier = reader.GetString(reader.GetOrdinal("identifier")),
                    TimeoutMs = reader.GetInt32(reader.GetOrdinal("timeout_ms")),
                    LoadBalancingMode = reader.GetString(reader.GetOrdinal("load_balancing_mode")),
                    BlockHttp10 = reader.GetBoolean(reader.GetOrdinal("block_http10")),
                    PreserveHost = reader.GetBoolean(reader.GetOrdinal("preserve_host")),
                    PreservePathDotSegments = reader.GetBoolean(reader.GetOrdinal("preserve_path_dot_segments")),
                    MaxRequestBodySize = reader.GetInt64(reader.GetOrdinal("max_request_body_size")),
                    LogRequestFull = reader.GetBoolean(reader.GetOrdinal("log_request_full")),
                    LogRequestBody = reader.GetBoolean(reader.GetOrdinal("log_request_body")),
                    LogResponseBody = reader.GetBoolean(reader.GetOrdinal("log_response_body")),
                    IncludeAuthContextHeader = reader.GetBoolean(reader.GetOrdinal("include_auth_context_header")),
                    UseGlobalBlockedHeaders = reader.GetBoolean(reader.GetOrdinal("use_global_blocked_headers")),
                    CaptureRequestBody = reader.GetBoolean(reader.GetOrdinal("capture_request_body")),
                    CaptureResponseBody = reader.GetBoolean(reader.GetOrdinal("capture_response_body")),
                    CaptureRequestHeaders = reader.GetBoolean(reader.GetOrdinal("capture_request_headers")),
                    CaptureResponseHeaders = reader.GetBoolean(reader.GetOrdinal("capture_response_headers")),
                    MaxCaptureRequestBodySize = reader.GetInt32(reader.GetOrdinal("max_capture_request_body_size")),
                    MaxCaptureResponseBodySize = reader.GetInt32(reader.GetOrdinal("max_capture_response_body_size")),
                    StickySessionEnabled = reader.GetBoolean(reader.GetOrdinal("sticky_session_enabled")),
                    MaxRetries = reader.GetInt32(reader.GetOrdinal("max_retries")),
                    RetryOn5xx = reader.GetBoolean(reader.GetOrdinal("retry_on_5xx")),
                    CreatedUtc = ReadUtc(reader, "created_utc")
                };
                if (!reader.IsDBNull(reader.GetOrdinal("name")))
                    e.Name = reader.GetString(reader.GetOrdinal("name"));
                if (!reader.IsDBNull(reader.GetOrdinal("auth_context_header")))
                    e.AuthContextHeader = reader.GetString(reader.GetOrdinal("auth_context_header"));
                if (!reader.IsDBNull(reader.GetOrdinal("sticky_session_header")))
                    e.StickySessionHeader = reader.GetString(reader.GetOrdinal("sticky_session_header"));
                if (!reader.IsDBNull(reader.GetOrdinal("modified_utc")))
                    e.ModifiedUtc = ReadUtc(reader, "modified_utc");
                EndpointPolicySet.ApplyJson(ReadNullableString(reader, "policies_json"), e);
                e.Listeners = PolicyCloner.Deserialize<List<string>>(ReadNullableString(reader, "listeners")) ?? new List<string>();
                return (e as T)!;
            }

            if (type == typeof(EndpointOriginMapping))
            {
                EndpointOriginMapping m = new EndpointOriginMapping
                {
                    Id = reader.GetInt32(reader.GetOrdinal("id")),
                    EndpointIdentifier = reader.GetString(reader.GetOrdinal("endpoint_identifier")),
                    OriginIdentifier = reader.GetString(reader.GetOrdinal("origin_identifier")),
                    SortOrder = reader.GetInt32(reader.GetOrdinal("sort_order")),
                    Weight = reader.GetInt32(reader.GetOrdinal("weight")),
                    Priority = reader.GetInt32(reader.GetOrdinal("priority"))
                };
                if (!reader.IsDBNull(reader.GetOrdinal("canary_header")))
                    m.CanaryHeader = reader.GetString(reader.GetOrdinal("canary_header"));
                if (!reader.IsDBNull(reader.GetOrdinal("canary_value")))
                    m.CanaryValue = reader.GetString(reader.GetOrdinal("canary_value"));
                return (m as T)!;
            }

            if (type == typeof(EndpointRoute))
            {
                EndpointRoute r = new EndpointRoute
                {
                    Id = reader.GetInt32(reader.GetOrdinal("id")),
                    EndpointIdentifier = reader.GetString(reader.GetOrdinal("endpoint_identifier")),
                    HttpMethod = reader.GetString(reader.GetOrdinal("http_method")),
                    UrlPattern = reader.GetString(reader.GetOrdinal("url_pattern")),
                    RequiresAuthentication = reader.GetBoolean(reader.GetOrdinal("requires_authentication")),
                    SortOrder = reader.GetInt32(reader.GetOrdinal("sort_order"))
                };
                return (r as T)!;
            }

            if (type == typeof(UrlRewrite))
            {
                UrlRewrite w = new UrlRewrite
                {
                    Id = reader.GetInt32(reader.GetOrdinal("id")),
                    EndpointIdentifier = reader.GetString(reader.GetOrdinal("endpoint_identifier")),
                    HttpMethod = reader.GetString(reader.GetOrdinal("http_method")),
                    SourcePattern = reader.GetString(reader.GetOrdinal("source_pattern")),
                    TargetPattern = reader.GetString(reader.GetOrdinal("target_pattern")),
                    SortOrder = reader.GetInt32(reader.GetOrdinal("sort_order"))
                };
                return (w as T)!;
            }

            if (type == typeof(BlockedHeader))
            {
                BlockedHeader h = new BlockedHeader
                {
                    Id = reader.GetInt32(reader.GetOrdinal("id")),
                    HeaderName = reader.GetString(reader.GetOrdinal("header_name"))
                };
                return (h as T)!;
            }

            if (type == typeof(RequestHistory))
            {
                RequestHistory rh = new RequestHistory
                {
                    RequestId = Guid.Parse(reader.GetString(reader.GetOrdinal("request_id"))),
                    // request_id is the row's identity (there is no guid column); mirror it into GUID, as the SQLite
                    // driver does, so a record keeps one identity across reads.
                    GUID = Guid.Parse(reader.GetString(reader.GetOrdinal("request_id"))),
                    TimestampUtc = ReadUtc(reader, "timestamp_utc"),
                    HttpMethod = reader.GetString(reader.GetOrdinal("http_method")),
                    RequestPath = reader.GetString(reader.GetOrdinal("request_path")),
                    StatusCode = reader.GetInt32(reader.GetOrdinal("status_code")),
                    RequestBodySize = reader.GetInt64(reader.GetOrdinal("request_body_size")),
                    ResponseBodySize = reader.GetInt64(reader.GetOrdinal("response_body_size")),
                    DurationMs = reader.GetInt64(reader.GetOrdinal("duration_ms")),
                    WasAuthenticated = reader.GetBoolean(reader.GetOrdinal("was_authenticated")),
                    Success = reader.GetBoolean(reader.GetOrdinal("success"))
                };
                if (!reader.IsDBNull(reader.GetOrdinal("query_string")))
                    rh.QueryString = reader.GetString(reader.GetOrdinal("query_string"));
                if (!reader.IsDBNull(reader.GetOrdinal("endpoint_identifier")))
                    rh.EndpointIdentifier = reader.GetString(reader.GetOrdinal("endpoint_identifier"));
                if (!reader.IsDBNull(reader.GetOrdinal("origin_identifier")))
                    rh.OriginIdentifier = reader.GetString(reader.GetOrdinal("origin_identifier"));
                if (!reader.IsDBNull(reader.GetOrdinal("client_ip")))
                    rh.ClientIp = reader.GetString(reader.GetOrdinal("client_ip"));
                rh.ListenerId = ReadNullableString(reader, "listener_id");
                if (!reader.IsDBNull(reader.GetOrdinal("request_body")))
                    rh.RequestBody = reader.GetString(reader.GetOrdinal("request_body"));
                if (!reader.IsDBNull(reader.GetOrdinal("request_headers")))
                    rh.RequestHeaders = reader.GetString(reader.GetOrdinal("request_headers"));
                if (!reader.IsDBNull(reader.GetOrdinal("response_body")))
                    rh.ResponseBody = reader.GetString(reader.GetOrdinal("response_body"));
                if (!reader.IsDBNull(reader.GetOrdinal("response_headers")))
                    rh.ResponseHeaders = reader.GetString(reader.GetOrdinal("response_headers"));
                if (!reader.IsDBNull(reader.GetOrdinal("error_message")))
                    rh.ErrorMessage = reader.GetString(reader.GetOrdinal("error_message"));
                rh.Redactions = DeserializeRedactions(ReadNullableString(reader, "redactions"));
                return (rh as T)!;
            }

            if (type == typeof(ManagementHistoryRecord))
            {
                ManagementHistoryRecord mh = new ManagementHistoryRecord
                {
                    Id = reader.GetInt64(reader.GetOrdinal("id")),
                    GUID = Guid.Parse(reader.GetString(reader.GetOrdinal("guid"))),
                    TimestampUtc = ReadUtc(reader, "timestamp_utc"),
                    InstanceId = ReadNullableString(reader, "instance_id"),
                    HttpMethod = reader.GetString(reader.GetOrdinal("http_method")),
                    RouteTemplate = reader.GetString(reader.GetOrdinal("route_template")),
                    RequestPath = reader.GetString(reader.GetOrdinal("request_path")),
                    StatusCode = reader.GetInt32(reader.GetOrdinal("status_code")),
                    Success = reader.GetBoolean(reader.GetOrdinal("success")),
                    DurationMs = reader.GetDouble(reader.GetOrdinal("duration_ms")),
                    Principal = ReadNullableString(reader, "principal"),
                    AuthMethod = reader.GetString(reader.GetOrdinal("auth_method")),
                    ClientIp = ReadNullableString(reader, "client_ip"),
                    RequestBodySize = reader.GetInt64(reader.GetOrdinal("request_body_size")),
                    RequestBody = ReadNullableString(reader, "request_body")
                };
                return (mh as T)!;
            }

            if (type == typeof(TcpEndpointConfig))
            {
                TcpEndpointConfig t = new TcpEndpointConfig
                {
                    Identifier = reader.GetString(reader.GetOrdinal("identifier")),
                    Name = ReadNullableString(reader, "name"),
                    Listener = reader.GetString(reader.GetOrdinal("listener_id")),
                    LoadBalancing = ParseLoadBalancing(reader.GetString(reader.GetOrdinal("load_balancing_mode"))),
                    ConnectTimeoutMs = reader.GetInt32(reader.GetOrdinal("connect_timeout_ms")),
                    IdleTimeoutMs = reader.GetInt32(reader.GetOrdinal("idle_timeout_ms")),
                    MaxConnectionLifetimeMs = reader.GetInt64(reader.GetOrdinal("max_connection_lifetime_ms")),
                    DrainTimeoutMs = reader.GetInt32(reader.GetOrdinal("drain_timeout_ms")),
                    ProxyProtocol = ParseProxyProtocol(reader.GetString(reader.GetOrdinal("proxy_protocol"))),
                    Handler = ReadNullableString(reader, "handler"),
                    CreatedUtc = ReadUtc(reader, "created_utc")
                };
                t.IpFilter.Enabled = reader.GetBoolean(reader.GetOrdinal("ip_filter_enabled"));
                t.IpFilter.Mode = ParseIpFilterMode(reader.GetString(reader.GetOrdinal("ip_filter_mode")));
                int historyEnabled = reader.GetOrdinal("history_enabled");
                if (!reader.IsDBNull(historyEnabled))
                {
                    int sampleRate = reader.GetOrdinal("history_sample_rate");
                    int alwaysErrors = reader.GetOrdinal("history_always_record_errors");
                    t.History = new HistoryPolicy
                    {
                        Enabled = reader.GetBoolean(historyEnabled),
                        SampleRate = reader.IsDBNull(sampleRate) ? 1.0 : reader.GetDouble(sampleRate),
                        AlwaysRecordErrors = reader.IsDBNull(alwaysErrors) || reader.GetBoolean(alwaysErrors)
                    };
                }
                if (!reader.IsDBNull(reader.GetOrdinal("modified_utc")))
                    t.ModifiedUtc = ReadUtc(reader, "modified_utc");
                return (t as T)!;
            }

            if (type == typeof(TlsCertificateRecord))
            {
                TlsCertificateRecord tc = new TlsCertificateRecord
                {
                    Name = reader.GetString(reader.GetOrdinal("name")),
                    HostNames = System.Text.Json.JsonSerializer.Deserialize<List<string>>(reader.GetString(reader.GetOrdinal("host_names"))) ?? new List<string>(),
                    Issuer = Enum.TryParse(reader.GetString(reader.GetOrdinal("issuer")), true, out Switchboard.Core.Settings.CertificateIssuerEnum issuer) ? issuer : Switchboard.Core.Settings.CertificateIssuerEnum.Acme,
                    Source = Enum.TryParse(reader.GetString(reader.GetOrdinal("source")), true, out CertificateSourceEnum source) ? source : CertificateSourceEnum.Configured,
                    Thumbprint = reader.GetString(reader.GetOrdinal("thumbprint")),
                    SerialNumber = reader.GetString(reader.GetOrdinal("serial_number")),
                    NotBeforeUtc = ReadUtc(reader, "not_before_utc"),
                    NotAfterUtc = ReadUtc(reader, "not_after_utc"),
                    CreatedUtc = ReadUtc(reader, "created_utc"),
                    UpdatedUtc = ReadUtc(reader, "updated_utc"),
                    LastUsedUtc = reader.IsDBNull(reader.GetOrdinal("last_used_utc")) ? null : ReadUtc(reader, "last_used_utc"),
                    RenewAtUtc = reader.IsDBNull(reader.GetOrdinal("renew_at_utc")) ? null : ReadUtc(reader, "renew_at_utc"),
                    RenewalInfoCheckUtc = reader.IsDBNull(reader.GetOrdinal("renewal_info_check_utc")) ? null : ReadUtc(reader, "renewal_info_check_utc"),
                    LastAttemptUtc = reader.IsDBNull(reader.GetOrdinal("last_attempt_utc")) ? null : ReadUtc(reader, "last_attempt_utc"),
                    LastError = ReadNullableString(reader, "last_error"),
                    EncryptedPfx = reader.GetString(reader.GetOrdinal("value"))
                };
                return (tc as T)!;
            }

            if (type == typeof(AcmeRecord))
            {
                AcmeRecord ar = new AcmeRecord
                {
                    Id = reader.GetString(reader.GetOrdinal("id")),
                    Value = reader.GetString(reader.GetOrdinal("value")),
                    UpdatedUtc = ReadUtc(reader, "updated_utc")
                };
                return (ar as T)!;
            }

            if (type == typeof(TcpSessionRecord))
            {
                TcpSessionRecord ts = new TcpSessionRecord
                {
                    Id = reader.GetInt64(reader.GetOrdinal("id")),
                    ConnectionGUID = Guid.Parse(reader.GetString(reader.GetOrdinal("connection_guid"))),
                    InstanceId = ReadNullableString(reader, "instance_id"),
                    ListenerId = reader.GetString(reader.GetOrdinal("listener_id")),
                    TcpEndpointIdentifier = ReadNullableString(reader, "tcp_endpoint_identifier"),
                    OriginIdentifier = ReadNullableString(reader, "origin_identifier"),
                    ClientAddress = ReadNullableString(reader, "client_address"),
                    ClientPort = reader.GetInt32(reader.GetOrdinal("client_port")),
                    OriginAddress = ReadNullableString(reader, "origin_address"),
                    OriginPort = ReadNullableInt(reader, "origin_port"),
                    ConnectedUtc = ReadUtc(reader, "connected_utc"),
                    ClosedUtc = ReadUtc(reader, "closed_utc"),
                    ConnectLatencyMs = ReadNullableDouble(reader, "connect_latency_ms"),
                    DnsMs = ReadNullableDouble(reader, "dns_ms"),
                    TcpConnectMs = ReadNullableDouble(reader, "tcp_connect_ms"),
                    ProxyHeaderMs = ReadNullableDouble(reader, "proxy_header_ms"),
                    ConnectAttempts = reader.GetInt32(reader.GetOrdinal("connect_attempts")),
                    DurationMs = reader.GetDouble(reader.GetOrdinal("duration_ms")),
                    BytesFromClient = reader.GetInt64(reader.GetOrdinal("bytes_from_client")),
                    BytesToClient = reader.GetInt64(reader.GetOrdinal("bytes_to_client")),
                    CloseReason = ParseCloseReason(reader.GetString(reader.GetOrdinal("close_reason"))),
                    Outcome = ParseOutcome(reader.GetString(reader.GetOrdinal("outcome"))),
                    ProxyProtocol = reader.GetBoolean(reader.GetOrdinal("proxy_protocol")),
                    SniHostname = ReadNullableString(reader, "sni_hostname"),
                    PeerAddress = ReadNullableString(reader, "peer_address"),
                    ProxyProtocolReceived = reader.GetBoolean(reader.GetOrdinal("proxy_protocol_received"))
                };
                if (!reader.IsDBNull(reader.GetOrdinal("origin_connected_utc")))
                    ts.OriginConnectedUtc = ReadUtc(reader, "origin_connected_utc");
                return (ts as T)!;
            }

            if (type == typeof(SchemaVersion))
            {
                SchemaVersion sv = new SchemaVersion
                {
                    Version = reader.GetInt32(reader.GetOrdinal("version")),
                    AppliedUtc = ReadUtc(reader, "applied_utc")
                };
                if (!reader.IsDBNull(reader.GetOrdinal("description")))
                    sv.Description = reader.GetString(reader.GetOrdinal("description"));
                return (sv as T)!;
            }

            throw new NotSupportedException($"Type {type.Name} is not supported.");
        }

        private static string WithUtcSession(string connectionString)
        {
            // Every timestamp column is "timestamp without time zone" holding UTC. Npgsql sends a UTC DateTime as
            // timestamptz, and PostgreSQL converts it to the column type using the session time zone, so a server
            // whose TimeZone is not UTC would store (and filter on) local wall-clock times. Pin the session to UTC
            // unless the connection string chooses a time zone itself.
            NpgsqlConnectionStringBuilder builder = new NpgsqlConnectionStringBuilder(connectionString);
            if (String.IsNullOrEmpty(builder.Timezone)) builder.Timezone = "UTC";
            return builder.ConnectionString;
        }

        private static string? ReadNullableString(System.Data.Common.DbDataReader reader, string column)
        {
            int ordinal;
            try
            {
                ordinal = reader.GetOrdinal(column);
            }
            catch (IndexOutOfRangeException)
            {
                return null;
            }
            if (reader.IsDBNull(ordinal)) return null;
            return reader.GetString(ordinal);
        }

        private static int? ReadNullableInt(System.Data.Common.DbDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            if (reader.IsDBNull(ordinal)) return null;
            return reader.GetInt32(ordinal);
        }

        private static double? ReadNullableDouble(System.Data.Common.DbDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            if (reader.IsDBNull(ordinal)) return null;
            return reader.GetDouble(ordinal);
        }

        private static DateTime ReadUtc(System.Data.Common.DbDataReader reader, string column)
        {
            // Timestamp columns are "timestamp without time zone" holding UTC, which Npgsql reads back as
            // Unspecified. Mark them UTC so every provider returns the same kind (see WithUtcSession).
            return DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal(column)), DateTimeKind.Utc);
        }

        #endregion
    }
}
