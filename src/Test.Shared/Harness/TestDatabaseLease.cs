namespace Test.Shared.Harness
{
    using System;
    using System.Data.Common;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    using Microsoft.Data.Sqlite;
    using Npgsql;
    using Switchboard.Core.Database;
    using Switchboard.Core.Settings;

    /// <summary>
    /// One isolated, empty database for a test, on the provider selected by <see cref="TestDatabaseProvider"/>: a
    /// temporary SQLite file, or a PostgreSQL database created for the lease. <see cref="Dispose"/> deletes the file or
    /// drops the database. Also offers raw SQL access that bypasses the driver, for tests that reshape the schema (for
    /// example to simulate an older version) or inspect it. Not thread-safe for concurrent disposal.
    /// </summary>
    public sealed class TestDatabaseLease : IDisposable
    {
        private bool _Disposed;

        private TestDatabaseLease(DatabaseTypeEnum databaseType, string connectionString, string filePath, string databaseName)
        {
            DatabaseType = databaseType;
            ConnectionString = connectionString;
            FilePath = filePath;
            DatabaseName = databaseName;
        }

        /// <summary>
        /// The database type the lease uses.
        /// </summary>
        public DatabaseTypeEnum DatabaseType { get; }

        /// <summary>
        /// True when the lease is a PostgreSQL database.
        /// </summary>
        public bool IsPostgres
        {
            get { return DatabaseType == DatabaseTypeEnum.Postgres; }
        }

        /// <summary>
        /// Connection string for <see cref="DatabaseDriverFactory.Create"/>.
        /// </summary>
        public string ConnectionString { get; }

        /// <summary>
        /// Path of the SQLite file; empty under PostgreSQL.
        /// </summary>
        public string FilePath { get; }

        /// <summary>
        /// Name of the PostgreSQL database; empty under SQLite.
        /// </summary>
        public string DatabaseName { get; }

        /// <summary>
        /// Create a lease on the selected provider. No schema is created; the driver creates it on open.
        /// </summary>
        /// <param name="sqlitePath">SQLite file path to use; null for a unique temporary file. Ignored under PostgreSQL.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lease.</returns>
        public static async Task<TestDatabaseLease> CreateAsync(string? sqlitePath = null, CancellationToken token = default)
        {
            if (TestDatabaseProvider.IsPostgres)
            {
                string name = await TestDatabaseProvider.CreatePostgresDatabaseAsync(token).ConfigureAwait(false);
                return new TestDatabaseLease(DatabaseTypeEnum.Postgres, TestDatabaseProvider.PostgresConnectionString(name), String.Empty, name);
            }

            string path = sqlitePath ?? Path.Combine(Path.GetTempPath(), "switchboard_test_" + Guid.NewGuid().ToString("N") + ".db");
            return new TestDatabaseLease(DatabaseTypeEnum.Sqlite, "Data Source=" + path, path, String.Empty);
        }

        /// <summary>
        /// Clear the connection pools of both providers, so a raw schema change is not hidden by a pooled connection and
        /// a SQLite file can be deleted.
        /// </summary>
        public static void ClearPools()
        {
            SqliteConnection.ClearAllPools();
            NpgsqlConnection.ClearAllPools();
        }

        /// <summary>
        /// Point database settings at this lease: the type and the file name under SQLite, the type and the connection
        /// string under PostgreSQL.
        /// </summary>
        /// <param name="settings">Settings to change.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> is null.</exception>
        public void ApplyTo(DatabaseSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            settings.Type = DatabaseType;
            if (IsPostgres)
            {
                settings.ConnectionString = ConnectionString;
            }
            else
            {
                settings.ConnectionString = null;
                settings.Filename = FilePath;
            }
        }

        /// <summary>
        /// Create a new, unopened driver on this database.
        /// </summary>
        /// <returns>Driver.</returns>
        public IDatabaseDriver CreateDriver()
        {
            return DatabaseDriverFactory.Create(DatabaseType, ConnectionString);
        }

        /// <summary>
        /// Create and open a new driver on this database. Opening creates or migrates the schema.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Open driver.</returns>
        public async Task<IDatabaseDriver> OpenDriverAsync(CancellationToken token = default)
        {
            IDatabaseDriver driver = CreateDriver();
            await driver.OpenAsync(token).ConfigureAwait(false);
            return driver;
        }

        /// <summary>
        /// Run one SQL statement on a new, unpooled connection that bypasses the driver.
        /// </summary>
        /// <param name="sql">SQL valid on this provider.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows affected.</returns>
        public async Task<int> ExecuteRawAsync(string sql, CancellationToken token = default)
        {
            using (DbConnection conn = OpenRawConnection())
            {
                await conn.OpenAsync(token).ConfigureAwait(false);
                using (DbCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Run one SQL query on a new, unpooled connection and return the first column of the first row as a number.
        /// </summary>
        /// <param name="sql">SQL valid on this provider.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value; 0 when the query returns no row or NULL.</returns>
        public async Task<long> ScalarRawAsync(string sql, CancellationToken token = default)
        {
            using (DbConnection conn = OpenRawConnection())
            {
                await conn.OpenAsync(token).ConfigureAwait(false);
                using (DbCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (result == null || result is DBNull) return 0;
                    return Convert.ToInt64(result);
                }
            }
        }

        /// <summary>
        /// Count how many of the named columns exist on a table, through the provider's catalog
        /// (<c>pragma_table_info</c> under SQLite, <c>information_schema.columns</c> under PostgreSQL).
        /// </summary>
        /// <param name="table">Table name (a trusted literal).</param>
        /// <param name="columns">Column names (trusted literals).</param>
        /// <returns>Number of the columns present.</returns>
        /// <exception cref="ArgumentException">Thrown when no column is given.</exception>
        public Task<long> CountColumnsAsync(string table, params string[] columns)
        {
            if (columns == null || columns.Length == 0) throw new ArgumentException("At least one column is required.", nameof(columns));
            string list = String.Join(",", columns.Select(c => "'" + c + "'"));
            string sql = IsPostgres
                ? "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = '" + table + "' AND column_name IN (" + list + ")"
                : "SELECT COUNT(*) FROM pragma_table_info('" + table + "') WHERE name IN (" + list + ")";
            return ScalarRawAsync(sql);
        }

        /// <summary>
        /// Count how many of the named tables exist.
        /// </summary>
        /// <param name="tables">Table names (trusted literals).</param>
        /// <returns>Number of the tables present.</returns>
        /// <exception cref="ArgumentException">Thrown when no table is given.</exception>
        public Task<long> CountTablesAsync(params string[] tables)
        {
            if (tables == null || tables.Length == 0) throw new ArgumentException("At least one table is required.", nameof(tables));
            string list = String.Join(",", tables.Select(t => "'" + t + "'"));
            string sql = IsPostgres
                ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name IN (" + list + ")"
                : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN (" + list + ")";
            return ScalarRawAsync(sql);
        }

        /// <summary>
        /// Delete the SQLite file or drop the PostgreSQL database. Idempotent and best-effort.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;

            if (IsPostgres)
            {
                TestDatabaseProvider.DropPostgresDatabase(DatabaseName);
                return;
            }

            try
            {
                if (File.Exists(FilePath)) File.Delete(FilePath);
            }
            catch (Exception)
            {
                // best-effort cleanup
            }
        }

        private DbConnection OpenRawConnection()
        {
            if (IsPostgres) return new NpgsqlConnection(TestDatabaseProvider.PostgresConnectionString(DatabaseName, pooling: false));
            return new SqliteConnection("Data Source=" + FilePath + ";Pooling=False");
        }
    }
}
