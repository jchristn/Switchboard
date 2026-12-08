#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The size of the whole database and its tables, as a storage measurement reads it.
    /// </summary>
    public sealed class StorageDatabaseInfo
    {
        #region Public-Members

        /// <summary>
        /// Size of the database: SQLite page count times page size, PostgreSQL <c>pg_database_size</c>.
        /// </summary>
        public long DatabaseBytes { get; set; } = 0;

        /// <summary>
        /// SQLite free pages times page size; null on PostgreSQL.
        /// </summary>
        public long? UnusedBytes { get; set; } = null;

        /// <summary>
        /// SQLite page size; null on PostgreSQL.
        /// </summary>
        public long? PageSize { get; set; } = null;

        /// <summary>
        /// Path of the SQLite main file; null on PostgreSQL and for an in-memory database.
        /// </summary>
        public string? FilePath { get; set; } = null;

        /// <summary>
        /// Every user table.
        /// </summary>
        public List<StorageTableInfo> Tables { get; set; } = new List<StorageTableInfo>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StorageDatabaseInfo()
        {
        }

        #endregion
    }
}
