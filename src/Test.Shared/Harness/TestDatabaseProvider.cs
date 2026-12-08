namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    using Npgsql;

    /// <summary>
    /// Selects the database provider the shared suites run against and manages the server side of the PostgreSQL
    /// provider. Under <see cref="TestDatabaseProviderEnum.Sqlite"/> (the default) every <see cref="TempDatabase"/> and
    /// <see cref="ProxyHarness"/> uses a temporary SQLite file. Under <see cref="TestDatabaseProviderEnum.Postgresql"/>
    /// each one creates its own database on the server named by <see cref="PostgresVariable"/> and drops it afterwards.
    /// Thread-safe.
    /// </summary>
    public static class TestDatabaseProvider
    {
        /// <summary>
        /// Environment variable that selects the provider (<c>sqlite</c> or <c>postgresql</c>) when
        /// <see cref="Configure"/> is not called, for example under the xUnit and NUnit hosts.
        /// </summary>
        public const string ProviderVariable = "SWITCHBOARD_TEST_PROVIDER";

        /// <summary>
        /// Environment variable holding the PostgreSQL connection string used to create and drop the per-test databases,
        /// for example <c>Host=127.0.0.1;Port=5432;Username=postgres;Password=...;Database=postgres</c>. The user needs
        /// the CREATEDB privilege. Required under the PostgreSQL provider.
        /// </summary>
        public const string PostgresVariable = "SWITCHBOARD_TEST_POSTGRES";

        /// <summary>
        /// Prefix of every database the PostgreSQL provider creates.
        /// </summary>
        public const string DatabasePrefix = "sbtest_";

        private static readonly object _Lock = new object();
        private static readonly ConcurrentDictionary<string, byte> _LiveDatabases = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private static TestDatabaseProviderEnum? _Provider;
        private static bool _ExitHookInstalled;

        /// <summary>
        /// The provider in use. Set by <see cref="Configure"/>; otherwise read once from <see cref="ProviderVariable"/>,
        /// defaulting to <see cref="TestDatabaseProviderEnum.Sqlite"/> when the variable is unset.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when <see cref="ProviderVariable"/> holds an unknown value.</exception>
        public static TestDatabaseProviderEnum Provider
        {
            get
            {
                lock (_Lock)
                {
                    if (_Provider == null)
                    {
                        string? value = Environment.GetEnvironmentVariable(ProviderVariable);
                        if (String.IsNullOrWhiteSpace(value))
                        {
                            _Provider = TestDatabaseProviderEnum.Sqlite;
                        }
                        else if (TryParse(value, out TestDatabaseProviderEnum parsed))
                        {
                            _Provider = parsed;
                        }
                        else
                        {
                            throw new InvalidOperationException("Unknown database provider '" + value + "' in " + ProviderVariable + "; use sqlite or postgresql.");
                        }
                    }

                    return _Provider.Value;
                }
            }
        }

        /// <summary>
        /// True when the suites run against PostgreSQL.
        /// </summary>
        public static bool IsPostgres
        {
            get { return Provider == TestDatabaseProviderEnum.Postgresql; }
        }

        /// <summary>
        /// The provider's command-line name: <c>sqlite</c> or <c>postgresql</c>.
        /// </summary>
        public static string Name
        {
            get { return IsPostgres ? "postgresql" : "sqlite"; }
        }

        /// <summary>
        /// Select the provider for this process. Call before the suite descriptors are built, because skip reasons are
        /// fixed when a descriptor is created.
        /// </summary>
        /// <param name="provider">Provider.</param>
        public static void Configure(TestDatabaseProviderEnum provider)
        {
            lock (_Lock)
            {
                _Provider = provider;
            }
        }

        /// <summary>
        /// Parse a provider name. Accepts <c>sqlite</c>, <c>postgresql</c>, and <c>postgres</c>, case-insensitive.
        /// </summary>
        /// <param name="value">Name. May be null.</param>
        /// <param name="provider">Parsed provider; <see cref="TestDatabaseProviderEnum.Sqlite"/> when parsing fails.</param>
        /// <returns>True when the name is known.</returns>
        public static bool TryParse(string? value, out TestDatabaseProviderEnum provider)
        {
            provider = TestDatabaseProviderEnum.Sqlite;
            string normalized = (value ?? String.Empty).Trim().ToLowerInvariant();
            switch (normalized)
            {
                case "sqlite":
                    provider = TestDatabaseProviderEnum.Sqlite;
                    return true;
                case "postgresql":
                case "postgres":
                    provider = TestDatabaseProviderEnum.Postgresql;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Skip reason for a case that only applies to SQLite (file handling, pragmas, the SQLite-only orphan repair):
        /// the reason under PostgreSQL, null under SQLite.
        /// </summary>
        /// <param name="why">What makes the case SQLite-specific.</param>
        /// <returns>Skip reason, or null when the case runs.</returns>
        public static string? SqliteOnly(string why)
        {
            return IsPostgres ? "SQLite only under the PostgreSQL provider: " + why : null;
        }

        /// <summary>
        /// Check that the selected provider can be used: under PostgreSQL, that <see cref="PostgresVariable"/> is set and
        /// a database can be created and dropped. Returns null under SQLite.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Null when usable; otherwise a message saying what is wrong.</returns>
        public static async Task<string?> CheckAsync(CancellationToken token = default)
        {
            if (!IsPostgres) return null;
            if (String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresVariable)))
                return PostgresVariable + " is not set. Set it to a PostgreSQL connection string whose user may create databases.";

            try
            {
                string name = await CreatePostgresDatabaseAsync(token).ConfigureAwait(false);
                DropPostgresDatabase(name);
                return null;
            }
            catch (Exception e)
            {
                return "Cannot create a database on the PostgreSQL server in " + PostgresVariable + ": " + e.Message;
            }
        }

        /// <summary>
        /// Create an empty PostgreSQL database with a unique name. It is dropped by <see cref="DropPostgresDatabase"/>, or
        /// when the process exits if nothing dropped it.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The database name.</returns>
        /// <exception cref="InvalidOperationException">Thrown when <see cref="PostgresVariable"/> is not set.</exception>
        public static async Task<string> CreatePostgresDatabaseAsync(CancellationToken token = default)
        {
            string name = DatabasePrefix + Guid.NewGuid().ToString("N");
            using (NpgsqlConnection conn = new NpgsqlConnection(AdminConnectionString()))
            {
                await conn.OpenAsync(token).ConfigureAwait(false);
                using (NpgsqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "CREATE DATABASE \"" + name + "\"";
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            _LiveDatabases[name] = 0;
            InstallExitHook();
            return name;
        }

        /// <summary>
        /// Drop a database created by <see cref="CreatePostgresDatabaseAsync"/>, closing any connection still open to it.
        /// Best-effort: errors are ignored.
        /// </summary>
        /// <param name="name">Database name.</param>
        public static void DropPostgresDatabase(string name)
        {
            if (String.IsNullOrEmpty(name)) return;
            _LiveDatabases.TryRemove(name, out byte _);
            try
            {
                using (NpgsqlConnection conn = new NpgsqlConnection(AdminConnectionString()))
                {
                    conn.Open();
                    using (NpgsqlCommand cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "DROP DATABASE IF EXISTS \"" + name + "\" WITH (FORCE)";
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception)
            {
                // best-effort cleanup
            }
        }

        /// <summary>
        /// The connection string for a database on the configured PostgreSQL server.
        /// </summary>
        /// <param name="databaseName">Database name.</param>
        /// <param name="pooling">True for a pooled connection string (the driver); false for one-off raw connections.</param>
        /// <returns>Connection string.</returns>
        /// <exception cref="InvalidOperationException">Thrown when <see cref="PostgresVariable"/> is not set.</exception>
        public static string PostgresConnectionString(string databaseName, bool pooling = true)
        {
            NpgsqlConnectionStringBuilder builder = new NpgsqlConnectionStringBuilder(AdminConnectionString());
            builder.Database = databaseName;
            builder.Pooling = pooling;
            return builder.ConnectionString;
        }

        private static string AdminConnectionString()
        {
            string? value = Environment.GetEnvironmentVariable(PostgresVariable);
            if (String.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException(PostgresVariable + " is not set; the PostgreSQL test provider needs a connection string whose user may create databases.");
            NpgsqlConnectionStringBuilder builder = new NpgsqlConnectionStringBuilder(value);
            // Pooled: every test creates and drops a database, and reusing the admin connection keeps the run from
            // opening two new TCP connections per test.
            builder.Pooling = true;
            return builder.ConnectionString;
        }

        private static void InstallExitHook()
        {
            lock (_Lock)
            {
                if (_ExitHookInstalled) return;
                _ExitHookInstalled = true;
            }

            // Process-wide harnesses (TestHarnesses) are never disposed, so drop what is left when the process exits.
            AppDomain.CurrentDomain.ProcessExit += (sender, e) =>
            {
                List<string> names = new List<string>(_LiveDatabases.Keys);
                foreach (string name in names) DropPostgresDatabase(name);
            };
        }
    }
}
