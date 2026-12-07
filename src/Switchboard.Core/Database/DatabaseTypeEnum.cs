#nullable enable

namespace Switchboard.Core.Database
{
    /// <summary>
    /// Supported database types: SQLite and PostgreSQL. MySQL and SQL Server were removed in v6.0.0. The numeric
    /// values are kept from earlier versions so that a configuration that stores the type as a number still loads.
    /// </summary>
    public enum DatabaseTypeEnum
    {
        /// <summary>
        /// SQLite database. The default.
        /// </summary>
        Sqlite = 0,

        /// <summary>
        /// PostgreSQL database.
        /// </summary>
        Postgres = 2
    }
}
