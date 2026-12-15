#nullable enable

namespace Switchboard.Core.Database.Sqlite
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Data.Common;
    using System.IO;
    using System.Linq;
    using System.Linq.Expressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Data.Sqlite;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;

    /// <summary>
    /// SQLite database driver implementation.
    /// </summary>
    public class SqliteDatabaseDriver : DatabaseDriverBase
    {
        #region Public-Members

        /// <inheritdoc />
        public override bool IsOpen => _Connection?.State == ConnectionState.Open;

        /// <inheritdoc />
        public override DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.Sqlite;

        /// <summary>
        /// True when the data source is <see cref="Settings.DatabaseSettings.InMemoryFilename"/> (<c>:memory:</c>):
        /// the database lives in this process's memory, private to this driver, and is gone when the driver closes
        /// (7.1.0). Nothing is written to disk.
        /// </summary>
        public bool IsInMemory => _InMemoryName != null;

        #endregion

        #region Private-Members

        private SqliteConnection? _Connection = null;
        private readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private readonly string _DatabasePath;
        private readonly string? _InMemoryName = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate SQLite database driver. A data source of <c>:memory:</c> (as the path, or as the
        /// <c>Data Source</c> of a connection string) opens a private in-memory database: it gets a name of its own
        /// (<c>sb-</c> and a GUID) in shared-cache memory mode, so two drivers in one process never share one, and it
        /// lives while this driver's connection is open (the driver holds one connection from <see cref="OpenAsync"/>
        /// until it is closed or disposed).
        /// </summary>
        /// <param name="databasePathOrConnectionString">Path to the SQLite database file, or a connection string.</param>
        public SqliteDatabaseDriver(string databasePathOrConnectionString)
        {
            if (String.IsNullOrWhiteSpace(databasePathOrConnectionString))
                throw new ArgumentNullException(nameof(databasePathOrConnectionString));

            // Check if input is a connection string (contains "Data Source=")
            if (databasePathOrConnectionString.Contains("Data Source=", StringComparison.OrdinalIgnoreCase))
            {
                // Parse the Data Source value from the connection string
                string dataSourceValue = ExtractDataSource(databasePathOrConnectionString);
                _DatabasePath = dataSourceValue;

                // Use the provided connection string if it has other settings, otherwise build our own
                if (databasePathOrConnectionString.Contains(";"))
                {
                    ConnectionString = databasePathOrConnectionString;
                }
                else
                {
                    ConnectionString = $"Data Source={dataSourceValue};Cache=Shared";
                }
            }
            else
            {
                // Input is a plain file path
                _DatabasePath = databasePathOrConnectionString;
                ConnectionString = $"Data Source={databasePathOrConnectionString};Cache=Shared";
            }

            // E2.1: every shared-cache connection to ":memory:" in a process reaches the same database, so two daemons
            // would share one store. A unique name in memory mode keeps each driver's database its own; it is freed when
            // the last connection to it (this driver's) closes.
            if (Settings.DatabaseSettings.IsInMemoryDataSource(_DatabasePath))
            {
                _InMemoryName = "sb-" + Guid.NewGuid().ToString("N");
                SqliteConnectionStringBuilder builder = new SqliteConnectionStringBuilder(ConnectionString)
                {
                    DataSource = _InMemoryName,
                    Mode = SqliteOpenMode.Memory,
                    Cache = SqliteCacheMode.Shared
                };
                ConnectionString = builder.ToString();
                _DatabasePath = _InMemoryName;
            }
        }

        /// <summary>
        /// Extracts the Data Source value from a SQLite connection string.
        /// </summary>
        /// <param name="connectionString">Connection string.</param>
        /// <returns>Data Source value.</returns>
        private static string ExtractDataSource(string connectionString)
        {
            // Split by semicolon and find the Data Source part
            string[] parts = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                string trimmed = part.Trim();
                if (trimmed.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase))
                {
                    return trimmed.Substring("Data Source=".Length).Trim();
                }
            }
            throw new ArgumentException("Connection string does not contain a Data Source value.", nameof(connectionString));
        }

        /// <summary>
        /// Create the directory that holds the database file, so a configured path in a folder that does not exist
        /// yet opens instead of failing with SQLite error 14. In-memory and URI data sources are left alone.
        /// </summary>
        /// <param name="databasePath">Data Source value.</param>
        private static void CreateDatabaseDirectory(string? databasePath)
        {
            if (String.IsNullOrWhiteSpace(databasePath)) return;
            if (databasePath.Equals(":memory:", StringComparison.OrdinalIgnoreCase)) return;
            if (databasePath.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return;
            string? directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
            if (!String.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override async Task OpenAsync(CancellationToken token = default)
        {
            ThrowIfDisposed();

            if (IsOpen) return;

            if (_InMemoryName == null) CreateDatabaseDirectory(_DatabasePath);
            _Connection = new SqliteConnection(ConnectionString);
            await _Connection.OpenAsync(token).ConfigureAwait(false);

            // Enable WAL mode for better concurrency
            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = "PRAGMA journal_mode=WAL;";
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            // SQLite enforces foreign keys, including the schema's ON DELETE CASCADE, only when this
            // pragma is on, and it is off by default on every new connection. The driver runs every
            // statement on this one connection (serialized by _Gate), so enabling it here covers all of them.
            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = "PRAGMA foreign_keys = ON;";
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            await InitializeSchemaAsync(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public override async Task CloseAsync(CancellationToken token = default)
        {
            // Wait for any command in progress so the connection is not closed underneath it.
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Connection != null)
                {
                    if (_Connection.State == ConnectionState.Open)
                    {
                        await _Connection.CloseAsync().ConfigureAwait(false);
                    }
                    await _Connection.DisposeAsync().ConfigureAwait(false);
                    _Connection = null;
                }
            }
            finally
            {
                _Gate.Release();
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
                    applied_utc TEXT NOT NULL,
                    description TEXT
                );

                -- User master
                CREATE TABLE IF NOT EXISTS user_master (
                    guid TEXT PRIMARY KEY,
                    username TEXT NOT NULL UNIQUE,
                    email TEXT,
                    first_name TEXT,
                    last_name TEXT,
                    active INTEGER NOT NULL DEFAULT 1,
                    is_admin INTEGER NOT NULL DEFAULT 0,
                    created_utc TEXT NOT NULL,
                    modified_utc TEXT,
                    last_login_utc TEXT,
                    password_hash TEXT,
                    must_change_password INTEGER NOT NULL DEFAULT 0,
                    password_changed_utc TEXT
                );

                -- Credentials (bearer tokens)
                CREATE TABLE IF NOT EXISTS credentials (
                    guid TEXT PRIMARY KEY,
                    user_guid TEXT NOT NULL,
                    name TEXT,
                    description TEXT,
                    bearer_token_hash TEXT NOT NULL,
                    active INTEGER NOT NULL DEFAULT 1,
                    is_read_only INTEGER NOT NULL DEFAULT 0,
                    created_utc TEXT NOT NULL,
                    expires_utc TEXT,
                    last_used_utc TEXT,
                    bearer_token_encrypted TEXT,
                    FOREIGN KEY (user_guid) REFERENCES user_master(guid) ON DELETE CASCADE
                );

                -- Origin servers
                CREATE TABLE IF NOT EXISTS origin_servers (
                    identifier TEXT PRIMARY KEY,
                    name TEXT,
                    hostname TEXT NOT NULL,
                    port INTEGER NOT NULL,
                    ssl INTEGER NOT NULL DEFAULT 0,
                    health_check_interval_ms INTEGER NOT NULL DEFAULT 5000,
                    health_check_method TEXT NOT NULL DEFAULT 'GET',
                    health_check_url TEXT NOT NULL DEFAULT '/',
                    unhealthy_threshold INTEGER NOT NULL DEFAULT 2,
                    healthy_threshold INTEGER NOT NULL DEFAULT 2,
                    max_parallel_requests INTEGER NOT NULL DEFAULT 10,
                    rate_limit_requests_threshold INTEGER NOT NULL DEFAULT 30,
                    log_request INTEGER NOT NULL DEFAULT 0,
                    log_request_body INTEGER NOT NULL DEFAULT 0,
                    log_response INTEGER NOT NULL DEFAULT 0,
                    log_response_body INTEGER NOT NULL DEFAULT 0,
                    capture_request_body INTEGER NOT NULL DEFAULT 0,
                    capture_response_body INTEGER NOT NULL DEFAULT 0,
                    capture_request_headers INTEGER NOT NULL DEFAULT 1,
                    capture_response_headers INTEGER NOT NULL DEFAULT 1,
                    max_capture_request_body_size INTEGER NOT NULL DEFAULT 65536,
                    max_capture_response_body_size INTEGER NOT NULL DEFAULT 65536,
                    slow_start_ms INTEGER NOT NULL DEFAULT 0,
                    max_failures INTEGER NOT NULL DEFAULT 5,
                    ejection_duration_ms INTEGER NOT NULL DEFAULT 30000,
                    max_ejection_duration_ms INTEGER NOT NULL DEFAULT 300000,
                    ejection_backoff_window_ms INTEGER NOT NULL DEFAULT 60000,
                    type TEXT NOT NULL DEFAULT 'Http',
                    health_from TEXT,
                    draining INTEGER NOT NULL DEFAULT 0,
                    drain_started_utc TEXT,
                    drain_deadline_ms INTEGER,
                    drain_close_websockets INTEGER,
                    drain_websocket_close_code INTEGER,
                    settings_file INTEGER NOT NULL DEFAULT 0,
                    created_utc TEXT NOT NULL,
                    modified_utc TEXT
                );

                -- Origin telemetry labels (v7.0.0), at most 4 per origin
                CREATE TABLE IF NOT EXISTS origin_labels (
                    origin_identifier TEXT NOT NULL,
                    label_key TEXT NOT NULL,
                    label_value TEXT NOT NULL,
                    PRIMARY KEY (origin_identifier, label_key),
                    FOREIGN KEY (origin_identifier) REFERENCES origin_servers(identifier) ON DELETE CASCADE
                );

                -- API endpoints
                CREATE TABLE IF NOT EXISTS api_endpoints (
                    identifier TEXT PRIMARY KEY,
                    name TEXT,
                    timeout_ms INTEGER NOT NULL DEFAULT 60000,
                    load_balancing_mode TEXT NOT NULL DEFAULT 'RoundRobin',
                    block_http10 INTEGER NOT NULL DEFAULT 0,
                    preserve_host INTEGER NOT NULL DEFAULT 0,
                    preserve_path_dot_segments INTEGER NOT NULL DEFAULT 0,
                    max_request_body_size INTEGER NOT NULL DEFAULT 536870912,
                    log_request_full INTEGER NOT NULL DEFAULT 0,
                    log_request_body INTEGER NOT NULL DEFAULT 0,
                    log_response_body INTEGER NOT NULL DEFAULT 0,
                    include_auth_context_header INTEGER NOT NULL DEFAULT 1,
                    auth_context_header TEXT DEFAULT 'x-sb-auth-context',
                    use_global_blocked_headers INTEGER NOT NULL DEFAULT 1,
                    capture_request_body INTEGER NOT NULL DEFAULT 0,
                    capture_response_body INTEGER NOT NULL DEFAULT 0,
                    capture_request_headers INTEGER NOT NULL DEFAULT 1,
                    capture_response_headers INTEGER NOT NULL DEFAULT 1,
                    max_capture_request_body_size INTEGER NOT NULL DEFAULT 65536,
                    max_capture_response_body_size INTEGER NOT NULL DEFAULT 65536,
                    sticky_session_enabled INTEGER NOT NULL DEFAULT 0,
                    sticky_session_header TEXT,
                    max_retries INTEGER NOT NULL DEFAULT 0,
                    retry_on_5xx INTEGER NOT NULL DEFAULT 1,
                    listeners TEXT,
                    settings_file INTEGER NOT NULL DEFAULT 0,
                    created_utc TEXT NOT NULL,
                    modified_utc TEXT
                );

                -- Endpoint-origin mappings
                CREATE TABLE IF NOT EXISTS endpoint_origin_mappings (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    endpoint_identifier TEXT NOT NULL,
                    origin_identifier TEXT NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    weight INTEGER NOT NULL DEFAULT 100,
                    priority INTEGER NOT NULL DEFAULT 0,
                    canary_header TEXT,
                    canary_value TEXT,
                    FOREIGN KEY (endpoint_identifier) REFERENCES api_endpoints(identifier) ON DELETE CASCADE,
                    FOREIGN KEY (origin_identifier) REFERENCES origin_servers(identifier) ON DELETE CASCADE,
                    UNIQUE (endpoint_identifier, origin_identifier)
                );

                -- Endpoint routes
                CREATE TABLE IF NOT EXISTS endpoint_routes (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    endpoint_identifier TEXT NOT NULL,
                    http_method TEXT NOT NULL,
                    url_pattern TEXT NOT NULL,
                    requires_authentication INTEGER NOT NULL DEFAULT 0,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    FOREIGN KEY (endpoint_identifier) REFERENCES api_endpoints(identifier) ON DELETE CASCADE
                );

                -- URL rewrite rules
                CREATE TABLE IF NOT EXISTS url_rewrites (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    endpoint_identifier TEXT NOT NULL,
                    http_method TEXT NOT NULL,
                    source_pattern TEXT NOT NULL,
                    target_pattern TEXT NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    FOREIGN KEY (endpoint_identifier) REFERENCES api_endpoints(identifier) ON DELETE CASCADE
                );

                -- Blocked headers
                CREATE TABLE IF NOT EXISTS blocked_headers (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    header_name TEXT NOT NULL UNIQUE,
                    settings_file INTEGER NOT NULL DEFAULT 0
                );

                -- ACME account, certificate, and pending challenges (values are JSON; secrets inside are encrypted)
                CREATE TABLE IF NOT EXISTS acme_records (
                    id TEXT PRIMARY KEY,
                    value TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );

                -- Per-name TLS certificates (7.4.0): one row per host name, wildcard, or IP; value is the encrypted PKCS#12
                CREATE TABLE IF NOT EXISTS tls_certificates (
                    name TEXT PRIMARY KEY,
                    host_names TEXT NOT NULL,
                    issuer TEXT NOT NULL,
                    source TEXT NOT NULL,
                    thumbprint TEXT NOT NULL,
                    serial_number TEXT NOT NULL,
                    not_before_utc TEXT NOT NULL,
                    not_after_utc TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
                    updated_utc TEXT NOT NULL,
                    last_used_utc TEXT,
                    renew_at_utc TEXT,
                    renewal_info_check_utc TEXT,
                    last_attempt_utc TEXT,
                    last_error TEXT,
                    value TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_tls_certificates_created ON tls_certificates(created_utc);

                -- TCP endpoints (v7.0.0): one per TCP listener
                CREATE TABLE IF NOT EXISTS tcp_endpoints (
                    identifier TEXT PRIMARY KEY,
                    name TEXT,
                    listener_id TEXT NOT NULL,
                    load_balancing_mode TEXT NOT NULL DEFAULT 'RoundRobin',
                    connect_timeout_ms INTEGER NOT NULL DEFAULT 5000,
                    idle_timeout_ms INTEGER NOT NULL DEFAULT 0,
                    max_connection_lifetime_ms INTEGER NOT NULL DEFAULT 0,
                    drain_timeout_ms INTEGER NOT NULL DEFAULT 30000,
                    ip_filter_enabled INTEGER NOT NULL DEFAULT 0,
                    ip_filter_mode TEXT NOT NULL DEFAULT 'Allow',
                    proxy_protocol TEXT NOT NULL DEFAULT 'None',
                    history_enabled INTEGER,
                    history_sample_rate REAL,
                    history_always_record_errors INTEGER,
                    handler TEXT,
                    settings_file INTEGER NOT NULL DEFAULT 0,
                    created_utc TEXT NOT NULL,
                    modified_utc TEXT
                );

                -- TCP endpoint origins (v7.0.0), in order, at most 64 per endpoint
                CREATE TABLE IF NOT EXISTS tcp_endpoint_origins (
                    endpoint_identifier TEXT NOT NULL,
                    origin_identifier TEXT NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (endpoint_identifier, origin_identifier),
                    FOREIGN KEY (endpoint_identifier) REFERENCES tcp_endpoints(identifier) ON DELETE CASCADE
                );

                -- TCP endpoint IP filter entries (v7.0.0), in order, at most 256 per endpoint
                CREATE TABLE IF NOT EXISTS tcp_endpoint_cidrs (
                    endpoint_identifier TEXT NOT NULL,
                    sort_order INTEGER NOT NULL,
                    cidr TEXT NOT NULL,
                    PRIMARY KEY (endpoint_identifier, sort_order),
                    FOREIGN KEY (endpoint_identifier) REFERENCES tcp_endpoints(identifier) ON DELETE CASCADE
                );

                -- Request history
                CREATE TABLE IF NOT EXISTS request_history (
                    request_id TEXT PRIMARY KEY,
                    timestamp_utc TEXT NOT NULL,
                    http_method TEXT NOT NULL,
                    request_path TEXT NOT NULL,
                    query_string TEXT,
                    endpoint_identifier TEXT,
                    origin_identifier TEXT,
                    client_ip TEXT,
                    request_body_size INTEGER NOT NULL DEFAULT 0,
                    request_body TEXT,
                    request_headers TEXT,
                    status_code INTEGER NOT NULL,
                    response_body_size INTEGER NOT NULL DEFAULT 0,
                    response_body TEXT,
                    response_headers TEXT,
                    duration_ms INTEGER NOT NULL,
                    was_authenticated INTEGER NOT NULL DEFAULT 0,
                    error_message TEXT,
                    success INTEGER NOT NULL DEFAULT 0,
                    listener_id TEXT,
                    redactions TEXT
                );

                -- Request history tags (v7.1.0), at most 8 per record, set by the decision hook; deleted with the record
                CREATE TABLE IF NOT EXISTS request_history_tags (
                    request_id TEXT NOT NULL,
                    tag_key TEXT NOT NULL,
                    tag_value TEXT NOT NULL,
                    PRIMARY KEY (request_id, tag_key),
                    FOREIGN KEY (request_id) REFERENCES request_history(request_id) ON DELETE CASCADE
                );

                -- TCP session history (v7, F11): one row per connection accepted on a TCP listener, written at close
                CREATE TABLE IF NOT EXISTS tcp_session_history (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    connection_guid TEXT NOT NULL,
                    instance_id TEXT,
                    listener_id TEXT NOT NULL,
                    tcp_endpoint_identifier TEXT,
                    origin_identifier TEXT,
                    client_address TEXT,
                    client_port INTEGER NOT NULL DEFAULT 0,
                    origin_address TEXT,
                    origin_port INTEGER,
                    connected_utc TEXT NOT NULL,
                    origin_connected_utc TEXT,
                    closed_utc TEXT NOT NULL,
                    connect_latency_ms REAL,
                    dns_ms REAL,
                    tcp_connect_ms REAL,
                    proxy_header_ms REAL,
                    connect_attempts INTEGER NOT NULL DEFAULT 0,
                    duration_ms REAL NOT NULL DEFAULT 0,
                    bytes_from_client INTEGER NOT NULL DEFAULT 0,
                    bytes_to_client INTEGER NOT NULL DEFAULT 0,
                    close_reason TEXT NOT NULL,
                    outcome TEXT NOT NULL,
                    proxy_protocol INTEGER NOT NULL DEFAULT 0,
                    sni_hostname TEXT,
                    peer_address TEXT,
                    proxy_protocol_received INTEGER NOT NULL DEFAULT 0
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

                -- Insert initial schema version if not exists
                INSERT OR IGNORE INTO schema_version (version, applied_utc, description)
                VALUES (1, datetime('now'), 'Initial schema');
            ";

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            // Schema migration: Add is_read_only column if not exists
            await ExecuteMigrationIfNeededAsync(
                "SELECT COUNT(*) FROM pragma_table_info('credentials') WHERE name='is_read_only'",
                "ALTER TABLE credentials ADD COLUMN is_read_only INTEGER NOT NULL DEFAULT 0",
                token).ConfigureAwait(false);

            // Schema migrations (v5.0.0): intelligent routing / load-balancing columns. Each ALTER runs
            // only when the column is absent, so existing databases are upgraded on startup.
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='slow_start_ms'", "ALTER TABLE origin_servers ADD COLUMN slow_start_ms INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='max_failures'", "ALTER TABLE origin_servers ADD COLUMN max_failures INTEGER NOT NULL DEFAULT 5", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='ejection_duration_ms'", "ALTER TABLE origin_servers ADD COLUMN ejection_duration_ms INTEGER NOT NULL DEFAULT 30000", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('api_endpoints') WHERE name='sticky_session_enabled'", "ALTER TABLE api_endpoints ADD COLUMN sticky_session_enabled INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('api_endpoints') WHERE name='sticky_session_header'", "ALTER TABLE api_endpoints ADD COLUMN sticky_session_header TEXT", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('api_endpoints') WHERE name='max_retries'", "ALTER TABLE api_endpoints ADD COLUMN max_retries INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('api_endpoints') WHERE name='retry_on_5xx'", "ALTER TABLE api_endpoints ADD COLUMN retry_on_5xx INTEGER NOT NULL DEFAULT 1", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('api_endpoints') WHERE name='policies_json'", "ALTER TABLE api_endpoints ADD COLUMN policies_json TEXT", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='policies_json'", "ALTER TABLE origin_servers ADD COLUMN policies_json TEXT", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('credentials') WHERE name='api_key_endpoints'", "ALTER TABLE credentials ADD COLUMN api_key_endpoints TEXT", token).ConfigureAwait(false);
            // v7.0.0: the HTTP listeners an endpoint serves (JSON list; NULL or empty serves every listener).
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('api_endpoints') WHERE name='listeners'", "ALTER TABLE api_endpoints ADD COLUMN listeners TEXT", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('endpoint_origin_mappings') WHERE name='weight'", "ALTER TABLE endpoint_origin_mappings ADD COLUMN weight INTEGER NOT NULL DEFAULT 100", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('endpoint_origin_mappings') WHERE name='priority'", "ALTER TABLE endpoint_origin_mappings ADD COLUMN priority INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('endpoint_origin_mappings') WHERE name='canary_header'", "ALTER TABLE endpoint_origin_mappings ADD COLUMN canary_header TEXT", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('endpoint_origin_mappings') WHERE name='canary_value'", "ALTER TABLE endpoint_origin_mappings ADD COLUMN canary_value TEXT", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('url_rewrites') WHERE name='sort_order'", "ALTER TABLE url_rewrites ADD COLUMN sort_order INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('credentials') WHERE name='bearer_token_encrypted'", "ALTER TABLE credentials ADD COLUMN bearer_token_encrypted TEXT", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('user_master') WHERE name='password_hash'", "ALTER TABLE user_master ADD COLUMN password_hash TEXT", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('user_master') WHERE name='must_change_password'", "ALTER TABLE user_master ADD COLUMN must_change_password INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('user_master') WHERE name='password_changed_utc'", "ALTER TABLE user_master ADD COLUMN password_changed_utc TEXT", token).ConfigureAwait(false);

            // Schema migration (v7.0.0, H1): endpoint PreserveHost.
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('api_endpoints') WHERE name='preserve_host'", "ALTER TABLE api_endpoints ADD COLUMN preserve_host INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            // Schema migrations (v7.0.0): origin Type and HealthFrom. The origin_labels table is created above.
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='type'", "ALTER TABLE origin_servers ADD COLUMN type TEXT NOT NULL DEFAULT 'Http'", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='health_from'", "ALTER TABLE origin_servers ADD COLUMN health_from TEXT", token).ConfigureAwait(false);
            // Schema migrations (v7.0.0, O3): origin drain state.
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='draining'", "ALTER TABLE origin_servers ADD COLUMN draining INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='drain_started_utc'", "ALTER TABLE origin_servers ADD COLUMN drain_started_utc TEXT", token).ConfigureAwait(false);
            // Schema migrations (v7.2.0, SB-7): the options a drain was started with (all NULL for a drain without them).
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='drain_deadline_ms'", "ALTER TABLE origin_servers ADD COLUMN drain_deadline_ms INTEGER", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='drain_close_websockets'", "ALTER TABLE origin_servers ADD COLUMN drain_close_websockets INTEGER", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='drain_websocket_close_code'", "ALTER TABLE origin_servers ADD COLUMN drain_websocket_close_code INTEGER", token).ConfigureAwait(false);
            // Schema migrations (v7.0.0, K1): passive ejection backoff cap and window.
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='max_ejection_duration_ms'", "ALTER TABLE origin_servers ADD COLUMN max_ejection_duration_ms INTEGER NOT NULL DEFAULT 300000", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='ejection_backoff_window_ms'", "ALTER TABLE origin_servers ADD COLUMN ejection_backoff_window_ms INTEGER NOT NULL DEFAULT 60000", token).ConfigureAwait(false);
            // Schema migration (v7.0.0, L4.4): the HTTP listener that received a request (NULL for older rows). The index
            // behind the history listener filter is created with the other history indexes below, after the column exists.
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('request_history') WHERE name='listener_id'", "ALTER TABLE request_history ADD COLUMN listener_id TEXT", token).ConfigureAwait(false);
            // Schema migration (v7.4.0): the values redaction rules changed (JSON list of marks; NULL when none).
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('request_history') WHERE name='redactions'", "ALTER TABLE request_history ADD COLUMN redactions TEXT", token).ConfigureAwait(false);
            // Schema migrations (v7.0.0, H2.4): the TCP endpoint's connection log policy (all NULL when it inherits).
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('tcp_endpoints') WHERE name='history_enabled'", "ALTER TABLE tcp_endpoints ADD COLUMN history_enabled INTEGER", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('tcp_endpoints') WHERE name='history_sample_rate'", "ALTER TABLE tcp_endpoints ADD COLUMN history_sample_rate REAL", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('tcp_endpoints') WHERE name='history_always_record_errors'", "ALTER TABLE tcp_endpoints ADD COLUMN history_always_record_errors INTEGER", token).ConfigureAwait(false);
            // Schema migrations (v7.0.0): which rows the settings file defines (SettingsImportService, MarkSettingsFileRowsAsync).
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name='settings_file'", "ALTER TABLE origin_servers ADD COLUMN settings_file INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('api_endpoints') WHERE name='settings_file'", "ALTER TABLE api_endpoints ADD COLUMN settings_file INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('tcp_endpoints') WHERE name='settings_file'", "ALTER TABLE tcp_endpoints ADD COLUMN settings_file INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('blocked_headers') WHERE name='settings_file'", "ALTER TABLE blocked_headers ADD COLUMN settings_file INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            // Schema migrations (v7.1.0, E9): the load balancer's address and whether an inbound PROXY header was read
            // (NULL and 0 for older rows).
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('tcp_session_history') WHERE name='peer_address'", "ALTER TABLE tcp_session_history ADD COLUMN peer_address TEXT", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('tcp_session_history') WHERE name='proxy_protocol_received'", "ALTER TABLE tcp_session_history ADD COLUMN proxy_protocol_received INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            // Schema migration (v7.1.0, E8): the key of the TCP endpoint's session handler (NULL relays bytes).
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('tcp_endpoints') WHERE name='handler'", "ALTER TABLE tcp_endpoints ADD COLUMN handler TEXT", token).ConfigureAwait(false);
            // Schema migration (v7.2.0, SB-6): endpoint PreservePathDotSegments.
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('api_endpoints') WHERE name='preserve_path_dot_segments'", "ALTER TABLE api_endpoints ADD COLUMN preserve_path_dot_segments INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            // Schema migrations (v7.0.0, F10): management API history. The indexes behind its time window, user, and route
            // filters are created with the other history indexes below.
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='management_history'", ManagementHistoryTableSql, token).ConfigureAwait(false);

            await InitializeAnalyticsSchemaAsync(token).ConfigureAwait(false);

            // Schema migrations (v7.0.0, query performance): composite indexes matching the history, TCP session,
            // management history, and slow request filters and orderings (QueryIndexes), replacing the single-column
            // indexes on the same filters. Every statement is idempotent; on a large database the first start builds them
            // (docs/V6_TO_V7_MIGRATION.md has measured times).
            await ApplyQueryIndexesAsync(token).ConfigureAwait(false);

            // Before foreign keys were enabled, deleting an endpoint, origin, or user left its child rows
            // behind. Remove them now; this is idempotent and removes nothing on a consistent database.
            Dictionary<string, int> removed = await RemoveOrphanRowsAsync(token).ConfigureAwait(false);
            foreach (KeyValuePair<string, int> kvp in removed)
            {
                if (kvp.Value > 0) RecordOrphanRowsRemoved(kvp.Key, kvp.Value);
            }
        }

        /// <summary>
        /// Delete child rows whose parent no longer exists: routes, URL rewrites, and endpoint-origin
        /// mappings without their endpoint (or, for mappings, their origin), and credentials without
        /// their user. Such rows could be left behind by versions that did not enable SQLite foreign
        /// keys. Idempotent. Runs automatically from <see cref="InitializeSchemaAsync"/>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows removed, keyed by table name (every checked table is present, possibly with 0).</returns>
        public async Task<Dictionary<string, int>> RemoveOrphanRowsAsync(CancellationToken token = default)
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();

            Dictionary<string, int> removed = new Dictionary<string, int>(StringComparer.Ordinal);
            removed["endpoint_routes"] = await ExecuteDeleteAsync(
                "DELETE FROM endpoint_routes WHERE NOT EXISTS (SELECT 1 FROM api_endpoints p WHERE p.identifier = endpoint_routes.endpoint_identifier)",
                token).ConfigureAwait(false);
            removed["url_rewrites"] = await ExecuteDeleteAsync(
                "DELETE FROM url_rewrites WHERE NOT EXISTS (SELECT 1 FROM api_endpoints p WHERE p.identifier = url_rewrites.endpoint_identifier)",
                token).ConfigureAwait(false);
            removed["endpoint_origin_mappings"] = await ExecuteDeleteAsync(
                "DELETE FROM endpoint_origin_mappings WHERE "
                + "NOT EXISTS (SELECT 1 FROM api_endpoints p WHERE p.identifier = endpoint_origin_mappings.endpoint_identifier) "
                + "OR NOT EXISTS (SELECT 1 FROM origin_servers o WHERE o.identifier = endpoint_origin_mappings.origin_identifier)",
                token).ConfigureAwait(false);
            removed["origin_labels"] = await ExecuteDeleteAsync(
                "DELETE FROM origin_labels WHERE NOT EXISTS (SELECT 1 FROM origin_servers o WHERE o.identifier = origin_labels.origin_identifier)",
                token).ConfigureAwait(false);
            removed["tcp_endpoint_origins"] = await ExecuteDeleteAsync(
                "DELETE FROM tcp_endpoint_origins WHERE NOT EXISTS (SELECT 1 FROM tcp_endpoints t WHERE t.identifier = tcp_endpoint_origins.endpoint_identifier)",
                token).ConfigureAwait(false);
            removed["tcp_endpoint_cidrs"] = await ExecuteDeleteAsync(
                "DELETE FROM tcp_endpoint_cidrs WHERE NOT EXISTS (SELECT 1 FROM tcp_endpoints t WHERE t.identifier = tcp_endpoint_cidrs.endpoint_identifier)",
                token).ConfigureAwait(false);
            removed["request_history_tags"] = await ExecuteDeleteAsync(
                "DELETE FROM request_history_tags WHERE NOT EXISTS (SELECT 1 FROM request_history h WHERE h.request_id = request_history_tags.request_id)",
                token).ConfigureAwait(false);
            removed["credentials"] = await ExecuteDeleteAsync(
                "DELETE FROM credentials WHERE NOT EXISTS (SELECT 1 FROM user_master u WHERE u.guid = credentials.user_guid)",
                token).ConfigureAwait(false);
            return removed;
        }

        private async Task ApplyQueryIndexesAsync(CancellationToken token)
        {
            List<string> statements = new List<string>(QueryIndexes.History);
            statements.AddRange(QueryIndexes.SlowRequests);
            foreach (string name in QueryIndexes.Superseded) statements.Add("DROP INDEX IF EXISTS " + name);
            foreach (string statement in statements)
            {
                using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
                {
                    cmd.CommandText = statement;
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        private async Task<int> ExecuteDeleteAsync(string sql, CancellationToken token)
        {
            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        // Analytics tables (v7.0.0, F2 and F7). New tables only, so CREATE ... IF NOT EXISTS is the guard.
        private async Task InitializeAnalyticsSchemaAsync(CancellationToken token)
        {
            string sql = @"
                -- Analytics (v7.0.0, F2): one row per tier, bucket, instance, and series. Histograms use the layout of AnalyticsHistogramCodec.
                CREATE TABLE IF NOT EXISTS analytics_rollups (
                    bucket_minutes INTEGER NOT NULL,
                    bucket_start_utc TEXT NOT NULL,
                    instance_id TEXT NOT NULL,
                    listener_id TEXT NOT NULL,
                    protocol TEXT NOT NULL,
                    client_http_version TEXT,
                    endpoint_identifier TEXT,
                    tcp_endpoint_identifier TEXT,
                    origin_identifier TEXT,
                    origin_protocol TEXT,
                    status_class TEXT NOT NULL,
                    status_code INTEGER,
                    source TEXT,
                    close_reason TEXT,
                    request_count INTEGER NOT NULL,
                    bytes_in INTEGER NOT NULL,
                    bytes_out INTEGER NOT NULL,
                    total_histogram BLOB NOT NULL,
                    ttfb_histogram BLOB NOT NULL,
                    origin_histogram BLOB NOT NULL,
                    overhead_histogram BLOB NOT NULL,
                    request_size_histogram BLOB NOT NULL,
                    response_size_histogram BLOB NOT NULL,
                    peak_concurrent INTEGER NOT NULL DEFAULT 0
                );

                -- Analytics connection setup histograms (v7.0.0, F1.6), by setup kind and the kind's dimensions
                CREATE TABLE IF NOT EXISTS analytics_setup_rollups (
                    bucket_minutes INTEGER NOT NULL,
                    bucket_start_utc TEXT NOT NULL,
                    instance_id TEXT NOT NULL,
                    kind TEXT NOT NULL,
                    listener_id TEXT,
                    tcp_endpoint_identifier TEXT,
                    origin_identifier TEXT,
                    protocol TEXT,
                    tls_version TEXT,
                    cipher_suite TEXT,
                    setup_count INTEGER NOT NULL,
                    unmeasured_count INTEGER NOT NULL,
                    histogram BLOB NOT NULL
                );

                -- Analytics named counters (v7.0.0)
                CREATE TABLE IF NOT EXISTS analytics_counters (
                    bucket_minutes INTEGER NOT NULL,
                    bucket_start_utc TEXT NOT NULL,
                    instance_id TEXT NOT NULL,
                    name TEXT NOT NULL,
                    listener_id TEXT,
                    endpoint_identifier TEXT,
                    tcp_endpoint_identifier TEXT,
                    origin_identifier TEXT,
                    counter_value INTEGER NOT NULL
                );

                -- Analytics dimension counts (v7.0.0): values outside the series key, such as the gRPC status
                CREATE TABLE IF NOT EXISTS analytics_dimension_counts (
                    bucket_minutes INTEGER NOT NULL,
                    bucket_start_utc TEXT NOT NULL,
                    instance_id TEXT NOT NULL,
                    kind TEXT NOT NULL,
                    listener_id TEXT,
                    endpoint_identifier TEXT,
                    tcp_endpoint_identifier TEXT,
                    origin_identifier TEXT,
                    dimension_value TEXT NOT NULL,
                    request_count INTEGER NOT NULL,
                    success_count INTEGER NOT NULL DEFAULT 0,
                    client_error_count INTEGER NOT NULL DEFAULT 0,
                    server_error_count INTEGER NOT NULL DEFAULT 0
                );

                -- Analytics instances (v7.0.0, F7): last flush of each instance writing to this database
                CREATE TABLE IF NOT EXISTS analytics_instances (
                    instance_id TEXT PRIMARY KEY,
                    last_flush_utc TEXT NOT NULL,
                    version TEXT,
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
                    bucket_start_utc TEXT NOT NULL,
                    instance_id TEXT NOT NULL,
                    gauge TEXT NOT NULL,
                    listener_id TEXT,
                    protocol TEXT,
                    endpoint_identifier TEXT,
                    origin_identifier TEXT,
                    certificate TEXT,
                    last_value REAL NOT NULL,
                    min_value REAL NOT NULL,
                    max_value REAL NOT NULL,
                    sum_value REAL NOT NULL,
                    sample_count INTEGER NOT NULL
                );

                -- Analytics slow requests (v7.0.0, F8)
                CREATE TABLE IF NOT EXISTS analytics_slow_requests (
                    id TEXT PRIMARY KEY,
                    instance_id TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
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
                    ttfb_ms REAL,
                    origin_ms REAL,
                    total_ms REAL,
                    bytes_in INTEGER NOT NULL,
                    bytes_out INTEGER NOT NULL,
                    client_ip TEXT,
                    request_id TEXT,
                    connection_guid TEXT
                );

                CREATE INDEX IF NOT EXISTS idx_analytics_samples_bucket ON analytics_samples(bucket_minutes, bucket_start_utc, gauge);
            ";

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            // Analytics rollups made before peak concurrency was stored (v7.0.0 development databases).
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('analytics_rollups') WHERE name='peak_concurrent'", "ALTER TABLE analytics_rollups ADD COLUMN peak_concurrent INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);

            // Dimension counts made before status was kept per value (v7.0.0 development databases): 0 in every class.
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('analytics_dimension_counts') WHERE name='success_count'", "ALTER TABLE analytics_dimension_counts ADD COLUMN success_count INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('analytics_dimension_counts') WHERE name='client_error_count'", "ALTER TABLE analytics_dimension_counts ADD COLUMN client_error_count INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
            await ExecuteMigrationIfNeededAsync("SELECT COUNT(*) FROM pragma_table_info('analytics_dimension_counts') WHERE name='server_error_count'", "ALTER TABLE analytics_dimension_counts ADD COLUMN server_error_count INTEGER NOT NULL DEFAULT 0", token).ConfigureAwait(false);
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
            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            using (SqliteTransaction transaction = _Connection!.BeginTransaction())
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

        private async Task<SqliteCommand> CreateCommandAsync(CancellationToken token)
        {
            // The single connection is not thread-safe: each command waits its turn and releases the gate when
            // it is disposed (see GatedSqliteCommand), so a command must never be created while another is open.
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return new GatedSqliteCommand(_Connection!, _Gate);
            }
            catch
            {
                _Gate.Release();
                throw;
            }
        }

        private const string ManagementHistoryTableSql = @"
            CREATE TABLE IF NOT EXISTS management_history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                guid TEXT NOT NULL UNIQUE,
                timestamp_utc TEXT NOT NULL,
                instance_id TEXT,
                http_method TEXT NOT NULL,
                route_template TEXT NOT NULL,
                request_path TEXT NOT NULL,
                status_code INTEGER NOT NULL,
                success INTEGER NOT NULL DEFAULT 0,
                duration_ms REAL NOT NULL DEFAULT 0,
                principal TEXT,
                auth_method TEXT NOT NULL DEFAULT 'None',
                client_ip TEXT,
                request_body_size INTEGER NOT NULL DEFAULT 0,
                request_body TEXT
            )";

        private async Task ExecuteMigrationIfNeededAsync(string checkSql, string migrateSql, CancellationToken token)
        {
            object? result;
            using (SqliteCommand checkCmd = await CreateCommandAsync(token).ConfigureAwait(false))
            {
                checkCmd.CommandText = checkSql;
                result = await checkCmd.ExecuteScalarAsync(token).ConfigureAwait(false);
            }

            if (result != null && Convert.ToInt64(result) == 0)
            {
                using (SqliteCommand migrateCmd = await CreateCommandAsync(token).ConfigureAwait(false))
                {
                    migrateCmd.CommandText = migrateSql;
                    await migrateCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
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

            // Auto-increment tables report the new row id back to the record, as the other drivers do.
            bool hasAutoIncrement = record is EndpointOriginMapping or EndpointRoute or UrlRewrite or BlockedHeader or TcpSessionRecord;
            string sql = $"INSERT INTO {tableName} ({String.Join(", ", columns)}) VALUES ({String.Join(", ", parameters)})";
            if (hasAutoIncrement) sql += "; SELECT last_insert_rowid();";

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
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

        // One statement, prepared once and run per record, inside one transaction: a single commit (and journal sync)
        // for the whole batch instead of one per record.
        private async Task<int> InsertBatchAsync<T>(IReadOnlyList<T> records, CancellationToken token) where T : class
        {
            ThrowIfDisposed();
            ThrowIfNotConnected();
            ArgumentNullException.ThrowIfNull(records);
            if (records.Any(r => r == null)) throw new ArgumentNullException(nameof(records), "The batch contains a null record.");
            if (records.Count == 0) return 0;

            List<string> columns = GetColumnValues(records[0]).Keys.ToList();
            string sql = "INSERT INTO " + GetTableName<T>() + " (" + String.Join(", ", columns) + ") VALUES (" + String.Join(", ", columns.Select(c => "@" + c)) + ")";

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            using (SqliteTransaction transaction = _Connection!.BeginTransaction())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = sql;
                foreach (string column in columns) cmd.Parameters.Add(new SqliteParameter("@" + column, DBNull.Value));

                // request_history_tags rows go in the same transaction, on the connection the gate already holds.
                SqliteCommand? tagCmd = null;
                try
                {
                    foreach (T record in records)
                    {
                        token.ThrowIfCancellationRequested();
                        foreach (KeyValuePair<string, object?> kvp in GetColumnValues(record))
                        {
                            cmd.Parameters["@" + kvp.Key].Value = kvp.Value ?? DBNull.Value;
                        }
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);

                        if (record is RequestHistory history && history.Tags.Count > 0)
                        {
                            if (tagCmd == null)
                            {
                                tagCmd = _Connection.CreateCommand();
                                tagCmd.Transaction = transaction;
                                tagCmd.CommandText = "INSERT INTO request_history_tags (request_id, tag_key, tag_value) VALUES (@request_id, @tag_key, @tag_value)";
                                tagCmd.Parameters.Add(new SqliteParameter("@request_id", DBNull.Value));
                                tagCmd.Parameters.Add(new SqliteParameter("@tag_key", DBNull.Value));
                                tagCmd.Parameters.Add(new SqliteParameter("@tag_value", DBNull.Value));
                            }
                            tagCmd.Parameters["@request_id"].Value = history.RequestId.ToString();
                            foreach (KeyValuePair<string, string> tag in history.Tags)
                            {
                                tagCmd.Parameters["@tag_key"].Value = tag.Key;
                                tagCmd.Parameters["@tag_value"].Value = tag.Value ?? "";
                                await tagCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                            }
                        }
                    }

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
                finally
                {
                    tagCmd?.Dispose();
                }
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

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@id", id);

                using (SqliteDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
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

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@id", id);

                using (SqliteDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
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

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@guid", guid.ToString());

                using (SqliteDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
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

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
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

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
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

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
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

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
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

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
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

            using (SqliteCommand cmd = await CreateCommandAsync(token).ConfigureAwait(false))
            {
                cmd.CommandText = sql;
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return Convert.ToInt64(result);
            }
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc />
        protected override async Task<DbCommand> CreateEnumerationCommandAsync(CancellationToken token)
        {
            return await CreateCommandAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// SQLite stores timestamps as round-trip (ISO 8601, "o") UTC text, which sorts chronologically, so
        /// timestamp parameters use the same text form.
        /// </summary>
        /// <param name="utc">UTC timestamp.</param>
        /// <returns>Round-trip text.</returns>
        protected override object ToDateTimeParameter(DateTime utc)
        {
            return utc.ToString("o");
        }

        /// <summary>
        /// SQLite stores booleans as INTEGER 1 or 0.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>1 or 0.</returns>
        protected override object ToBooleanParameter(bool value)
        {
            return value ? 1 : 0;
        }

        /// <summary>
        /// Ticks since the Unix epoch from the stored round-trip text (<c>yyyy-MM-ddTHH:mm:ss.fffffffZ</c>): whole
        /// seconds from the date and time part (<c>unixepoch</c>, SQLite 3.38 or later, which the bundled library is)
        /// plus the seven fractional digits, in integer arithmetic. Cheaper than parsing the text per row in .NET.
        /// </summary>
        /// <param name="column">Timestamp column name.</param>
        /// <returns>SQL expression.</returns>
        protected override string IntervalTimeExpression(string column)
        {
            return "(unixepoch(substr(" + column + ", 1, 19)) * 10000000 + CAST(substr(" + column + ", 21, 7) AS INTEGER))";
        }

        /// <summary>
        /// Read the ticks since the Unix epoch that <see cref="IntervalTimeExpression"/> computes.
        /// </summary>
        /// <param name="reader">Reader positioned on a row.</param>
        /// <param name="ordinal">Column ordinal.</param>
        /// <returns>UTC time.</returns>
        protected override DateTime ReadIntervalTime(DbDataReader reader, int ordinal)
        {
            return new DateTime(DateTime.UnixEpoch.Ticks + reader.GetInt64(ordinal), DateTimeKind.Utc);
        }

        /// <inheritdoc />
        protected override T MapEnumerationRecord<T>(DbDataReader reader)
        {
            if (typeof(T) == typeof(SlowRequest)) return (AnalyticsTableAccess.ReadSlowRequest(reader) as T)!;
            return MapReaderToObject<T>((SqliteDataReader)reader);
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (!Disposed)
            {
                if (disposing)
                {
                    _Connection?.Dispose();
                    _Connection = null;
                }
            }
            base.Dispose(disposing);
        }

        /// <inheritdoc />
        protected override async ValueTask DisposeAsyncCore()
        {
            if (_Connection != null)
            {
                await _Connection.DisposeAsync().ConfigureAwait(false);
                _Connection = null;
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
                    values["active"] = u.Active ? 1 : 0;
                    values["is_admin"] = u.IsAdmin ? 1 : 0;
                    values["created_utc"] = NormalizeUtc(u.CreatedUtc).ToString("o");
                    values["modified_utc"] = NormalizeUtc(u.ModifiedUtc)?.ToString("o");
                    values["last_login_utc"] = NormalizeUtc(u.LastLoginUtc)?.ToString("o");
                    values["password_hash"] = u.PasswordHash;
                    values["must_change_password"] = u.MustChangePassword ? 1 : 0;
                    values["password_changed_utc"] = NormalizeUtc(u.PasswordChangedUtc)?.ToString("o");
                    break;

                case Credential c:
                    values["guid"] = c.GUID.ToString();
                    values["user_guid"] = c.UserGUID.ToString();
                    values["name"] = c.Name;
                    values["description"] = c.Description;
                    values["bearer_token_hash"] = c.BearerTokenHash;
                    values["active"] = c.Active ? 1 : 0;
                    values["is_read_only"] = c.IsReadOnly ? 1 : 0;
                    values["api_key_endpoints"] = PolicyCloner.Serialize(c.ApiKeyEndpoints);
                    values["created_utc"] = NormalizeUtc(c.CreatedUtc).ToString("o");
                    values["expires_utc"] = NormalizeUtc(c.ExpiresUtc)?.ToString("o");
                    values["last_used_utc"] = NormalizeUtc(c.LastUsedUtc)?.ToString("o");
                    values["bearer_token_encrypted"] = c.BearerTokenEncrypted;
                    break;

                case OriginServerConfig o:
                    values["identifier"] = o.Identifier;
                    values["name"] = o.Name;
                    values["hostname"] = o.Hostname;
                    values["port"] = o.Port;
                    values["ssl"] = o.Ssl ? 1 : 0;
                    values["health_check_interval_ms"] = o.HealthCheckIntervalMs;
                    values["health_check_method"] = o.HealthCheckMethod;
                    values["health_check_url"] = o.HealthCheckUrl;
                    values["unhealthy_threshold"] = o.UnhealthyThreshold;
                    values["healthy_threshold"] = o.HealthyThreshold;
                    values["max_parallel_requests"] = o.MaxParallelRequests;
                    values["rate_limit_requests_threshold"] = o.RateLimitRequestsThreshold;
                    values["log_request"] = o.LogRequest ? 1 : 0;
                    values["log_request_body"] = o.LogRequestBody ? 1 : 0;
                    values["log_response"] = o.LogResponse ? 1 : 0;
                    values["log_response_body"] = o.LogResponseBody ? 1 : 0;
                    values["capture_request_body"] = o.CaptureRequestBody ? 1 : 0;
                    values["capture_response_body"] = o.CaptureResponseBody ? 1 : 0;
                    values["capture_request_headers"] = o.CaptureRequestHeaders ? 1 : 0;
                    values["capture_response_headers"] = o.CaptureResponseHeaders ? 1 : 0;
                    values["max_capture_request_body_size"] = o.MaxCaptureRequestBodySize;
                    values["max_capture_response_body_size"] = o.MaxCaptureResponseBodySize;
                    values["slow_start_ms"] = o.SlowStartMs;
                    values["max_failures"] = o.MaxFailures;
                    values["ejection_duration_ms"] = o.EjectionDurationMs;
                    values["max_ejection_duration_ms"] = o.MaxEjectionDurationMs;
                    values["ejection_backoff_window_ms"] = o.EjectionBackoffWindowMs;
                    values["type"] = o.Type.ToString();
                    values["health_from"] = o.HealthFrom;
                    values["draining"] = o.Draining ? 1 : 0;
                    values["drain_started_utc"] = NormalizeUtc(o.DrainStartedUtc)?.ToString("o");
                    values["drain_deadline_ms"] = o.DrainOptions?.DeadlineMs;
                    values["drain_close_websockets"] = o.DrainOptions == null ? null : (o.DrainOptions.CloseWebSockets ? 1 : 0);
                    values["drain_websocket_close_code"] = o.DrainOptions?.WebSocketCloseCode;
                    values["policies_json"] = OriginPolicySet.ToJson(o);
                    values["created_utc"] = NormalizeUtc(o.CreatedUtc).ToString("o");
                    values["modified_utc"] = NormalizeUtc(o.ModifiedUtc)?.ToString("o");
                    break;

                case ApiEndpointConfig e:
                    values["identifier"] = e.Identifier;
                    values["name"] = e.Name;
                    values["timeout_ms"] = e.TimeoutMs;
                    values["load_balancing_mode"] = e.LoadBalancingMode;
                    values["block_http10"] = e.BlockHttp10 ? 1 : 0;
                    values["preserve_host"] = e.PreserveHost ? 1 : 0;
                    values["preserve_path_dot_segments"] = e.PreservePathDotSegments ? 1 : 0;
                    values["max_request_body_size"] = e.MaxRequestBodySize;
                    values["log_request_full"] = e.LogRequestFull ? 1 : 0;
                    values["log_request_body"] = e.LogRequestBody ? 1 : 0;
                    values["log_response_body"] = e.LogResponseBody ? 1 : 0;
                    values["include_auth_context_header"] = e.IncludeAuthContextHeader ? 1 : 0;
                    values["auth_context_header"] = e.AuthContextHeader;
                    values["use_global_blocked_headers"] = e.UseGlobalBlockedHeaders ? 1 : 0;
                    values["capture_request_body"] = e.CaptureRequestBody ? 1 : 0;
                    values["capture_response_body"] = e.CaptureResponseBody ? 1 : 0;
                    values["capture_request_headers"] = e.CaptureRequestHeaders ? 1 : 0;
                    values["capture_response_headers"] = e.CaptureResponseHeaders ? 1 : 0;
                    values["max_capture_request_body_size"] = e.MaxCaptureRequestBodySize;
                    values["max_capture_response_body_size"] = e.MaxCaptureResponseBodySize;
                    values["sticky_session_enabled"] = e.StickySessionEnabled ? 1 : 0;
                    values["sticky_session_header"] = e.StickySessionHeader;
                    values["max_retries"] = e.MaxRetries;
                    values["retry_on_5xx"] = e.RetryOn5xx ? 1 : 0;
                    values["listeners"] = PolicyCloner.Serialize(e.Listeners);
                    values["policies_json"] = EndpointPolicySet.ToJson(e);
                    values["created_utc"] = NormalizeUtc(e.CreatedUtc).ToString("o");
                    values["modified_utc"] = NormalizeUtc(e.ModifiedUtc)?.ToString("o");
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
                    values["requires_authentication"] = r.RequiresAuthentication ? 1 : 0;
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
                    values["not_before_utc"] = NormalizeUtc(tc.NotBeforeUtc).ToString("o");
                    values["not_after_utc"] = NormalizeUtc(tc.NotAfterUtc).ToString("o");
                    values["created_utc"] = NormalizeUtc(tc.CreatedUtc).ToString("o");
                    values["updated_utc"] = NormalizeUtc(tc.UpdatedUtc).ToString("o");
                    values["last_used_utc"] = NormalizeUtc(tc.LastUsedUtc)?.ToString("o");
                    values["renew_at_utc"] = NormalizeUtc(tc.RenewAtUtc)?.ToString("o");
                    values["renewal_info_check_utc"] = NormalizeUtc(tc.RenewalInfoCheckUtc)?.ToString("o");
                    values["last_attempt_utc"] = NormalizeUtc(tc.LastAttemptUtc)?.ToString("o");
                    values["last_error"] = tc.LastError;
                    values["value"] = tc.EncryptedPfx;
                    break;

                case AcmeRecord ar:
                    values["id"] = ar.Id;
                    values["value"] = ar.Value;
                    values["updated_utc"] = NormalizeUtc(ar.UpdatedUtc).ToString("o");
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
                    values["ip_filter_enabled"] = t.IpFilter.Enabled ? 1 : 0;
                    values["ip_filter_mode"] = t.IpFilter.Mode.ToString();
                    values["proxy_protocol"] = t.ProxyProtocol.ToString();
                    values["history_enabled"] = t.History == null ? null : (t.History.Enabled ? 1 : 0);
                    values["history_sample_rate"] = t.History?.SampleRate;
                    values["history_always_record_errors"] = t.History == null ? null : (t.History.AlwaysRecordErrors ? 1 : 0);
                    values["handler"] = t.Handler;
                    values["created_utc"] = NormalizeUtc(t.CreatedUtc).ToString("o");
                    values["modified_utc"] = NormalizeUtc(t.ModifiedUtc)?.ToString("o");
                    break;

                case RequestHistory rh:
                    values["request_id"] = rh.RequestId.ToString();
                    values["timestamp_utc"] = NormalizeUtc(rh.TimestampUtc).ToString("o");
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
                    values["was_authenticated"] = rh.WasAuthenticated ? 1 : 0;
                    values["error_message"] = rh.ErrorMessage;
                    values["success"] = rh.Success ? 1 : 0;
                    values["redactions"] = SerializeRedactions(rh.Redactions);
                    break;

                case ManagementHistoryRecord mh:
                    // id is assigned by the database.
                    values["guid"] = mh.GUID.ToString();
                    values["timestamp_utc"] = NormalizeUtc(mh.TimestampUtc).ToString("o");
                    values["instance_id"] = mh.InstanceId;
                    values["http_method"] = mh.HttpMethod;
                    values["route_template"] = mh.RouteTemplate;
                    values["request_path"] = mh.RequestPath;
                    values["status_code"] = mh.StatusCode;
                    values["success"] = mh.Success ? 1 : 0;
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
                    values["connected_utc"] = NormalizeUtc(ts.ConnectedUtc).ToString("o");
                    values["origin_connected_utc"] = NormalizeUtc(ts.OriginConnectedUtc)?.ToString("o");
                    values["closed_utc"] = NormalizeUtc(ts.ClosedUtc).ToString("o");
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
                    values["proxy_protocol"] = ts.ProxyProtocol ? 1 : 0;
                    values["sni_hostname"] = ts.SniHostname;
                    values["peer_address"] = ts.PeerAddress;
                    values["proxy_protocol_received"] = ts.ProxyProtocolReceived ? 1 : 0;
                    break;

                case SchemaVersion sv:
                    values["version"] = sv.Version;
                    values["applied_utc"] = NormalizeUtc(sv.AppliedUtc).ToString("o");
                    values["description"] = sv.Description;
                    break;

                default:
                    throw new NotSupportedException($"Type {typeof(T).Name} is not supported.");
            }

            return values;
        }

        private static T MapReaderToObject<T>(SqliteDataReader reader) where T : class
        {
            Type type = typeof(T);

            if (type == typeof(UserMaster))
            {
                UserMaster u = new UserMaster
                {
                    GUID = Guid.Parse(reader.GetString(reader.GetOrdinal("guid"))),
                    Username = reader.GetString(reader.GetOrdinal("username")),
                    Active = reader.GetInt32(reader.GetOrdinal("active")) == 1,
                    IsAdmin = reader.GetInt32(reader.GetOrdinal("is_admin")) == 1,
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
                u.MustChangePassword = reader.GetInt32(reader.GetOrdinal("must_change_password")) == 1;
                string? passwordChanged = ReadNullableString(reader, "password_changed_utc");
                if (!String.IsNullOrEmpty(passwordChanged))
                    u.PasswordChangedUtc = ParseUtc(passwordChanged);
                return (u as T)!;
            }

            if (type == typeof(Credential))
            {
                Credential c = new Credential
                {
                    GUID = Guid.Parse(reader.GetString(reader.GetOrdinal("guid"))),
                    UserGUID = Guid.Parse(reader.GetString(reader.GetOrdinal("user_guid"))),
                    Active = reader.GetInt32(reader.GetOrdinal("active")) == 1,
                    IsReadOnly = reader.GetInt32(reader.GetOrdinal("is_read_only")) == 1,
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
                    Ssl = reader.GetInt32(reader.GetOrdinal("ssl")) == 1,
                    HealthCheckIntervalMs = reader.GetInt32(reader.GetOrdinal("health_check_interval_ms")),
                    HealthCheckMethod = reader.GetString(reader.GetOrdinal("health_check_method")),
                    HealthCheckUrl = reader.GetString(reader.GetOrdinal("health_check_url")),
                    UnhealthyThreshold = reader.GetInt32(reader.GetOrdinal("unhealthy_threshold")),
                    HealthyThreshold = reader.GetInt32(reader.GetOrdinal("healthy_threshold")),
                    MaxParallelRequests = reader.GetInt32(reader.GetOrdinal("max_parallel_requests")),
                    RateLimitRequestsThreshold = reader.GetInt32(reader.GetOrdinal("rate_limit_requests_threshold")),
                    LogRequest = reader.GetInt32(reader.GetOrdinal("log_request")) == 1,
                    LogRequestBody = reader.GetInt32(reader.GetOrdinal("log_request_body")) == 1,
                    LogResponse = reader.GetInt32(reader.GetOrdinal("log_response")) == 1,
                    LogResponseBody = reader.GetInt32(reader.GetOrdinal("log_response_body")) == 1,
                    CaptureRequestBody = reader.GetInt32(reader.GetOrdinal("capture_request_body")) == 1,
                    CaptureResponseBody = reader.GetInt32(reader.GetOrdinal("capture_response_body")) == 1,
                    CaptureRequestHeaders = reader.GetInt32(reader.GetOrdinal("capture_request_headers")) == 1,
                    CaptureResponseHeaders = reader.GetInt32(reader.GetOrdinal("capture_response_headers")) == 1,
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
                o.Draining = reader.GetInt32(reader.GetOrdinal("draining")) == 1;
                string? drainStarted = ReadNullableString(reader, "drain_started_utc");
                if (!String.IsNullOrEmpty(drainStarted))
                    o.DrainStartedUtc = ParseUtc(drainStarted);
                o.DrainOptions = ReadDrainOptions(
                    ReadNullableInt(reader, "drain_deadline_ms"),
                    ReadNullableInt(reader, "drain_close_websockets") is int closeWebSockets ? closeWebSockets == 1 : null,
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
                    BlockHttp10 = reader.GetInt32(reader.GetOrdinal("block_http10")) == 1,
                    PreserveHost = reader.GetInt32(reader.GetOrdinal("preserve_host")) == 1,
                    PreservePathDotSegments = reader.GetInt32(reader.GetOrdinal("preserve_path_dot_segments")) == 1,
                    MaxRequestBodySize = reader.GetInt64(reader.GetOrdinal("max_request_body_size")),
                    LogRequestFull = reader.GetInt32(reader.GetOrdinal("log_request_full")) == 1,
                    LogRequestBody = reader.GetInt32(reader.GetOrdinal("log_request_body")) == 1,
                    LogResponseBody = reader.GetInt32(reader.GetOrdinal("log_response_body")) == 1,
                    IncludeAuthContextHeader = reader.GetInt32(reader.GetOrdinal("include_auth_context_header")) == 1,
                    UseGlobalBlockedHeaders = reader.GetInt32(reader.GetOrdinal("use_global_blocked_headers")) == 1,
                    CaptureRequestBody = reader.GetInt32(reader.GetOrdinal("capture_request_body")) == 1,
                    CaptureResponseBody = reader.GetInt32(reader.GetOrdinal("capture_response_body")) == 1,
                    CaptureRequestHeaders = reader.GetInt32(reader.GetOrdinal("capture_request_headers")) == 1,
                    CaptureResponseHeaders = reader.GetInt32(reader.GetOrdinal("capture_response_headers")) == 1,
                    MaxCaptureRequestBodySize = reader.GetInt32(reader.GetOrdinal("max_capture_request_body_size")),
                    MaxCaptureResponseBodySize = reader.GetInt32(reader.GetOrdinal("max_capture_response_body_size")),
                    MaxRetries = reader.GetInt32(reader.GetOrdinal("max_retries")),
                    RetryOn5xx = reader.GetInt32(reader.GetOrdinal("retry_on_5xx")) == 1,
                    StickySessionEnabled = reader.GetInt32(reader.GetOrdinal("sticky_session_enabled")) == 1,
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
                    RequiresAuthentication = reader.GetInt32(reader.GetOrdinal("requires_authentication")) == 1,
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
                    // request_id is the row's stable identity; there is no separate guid column, so
                    // mirror it into GUID rather than leaving the model's random default. This keeps a
                    // record's identity stable across reads and lets it be looked up by either value.
                    GUID = Guid.Parse(reader.GetString(reader.GetOrdinal("request_id"))),
                    TimestampUtc = ReadUtc(reader, "timestamp_utc"),
                    HttpMethod = reader.GetString(reader.GetOrdinal("http_method")),
                    RequestPath = reader.GetString(reader.GetOrdinal("request_path")),
                    StatusCode = reader.GetInt32(reader.GetOrdinal("status_code")),
                    RequestBodySize = reader.GetInt64(reader.GetOrdinal("request_body_size")),
                    ResponseBodySize = reader.GetInt64(reader.GetOrdinal("response_body_size")),
                    DurationMs = reader.GetInt64(reader.GetOrdinal("duration_ms")),
                    WasAuthenticated = reader.GetInt32(reader.GetOrdinal("was_authenticated")) == 1,
                    Success = reader.GetInt32(reader.GetOrdinal("success")) == 1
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
                    Success = reader.GetInt32(reader.GetOrdinal("success")) == 1,
                    DurationMs = reader.GetDouble(reader.GetOrdinal("duration_ms")),
                    Principal = ReadNullableString(reader, "principal"),
                    AuthMethod = reader.GetString(reader.GetOrdinal("auth_method")),
                    ClientIp = ReadNullableString(reader, "client_ip"),
                    RequestBodySize = reader.GetInt64(reader.GetOrdinal("request_body_size")),
                    RequestBody = ReadNullableString(reader, "request_body")
                };
                return (mh as T)!;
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
                    LastUsedUtc = ReadNullableString(reader, "last_used_utc") is string lastusedText ? ParseUtc(lastusedText) : null,
                    RenewAtUtc = ReadNullableString(reader, "renew_at_utc") is string renewatText ? ParseUtc(renewatText) : null,
                    RenewalInfoCheckUtc = ReadNullableString(reader, "renewal_info_check_utc") is string renewalinfocheckText ? ParseUtc(renewalinfocheckText) : null,
                    LastAttemptUtc = ReadNullableString(reader, "last_attempt_utc") is string lastattemptText ? ParseUtc(lastattemptText) : null,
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
                t.IpFilter.Enabled = reader.GetInt32(reader.GetOrdinal("ip_filter_enabled")) == 1;
                t.IpFilter.Mode = ParseIpFilterMode(reader.GetString(reader.GetOrdinal("ip_filter_mode")));
                int historyEnabled = reader.GetOrdinal("history_enabled");
                if (!reader.IsDBNull(historyEnabled))
                {
                    int sampleRate = reader.GetOrdinal("history_sample_rate");
                    int alwaysErrors = reader.GetOrdinal("history_always_record_errors");
                    t.History = new HistoryPolicy
                    {
                        Enabled = reader.GetInt32(historyEnabled) == 1,
                        SampleRate = reader.IsDBNull(sampleRate) ? 1.0 : reader.GetDouble(sampleRate),
                        AlwaysRecordErrors = reader.IsDBNull(alwaysErrors) || reader.GetInt32(alwaysErrors) == 1
                    };
                }
                string? modified = ReadNullableString(reader, "modified_utc");
                if (!String.IsNullOrEmpty(modified))
                    t.ModifiedUtc = ParseUtc(modified);
                return (t as T)!;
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
                    ProxyProtocol = reader.GetInt32(reader.GetOrdinal("proxy_protocol")) == 1,
                    SniHostname = ReadNullableString(reader, "sni_hostname"),
                    PeerAddress = ReadNullableString(reader, "peer_address"),
                    ProxyProtocolReceived = reader.GetInt32(reader.GetOrdinal("proxy_protocol_received")) == 1
                };
                string? originConnected = ReadNullableString(reader, "origin_connected_utc");
                if (!String.IsNullOrEmpty(originConnected))
                    ts.OriginConnectedUtc = ParseUtc(originConnected);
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

        private static int? ReadNullableInt(SqliteDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            if (reader.IsDBNull(ordinal)) return null;
            return reader.GetInt32(ordinal);
        }

        private static double? ReadNullableDouble(SqliteDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            if (reader.IsDBNull(ordinal)) return null;
            return reader.GetDouble(ordinal);
        }

        private static DateTime ReadUtc(SqliteDataReader reader, string column)
        {
            return ParseUtc(reader.GetString(reader.GetOrdinal(column)));
        }

        private static DateTime ParseUtc(string value)
        {
            // Timestamps are stored as round-trip ("o") UTC text; older rows and datetime('now') may carry no
            // zone, which is UTC as well. Always return DateTimeKind.Utc so every provider returns the same kind.
            return DateTime.Parse(
                value,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
        }

        #endregion
    }
}
