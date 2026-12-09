#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;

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

        /// <summary>
        /// Only records carrying every one of these tags (<see cref="RequestHistory.Tags"/>, set by the decision hook). A
        /// value matches exactly; a null value matches a record that has the key with any value. At most 8 entries
        /// (<see cref="MaxTagFilters"/>); keys follow the tag key rules and values are at most 128 characters, and an
        /// invalid filter is rejected (HTTP 400). Null or empty for every record. Query-string name: <c>tags</c>, as
        /// comma-separated <c>key:value</c> terms (<c>tenant:acme,plan:pro</c>), where a term without a colon is a key
        /// with any value; a value containing a comma needs the JSON body of <c>POST /history/enumerate</c>.
        /// </summary>
        public Dictionary<string, string?>? Tags { get; set; } = null;

        /// <summary>
        /// Most entries in <see cref="Tags"/>.
        /// </summary>
        public const int MaxTagFilters = 8;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public RequestHistoryEnumerationQuery()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse the query-string form of <see cref="Tags"/>: comma-separated <c>key:value</c> terms, where a term without
        /// a colon is a key with any value. Empty terms are skipped.
        /// </summary>
        /// <param name="value">Query-string value; null or empty parses to null.</param>
        /// <param name="tags">The parsed filter; null when there are no terms.</param>
        /// <param name="error">Why the value is invalid; null when it is valid.</param>
        /// <returns>True when the value is valid.</returns>
        public static bool TryParseTags(string? value, out Dictionary<string, string?>? tags, out string? error)
        {
            tags = null;
            error = null;
            if (String.IsNullOrWhiteSpace(value)) return true;

            Dictionary<string, string?> parsed = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (string raw in value.Split(','))
            {
                string term = raw.Trim();
                if (term.Length == 0) continue;
                int colon = term.IndexOf(':');
                string key = colon < 0 ? term : term.Substring(0, colon).Trim();
                string? tagValue = colon < 0 ? null : term.Substring(colon + 1);
                parsed[key] = tagValue;
            }

            error = ValidateTags(parsed);
            if (error != null) return false;
            tags = parsed.Count == 0 ? null : parsed;
            return true;
        }

        /// <summary>
        /// Check a <see cref="Tags"/> filter: at most <see cref="MaxTagFilters"/> entries, valid keys, and values of at
        /// most 128 characters.
        /// </summary>
        /// <param name="tags">Filter; null is valid.</param>
        /// <returns>Why the filter is invalid, or null when it is valid. Never contains the values.</returns>
        public static string? ValidateTags(Dictionary<string, string?>? tags)
        {
            if (tags == null) return null;
            if (tags.Count > MaxTagFilters) return "Invalid 'tags' filter: at most " + MaxTagFilters + " tags can be matched.";
            foreach (KeyValuePair<string, string?> kvp in tags)
            {
                if (!GatewayDecision.IsValidHistoryTagKey(kvp.Key))
                    return "Invalid 'tags' filter: keys are 1 to " + GatewayDecision.MaxHistoryTagKeyLength + " letters, digits, '_', '.', or '-'.";
                if (kvp.Value != null && kvp.Value.Length > GatewayDecision.MaxHistoryTagValueLength)
                    return "Invalid 'tags' filter: values are at most " + GatewayDecision.MaxHistoryTagValueLength + " characters.";
            }
            return null;
        }

        #endregion
    }
}
