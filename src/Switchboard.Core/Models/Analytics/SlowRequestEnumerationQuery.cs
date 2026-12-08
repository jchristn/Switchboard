#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    /// <summary>
    /// Enumeration query for slow requests (<c>/analytics/slow-requests</c>). <see cref="EnumerationQuery.CreatedAfterUtc"/>
    /// and <see cref="EnumerationQuery.CreatedBeforeUtc"/> apply to <see cref="SlowRequest.CreatedUtc"/>, created
    /// orderings sort by it (default newest first), name orderings sort by <see cref="SlowRequest.TotalMs"/>
    /// (<c>NameDescending</c> is slowest first), and <see cref="EnumerationQuery.Search"/> matches a substring of the path
    /// or the endpoint identifier. Ties break on the id. Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class SlowRequestEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only this instance (exact). Null for every instance. Query-string name: <c>instance</c>.
        /// </summary>
        public string? InstanceId { get; set; } = null;

        /// <summary>
        /// Only this listener (exact, case-insensitive). Null for every listener. Query-string name: <c>listener</c>.
        /// </summary>
        public string? ListenerId { get; set; } = null;

        /// <summary>
        /// Only these protocols: comma-separated <see cref="AnalyticsProtocolEnum"/> names (case-insensitive). An unknown
        /// value is rejected (HTTP 400). Query-string name: <c>protocol</c>.
        /// </summary>
        public string? Protocol { get; set; } = null;

        /// <summary>
        /// Only this endpoint (exact). Query-string name: <c>endpoint</c>.
        /// </summary>
        public string? EndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Only this TCP endpoint (exact). Query-string name: <c>tcpEndpoint</c>.
        /// </summary>
        public string? TcpEndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Only this origin (exact). Query-string name: <c>origin</c>.
        /// </summary>
        public string? OriginIdentifier { get; set; } = null;

        /// <summary>
        /// Only these status classes: comma-separated <see cref="StatusClassEnum"/> names (case-insensitive). An unknown
        /// value is rejected (HTTP 400). Query-string name: <c>statusClass</c>.
        /// </summary>
        public string? StatusClass { get; set; } = null;

        /// <summary>
        /// Only these response sources: comma-separated <see cref="ResponseSourceEnum"/> names (case-insensitive). Matches
        /// HTTP records only. An unknown value is rejected (HTTP 400). Query-string name: <c>source</c>.
        /// </summary>
        public string? Source { get; set; } = null;

        /// <summary>
        /// Leave out these status codes: comma-separated integers from 400 to 599. Anything else is rejected (HTTP 400).
        /// Query-string name: <c>excludeStatus</c>.
        /// </summary>
        public string? ExcludeStatus { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SlowRequestEnumerationQuery()
        {
        }

        #endregion
    }
}
