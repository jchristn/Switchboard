#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One page of records from an enumeration. <see cref="Objects"/> is always serialized last so a reader sees
    /// the paging state before the data. Not thread-safe.
    /// </summary>
    /// <typeparam name="T">Record type.</typeparam>
    public class EnumerationResult<T>
    {
        #region Public-Members

        /// <summary>
        /// Whether the enumeration succeeded. Default true.
        /// </summary>
        [JsonPropertyOrder(0)]
        public bool Success { get; set; } = true;

        /// <summary>
        /// Effective page size after server clamping (1 to 1000).
        /// </summary>
        [JsonPropertyOrder(1)]
        public int MaxResults { get; set; } = EnumerationQuery.DefaultMaxResults;

        /// <summary>
        /// Records skipped before this page. 0 when the page was requested with a continuation token.
        /// </summary>
        [JsonPropertyOrder(2)]
        public int Skip { get; set; } = 0;

        /// <summary>
        /// Token to pass in the next query to continue after this page. Null when <see cref="EndOfResults"/> is
        /// true. Always serialized, as null when absent.
        /// </summary>
        [JsonPropertyOrder(3)]
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// Whether this is the last page.
        /// </summary>
        [JsonPropertyOrder(4)]
        public bool EndOfResults { get; set; } = true;

        /// <summary>
        /// Total records matching the query's filters (independent of paging).
        /// </summary>
        [JsonPropertyOrder(5)]
        public long TotalRecords { get; set; } = 0;

        /// <summary>
        /// Matching records remaining after this page. When a continuation token was used, this counts the
        /// matching records after the last record on this page.
        /// </summary>
        [JsonPropertyOrder(6)]
        public long RecordsRemaining { get; set; } = 0;

        /// <summary>
        /// Server time spent producing this page, in milliseconds.
        /// </summary>
        [JsonPropertyOrder(7)]
        public double TotalMs { get; set; } = 0;

        /// <summary>
        /// Records in this page. Never more than <see cref="MaxResults"/>. Never null.
        /// </summary>
        [JsonPropertyOrder(999)]
        public List<T> Objects
        {
            get
            {
                return _Objects;
            }
            set
            {
                _Objects = value ?? new List<T>();
            }
        }

        #endregion

        #region Private-Members

        private List<T> _Objects = new List<T>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty, successful result.
        /// </summary>
        public EnumerationResult()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build a page from a query, the total matching count, and the page contents (offset paging).
        /// </summary>
        /// <param name="query">Query that produced the page.</param>
        /// <param name="totalRecords">Total records matching the query's filters.</param>
        /// <param name="objects">Page contents. Null is treated as empty.</param>
        /// <param name="continuationToken">Token for the next page, or null at the end.</param>
        /// <returns>Result.</returns>
        /// <exception cref="ArgumentNullException">Thrown when query is null.</exception>
        public static EnumerationResult<T> Build(EnumerationQuery query, long totalRecords, List<T> objects, string? continuationToken)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            List<T> page = objects ?? new List<T>();
            long remaining = totalRecords - ((long)query.Skip + page.Count);
            if (remaining < 0) remaining = 0;

            EnumerationResult<T> result = new EnumerationResult<T>();
            result.MaxResults = query.MaxResults;
            result.Skip = query.Skip;
            result.TotalRecords = totalRecords;
            result.RecordsRemaining = remaining;
            result.EndOfResults = remaining <= 0;
            result.ContinuationToken = result.EndOfResults ? null : continuationToken;
            result.Objects = page;
            return result;
        }

        /// <summary>
        /// Build a page whose remaining count was computed by the caller (keyset paging with a continuation token).
        /// </summary>
        /// <param name="query">Query that produced the page.</param>
        /// <param name="skip">Records skipped before this page (0 for keyset paging).</param>
        /// <param name="totalRecords">Total records matching the query's filters.</param>
        /// <param name="recordsRemaining">Matching records after the last record on this page.</param>
        /// <param name="objects">Page contents. Null is treated as empty.</param>
        /// <param name="continuationToken">Token for the next page, or null at the end.</param>
        /// <returns>Result.</returns>
        /// <exception cref="ArgumentNullException">Thrown when query is null.</exception>
        public static EnumerationResult<T> Build(EnumerationQuery query, int skip, long totalRecords, long recordsRemaining, List<T> objects, string? continuationToken)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            if (recordsRemaining < 0) recordsRemaining = 0;

            EnumerationResult<T> result = new EnumerationResult<T>();
            result.MaxResults = query.MaxResults;
            result.Skip = skip < 0 ? 0 : skip;
            result.TotalRecords = totalRecords;
            result.RecordsRemaining = recordsRemaining;
            result.EndOfResults = recordsRemaining <= 0;
            result.ContinuationToken = result.EndOfResults ? null : continuationToken;
            result.Objects = objects ?? new List<T>();
            return result;
        }

        #endregion
    }
}
