#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    /// <summary>
    /// Enumeration query for the TCP connections open on this instance (<c>/tcp-sessions/active</c>).
    /// <see cref="EnumerationQuery.CreatedAfterUtc"/> and <see cref="EnumerationQuery.CreatedBeforeUtc"/> apply to
    /// <see cref="TcpActiveSession.ConnectedUtc"/>, created orderings sort by it, name orderings sort by the client
    /// address, and <see cref="EnumerationQuery.Search"/> matches a substring of the client address or the SNI host name.
    /// Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class TcpActiveSessionEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only connections accepted on this TCP listener (exact match, case-insensitive). Null for every listener.
        /// Query-string name: <c>listener</c>.
        /// </summary>
        public string? ListenerId { get; set; } = null;

        /// <summary>
        /// Only connections of this TCP endpoint (exact match). Null for every endpoint. Query-string name:
        /// <c>tcpEndpoint</c>.
        /// </summary>
        public string? TcpEndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Only connections relayed to this origin (exact match). Null for every origin. Query-string name:
        /// <c>origin</c>.
        /// </summary>
        public string? OriginIdentifier { get; set; } = null;

        /// <summary>
        /// Only connections from this client address (exact match). Null for every client. Query-string name:
        /// <c>clientIp</c>.
        /// </summary>
        public string? ClientIp { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public TcpActiveSessionEnumerationQuery()
        {
        }

        #endregion
    }
}
