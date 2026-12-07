#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using Switchboard.Core;

    /// <summary>
    /// Paging, ordering, and filtering for any operation that returns more than one record.
    /// Resources with typed filters use a subclass (for example <see cref="RouteEnumerationQuery"/>).
    /// Not thread-safe; use one instance per enumeration.
    /// </summary>
    public class EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Maximum records to return in this page. Minimum 1, maximum 1000, default 100. Values outside the range
        /// are clamped in the setter; there is no value that returns every record.
        /// </summary>
        public int MaxResults
        {
            get
            {
                return _MaxResults;
            }
            set
            {
                _MaxResults = Math.Clamp(value, MinimumMaxResults, MaximumMaxResults);
            }
        }

        /// <summary>
        /// Records to skip before the page starts. Minimum 0 (negative values become 0), default 0. Ignored when a
        /// continuation token is supplied.
        /// </summary>
        public int Skip
        {
            get
            {
                return _Skip;
            }
            set
            {
                _Skip = value < 0 ? 0 : value;
            }
        }

        /// <summary>
        /// Continuation token from the previous page's result. Null for the first page. Opaque to clients: copy it
        /// from <see cref="EnumerationResult{T}.ContinuationToken"/> into the next query.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// Result ordering. Default <see cref="EnumerationOrderEnum.CreatedDescending"/>.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public EnumerationOrderEnum Ordering { get; set; } = EnumerationOrderEnum.CreatedDescending;

        /// <summary>
        /// Only records created at or after this UTC time (the request timestamp for history). Null for no lower
        /// bound. Ignored for resources without a creation timestamp (routes, mappings, rewrites, headers, origin
        /// health).
        /// </summary>
        public DateTime? CreatedAfterUtc { get; set; } = null;

        /// <summary>
        /// Only records created before this UTC time (the request timestamp for history). Null for no upper bound.
        /// Ignored for resources without a creation timestamp (routes, mappings, rewrites, headers, origin health).
        /// </summary>
        public DateTime? CreatedBeforeUtc { get; set; } = null;

        /// <summary>
        /// Case-insensitive substring filter on the resource's name or other primary text fields. Null or empty
        /// matches everything.
        /// </summary>
        public string? Search { get; set; } = null;

        /// <summary>
        /// Smallest accepted <see cref="MaxResults"/>.
        /// </summary>
        public const int MinimumMaxResults = 1;

        /// <summary>
        /// Largest accepted <see cref="MaxResults"/>.
        /// </summary>
        public const int MaximumMaxResults = 1000;

        /// <summary>
        /// Default <see cref="MaxResults"/>.
        /// </summary>
        public const int DefaultMaxResults = 100;

        #endregion

        #region Private-Members

        private int _MaxResults = DefaultMaxResults;
        private int _Skip = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public EnumerationQuery()
        {
        }

        #endregion
    }
}
