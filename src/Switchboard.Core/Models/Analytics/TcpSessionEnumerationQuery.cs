#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;

    /// <summary>
    /// Enumeration query for TCP session history (<c>/tcp-sessions</c>). <see cref="EnumerationQuery.CreatedAfterUtc"/>
    /// and <see cref="EnumerationQuery.CreatedBeforeUtc"/> apply to <see cref="TcpSessionRecord.ClosedUtc"/>, created
    /// orderings sort by it, name orderings sort by the client address, and <see cref="EnumerationQuery.Search"/> matches
    /// a substring of the client address or the SNI host name. Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class TcpSessionEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only sessions accepted on this TCP listener (exact match, case-insensitive). Null for every listener.
        /// Query-string name: <c>listener</c>.
        /// </summary>
        public string? ListenerId { get; set; } = null;

        /// <summary>
        /// Only sessions of this TCP endpoint (exact match on the identifier). Null for every endpoint. Query-string name:
        /// <c>tcpEndpoint</c>.
        /// </summary>
        public string? TcpEndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Only sessions served by this origin (exact match on the identifier). Null for every origin. Query-string name:
        /// <c>origin</c>.
        /// </summary>
        public string? OriginIdentifier { get; set; } = null;

        /// <summary>
        /// Only sessions from this client address (exact match). Null for every client. Query-string name:
        /// <c>clientIp</c>.
        /// </summary>
        public string? ClientIp { get; set; } = null;

        /// <summary>
        /// Only sessions that ended for one of these reasons: comma-separated <see cref="TcpCloseReasonEnum"/> names
        /// (case-insensitive). Null or empty for every reason. An unknown reason is rejected (HTTP 400). Query-string
        /// name: <c>closeReason</c>.
        /// </summary>
        public string? CloseReason { get; set; } = null;

        /// <summary>
        /// Only sessions in one of these outcome groups: comma-separated <see cref="TcpOutcomeEnum"/> names
        /// (case-insensitive). Null or empty for every outcome. An unknown outcome is rejected (HTTP 400). Query-string
        /// name: <c>outcome</c>.
        /// </summary>
        public string? Outcome { get; set; } = null;

        /// <summary>
        /// Only sessions whose <see cref="TcpSessionRecord.DurationMs"/> is at least this. Null for any duration. A
        /// negative value is rejected (HTTP 400). Query-string name: <c>minDurationMs</c>.
        /// </summary>
        public double? MinDurationMs { get; set; } = null;

        /// <summary>
        /// Only sessions whose <see cref="TcpSessionRecord.BytesFromClient"/> plus
        /// <see cref="TcpSessionRecord.BytesToClient"/> is at least this. Null for any size. A negative value is rejected
        /// (HTTP 400). Query-string name: <c>minBytes</c>.
        /// </summary>
        public long? MinBytes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public TcpSessionEnumerationQuery()
        {
        }

        #endregion
    }
}
