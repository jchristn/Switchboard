#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Enumeration query for request history. <see cref="EnumerationQuery.CreatedAfterUtc"/> and <see cref="EnumerationQuery.CreatedBeforeUtc"/> apply to the request timestamp, created orderings sort by the request timestamp, name ordering sorts by the request path, and <see cref="EnumerationQuery.Search"/> matches a substring of the request path.
    /// Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class RequestHistoryEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only records of this endpoint (exact match on the endpoint identifier). Null for every endpoint.
        /// Query-string name: <c>endpoint</c>.
        /// </summary>
        public string? EndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Only records of this origin (exact match on the origin identifier). Null for every origin.
        /// Query-string name: <c>origin</c>.
        /// </summary>
        public string? OriginIdentifier { get; set; } = null;

        /// <summary>
        /// Only records of the endpoint with this deterministic GUID; the server resolves it to the endpoint
        /// identifier. An unknown GUID matches nothing. Null for every endpoint. Query-string name: <c>endpointGuid</c>.
        /// </summary>
        public Guid? EndpointGUID { get; set; } = null;

        /// <summary>
        /// Only records of the origin with this deterministic GUID; the server resolves it to the origin identifier.
        /// An unknown GUID matches nothing. Null for every origin. Query-string name: <c>originGuid</c>.
        /// </summary>
        public Guid? OriginGUID { get; set; } = null;

        /// <summary>
        /// Only records received on this HTTP listener (exact match on the listener identifier). Null for every
        /// listener. Records written before v7 have no listener and match only when this is null. Query-string name:
        /// <c>listener</c>.
        /// </summary>
        public string? ListenerId { get; set; } = null;

        /// <summary>
        /// Only records with this HTTP method (case-insensitive exact match). Null for every method.
        /// Query-string name: <c>method</c>.
        /// </summary>
        public string? HttpMethod { get; set; } = null;

        /// <summary>
        /// Status code filter, in the grammar of <see cref="StatusCodeFilter"/>: comma-separated exact codes
        /// (<c>200</c>), inclusive ranges (<c>403-429</c>), classes (<c>4xx</c>), comparisons that AND together
        /// into one range (<c>&gt;=200,&lt;300</c>), and exclusions (<c>!2xx</c>, <c>!404</c>). Null or empty
        /// matches every status. An invalid filter is rejected (HTTP 400). Query-string name: <c>status</c>.
        /// </summary>
        public string? StatusFilter { get; set; } = null;

        /// <summary>
        /// Only successful (true) or failed (false) requests. Null for both. Query-string name: <c>success</c>.
        /// </summary>
        public bool? Success { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public RequestHistoryEnumerationQuery()
        {
        }

        #endregion
    }
}
