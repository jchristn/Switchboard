#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// One table of the database as a storage measurement sees it.
    /// </summary>
    public sealed class StorageTableInfo
    {
        #region Public-Members

        /// <summary>
        /// Table name.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Bytes of the table with its indexes, measured (PostgreSQL <c>pg_total_relation_size</c>); null when the
        /// database cannot measure one table (bundled SQLite).
        /// </summary>
        public long? Bytes { get; set; } = null;

        /// <summary>
        /// Indexes on the table.
        /// </summary>
        public int IndexCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StorageTableInfo()
        {
        }

        #endregion
    }
}
