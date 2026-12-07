#nullable enable

namespace Switchboard.Core.Database
{
    using System;
    using Switchboard.Core.Database.Postgres;
    using Switchboard.Core.Database.Sqlite;

    /// <summary>
    /// Factory for creating database driver instances.
    /// </summary>
    public static class DatabaseDriverFactory
    {
        #region Public-Methods

        /// <summary>
        /// Create a database driver from a connection string.
        /// </summary>
        /// <param name="type">Database type.</param>
        /// <param name="connectionString">Connection string.</param>
        /// <returns>Database driver instance.</returns>
        /// <exception cref="ArgumentNullException">Thrown if connectionString is null or empty.</exception>
        /// <exception cref="NotSupportedException">Thrown if database type is not supported.</exception>
        public static IDatabaseDriver Create(DatabaseTypeEnum type, string connectionString)
        {
            if (String.IsNullOrWhiteSpace(connectionString))
                throw new ArgumentNullException(nameof(connectionString));

            return type switch
            {
                DatabaseTypeEnum.Sqlite => new SqliteDatabaseDriver(connectionString),
                DatabaseTypeEnum.Postgres => new PostgresDatabaseDriver(connectionString),
                _ => throw new NotSupportedException($"Database type {type} is not supported. Switchboard supports Sqlite and Postgres.")
            };
        }

        /// <summary>
        /// Create a SQLite database driver.
        /// </summary>
        /// <param name="databasePathOrConnectionString">Path to the SQLite database file, or a connection string.</param>
        /// <returns>SQLite database driver instance.</returns>
        public static IDatabaseDriver CreateSqlite(string databasePathOrConnectionString)
        {
            return new SqliteDatabaseDriver(databasePathOrConnectionString);
        }

        /// <summary>
        /// Create a PostgreSQL database driver.
        /// </summary>
        /// <param name="host">Database host.</param>
        /// <param name="port">Database port.</param>
        /// <param name="database">Database name.</param>
        /// <param name="username">Username.</param>
        /// <param name="password">Password.</param>
        /// <param name="sslMode">SSL mode (Disable, Prefer, Require).</param>
        /// <returns>PostgreSQL database driver instance.</returns>
        public static IDatabaseDriver CreatePostgres(
            string host,
            int port,
            string database,
            string username,
            string password,
            string sslMode = "Prefer")
        {
            return new PostgresDatabaseDriver(host, port, database, username, password, sslMode);
        }

        #endregion
    }
}
