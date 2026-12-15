#nullable enable

namespace Switchboard.Core.Database
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Supported database types: SQLite and PostgreSQL. MySQL and SQL Server were removed in v6.0.0. Serialized by name
    /// (<c>"Sqlite"</c>, <c>"Postgres"</c>) in the settings file and the management API (7.4.0; the API used the number
    /// before). The numeric values are kept from earlier versions, and a number is still accepted on input, so a
    /// configuration or a request that stores the type as a number still loads.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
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
