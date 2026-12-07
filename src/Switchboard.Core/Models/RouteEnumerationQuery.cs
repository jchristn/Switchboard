#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Enumeration query for endpoint routes. <see cref="EnumerationQuery.Search"/> matches the URL pattern; name ordering sorts by the URL pattern.
    /// Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class RouteEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only records of this endpoint (exact match on the endpoint identifier). Null for every endpoint.
        /// Query-string name: <c>endpoint</c>.
        /// </summary>
        public string? EndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Only records with this HTTP method (case-insensitive exact match). Null for every method.
        /// Query-string name: <c>method</c>.
        /// </summary>
        public string? HttpMethod { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public RouteEnumerationQuery()
        {
        }

        #endregion
    }
}
