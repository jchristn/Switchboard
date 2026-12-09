#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using Switchboard.Core.Database;

    /// <summary>
    /// Database configuration settings.
    /// </summary>
    public class DatabaseSettings
    {
        #region Public-Members

        /// <summary>
        /// Database type.
        /// Default is Sqlite.
        /// </summary>
        public DatabaseTypeEnum Type { get; set; } = DatabaseTypeEnum.Sqlite;

        /// <summary>
        /// Connection string.
        /// If provided, this takes precedence over individual connection parameters.
        /// </summary>
        public string? ConnectionString { get; set; } = null;

        /// <summary>
        /// Database file path (for SQLite only).
        /// Default is "sb.db". <see cref="InMemoryFilename"/> (<c>:memory:</c>) keeps the whole database in this process's
        /// memory (7.1.0): nothing is written to disk, every daemon gets a database of its own, and everything in it
        /// (configuration, users, credentials, history, analytics) is gone when the daemon is disposed or the process
        /// exits.
        /// </summary>
        public string Filename
        {
            get => _Filename;
            set
            {
                if (String.IsNullOrWhiteSpace(value)) value = "sb.db";
                _Filename = value;
            }
        }

        /// <summary>
        /// Database hostname (PostgreSQL).
        /// </summary>
        public string? Hostname { get; set; } = null;

        /// <summary>
        /// Database port.
        /// Default for PostgreSQL: 5432.
        /// </summary>
        public int? Port { get; set; } = null;

        /// <summary>
        /// Database name.
        /// </summary>
        public string? DatabaseName { get; set; } = null;

        /// <summary>
        /// Database username.
        /// </summary>
        public string? Username { get; set; } = null;

        /// <summary>
        /// Database password.
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// Enable SSL/TLS for database connection.
        /// Default is false.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// Trust server certificate (for SSL connections).
        /// Default is false.
        /// </summary>
        public bool TrustServerCertificate { get; set; } = false;

        /// <summary>
        /// The SQLite file name that selects an in-memory database: <c>:memory:</c> (7.1.0). See <see cref="Filename"/>.
        /// </summary>
        public const string InMemoryFilename = ":memory:";

        #endregion

        #region Private-Members

        private string _Filename = "sb.db";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public DatabaseSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// True when these settings select a SQLite database kept in memory: <see cref="Type"/> is
        /// <see cref="DatabaseTypeEnum.Sqlite"/> and the data source (<see cref="ConnectionString"/> when set, otherwise
        /// <see cref="Filename"/>) is <see cref="InMemoryFilename"/>. A method rather than a property, so it is never
        /// written to a settings file or returned by <c>GET /settings</c>.
        /// </summary>
        /// <returns>True for an in-memory SQLite database.</returns>
        public bool IsInMemory()
        {
            if (Type != DatabaseTypeEnum.Sqlite) return false;
            if (String.IsNullOrWhiteSpace(ConnectionString)) return IsInMemoryDataSource(Filename);
            foreach (string part in ConnectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = part.Trim();
                if (trimmed.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase))
                    return IsInMemoryDataSource(trimmed.Substring("Data Source=".Length));
            }
            return IsInMemoryDataSource(ConnectionString);
        }

        /// <summary>
        /// True when a SQLite data source (a file name, or the value of a connection string's <c>Data Source</c>) is
        /// <see cref="InMemoryFilename"/>, ignoring case and surrounding whitespace. The one check used by
        /// <see cref="IsInMemory"/> and the SQLite driver, so both always agree.
        /// </summary>
        /// <param name="dataSource">Data source; may be null.</param>
        /// <returns>True for an in-memory data source.</returns>
        public static bool IsInMemoryDataSource(string? dataSource)
        {
            if (dataSource == null) return false;
            return String.Equals(dataSource.Trim(), InMemoryFilename, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Build connection string from settings.
        /// </summary>
        /// <returns>Connection string.</returns>
        public string BuildConnectionString()
        {
            if (!String.IsNullOrWhiteSpace(ConnectionString))
                return ConnectionString;

            switch (Type)
            {
                case DatabaseTypeEnum.Sqlite:
                    return $"Data Source={Filename}";

                case DatabaseTypeEnum.Postgres:
                    int pgPort = Port ?? 5432;
                    string pgSsl = Ssl ? "Require" : "Disable";
                    string pgTrust = TrustServerCertificate ? ";Trust Server Certificate=true" : "";
                    return $"Host={Hostname};Port={pgPort};Database={DatabaseName};Username={Username};Password={Password};SSL Mode={pgSsl}{pgTrust}";

                default:
                    throw new ArgumentException($"Unsupported database type: {Type}");
            }
        }

        #endregion
    }
}
