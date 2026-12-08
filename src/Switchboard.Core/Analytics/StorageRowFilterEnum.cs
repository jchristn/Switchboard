namespace Switchboard.Core.Analytics
{
    /// <summary>
    /// An extra filter of a storage row count (<see cref="StorageRowQuery"/>), from a fixed set so no caller text
    /// reaches the SQL.
    /// </summary>
    public enum StorageRowFilterEnum
    {
        /// <summary>
        /// No extra filter.
        /// </summary>
        None,

        /// <summary>
        /// Dimension count rows of the client kinds (<c>ClientIp</c>, <c>UserAgent</c>, <c>Credential</c>); for
        /// <c>analytics_dimension_counts</c> only.
        /// </summary>
        ClientDimensions,

        /// <summary>
        /// Request history rows with a status from 400 to 599; for <c>request_history</c> only.
        /// </summary>
        HistoryErrors
    }
}
