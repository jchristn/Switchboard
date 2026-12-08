#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using Switchboard.Core.Models;

    /// <summary>
    /// Enumeration query for management API history. <see cref="EnumerationQuery.CreatedAfterUtc"/> and
    /// <see cref="EnumerationQuery.CreatedBeforeUtc"/> bound the request timestamp, created orderings sort by the request
    /// timestamp, name orderings sort by the request path, and <see cref="EnumerationQuery.Search"/> matches a substring of
    /// the request path. Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class ManagementHistoryEnumerationQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Only calls by this principal: a user name or credential name (case-insensitive exact match), or
        /// <c>AdminToken</c>. Null for every caller. Query-string name: <c>user</c>.
        /// </summary>
        public string? Principal { get; set; } = null;

        /// <summary>
        /// Only calls handled by this route (exact match on <see cref="ManagementHistoryRecord.RouteTemplate"/>, for
        /// example <c>/_sb/v1.0/origins/{guid}</c>). Null for every route. Query-string name: <c>route</c>.
        /// </summary>
        public string? RouteTemplate { get; set; } = null;

        /// <summary>
        /// Only calls with this HTTP method (case-insensitive exact match). Null for every method.
        /// Query-string name: <c>method</c>.
        /// </summary>
        public string? HttpMethod { get; set; } = null;

        /// <summary>
        /// Status code filter, in the grammar of <see cref="StatusCodeFilter"/> (as for request history). Null or empty
        /// matches every status. An invalid filter is rejected (HTTP 400). Query-string name: <c>status</c>.
        /// </summary>
        public string? StatusFilter { get; set; } = null;

        /// <summary>
        /// Only successful (true) or failed (false) calls. Null for both. Query-string name: <c>success</c>.
        /// </summary>
        public bool? Success { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public ManagementHistoryEnumerationQuery()
        {
        }

        #endregion
    }
}
