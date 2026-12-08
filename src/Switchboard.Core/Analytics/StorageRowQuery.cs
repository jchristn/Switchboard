#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// Which rows of one table a storage measurement counts, samples, or dates (<c>GET /analytics/storage</c>). The
    /// table and time column must be one of the known pairs (<see cref="IsKnown"/>); the driver refuses anything else.
    /// Not thread-safe.
    /// </summary>
    public sealed class StorageRowQuery
    {
        #region Public-Members

        /// <summary>
        /// Table name.
        /// </summary>
        public string Table { get; set; } = "";

        /// <summary>
        /// Time column the window applies to; null counts the whole table (the window is then ignored).
        /// </summary>
        public string? TimeColumn { get; set; } = null;

        /// <summary>
        /// Tier filter for the bucketed analytics tables (<c>bucket_minutes</c>); null for none.
        /// </summary>
        public int? BucketMinutes { get; set; } = null;

        /// <summary>
        /// Inclusive window start, UTC; null for no lower bound.
        /// </summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>
        /// Exclusive window end, UTC; null for no upper bound.
        /// </summary>
        public DateTime? ToUtc { get; set; } = null;

        /// <summary>
        /// Extra filter.
        /// </summary>
        public StorageRowFilterEnum Filter { get; set; } = StorageRowFilterEnum.None;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StorageRowQuery()
        {
        }

        /// <summary>
        /// Instantiate for a table and time column.
        /// </summary>
        /// <param name="table">Table name.</param>
        /// <param name="timeColumn">Time column; may be null.</param>
        /// <param name="bucketMinutes">Tier filter; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when table is null or empty.</exception>
        public StorageRowQuery(string table, string? timeColumn, int? bucketMinutes)
        {
            if (String.IsNullOrEmpty(table)) throw new ArgumentNullException(nameof(table));
            Table = table;
            TimeColumn = timeColumn;
            BucketMinutes = bucketMinutes;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A copy with another window.
        /// </summary>
        /// <param name="fromUtc">Inclusive start; may be null.</param>
        /// <param name="toUtc">Exclusive end; may be null.</param>
        /// <returns>Copy.</returns>
        public StorageRowQuery Window(DateTime? fromUtc, DateTime? toUtc)
        {
            return new StorageRowQuery
            {
                Table = Table,
                TimeColumn = TimeColumn,
                BucketMinutes = BucketMinutes,
                FromUtc = fromUtc,
                ToUtc = toUtc,
                Filter = Filter
            };
        }

        /// <summary>
        /// A copy with another filter.
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <returns>Copy.</returns>
        public StorageRowQuery WithFilter(StorageRowFilterEnum filter)
        {
            StorageRowQuery copy = Window(FromUtc, ToUtc);
            copy.Filter = filter;
            return copy;
        }

        /// <summary>
        /// Whether a table name is a plain lowercase identifier, safe to place in SQL.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when it is.</returns>
        public static bool IsIdentifier(string? name)
        {
            if (String.IsNullOrEmpty(name) || name.Length > 63) return false;
            foreach (char c in name)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_')) return false;
            }
            return true;
        }

        /// <summary>
        /// Whether this query's table, time column, and filter are a combination a driver accepts.
        /// </summary>
        /// <returns>True when known.</returns>
        public bool IsKnown()
        {
            if (!IsIdentifier(Table)) return false;
            if (TimeColumn != null && !IsIdentifier(TimeColumn)) return false;
            if (BucketMinutes.HasValue && !AnalyticsTiers.IsTier(BucketMinutes.Value)) return false;
            if (Filter == StorageRowFilterEnum.ClientDimensions && Table != "analytics_dimension_counts") return false;
            if (Filter == StorageRowFilterEnum.HistoryErrors && Table != "request_history") return false;
            return true;
        }

        #endregion
    }
}
