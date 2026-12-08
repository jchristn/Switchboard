#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A read of stored analytics buckets: one tier, a half-open window of bucket starts, and optional filters pushed
    /// down to the database. A null or empty filter list matches everything; a non-empty list matches any of its
    /// values exactly. Filters on series dimensions apply to series rows; setup rows are filtered by the dimensions
    /// they have (listener, TCP endpoint, origin), and counter rows by theirs.
    /// </summary>
    public sealed class AnalyticsBucketQuery
    {
        #region Public-Members

        /// <summary>
        /// Tier: bucket width in minutes (1, 15, 60, or 360).
        /// </summary>
        public int BucketMinutes { get; set; } = 1;

        /// <summary>
        /// First bucket start included, UTC.
        /// </summary>
        public DateTime FromUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Bucket starts before this are included, UTC.
        /// </summary>
        public DateTime ToUtc { get; set; } = DateTime.MaxValue;

        /// <summary>
        /// Instances to include.
        /// </summary>
        public List<string>? Instances { get; set; } = null;

        /// <summary>
        /// Listeners to include.
        /// </summary>
        public List<string>? Listeners { get; set; } = null;

        /// <summary>
        /// HTTP endpoints to include.
        /// </summary>
        public List<string>? Endpoints { get; set; } = null;

        /// <summary>
        /// TCP endpoints to include.
        /// </summary>
        public List<string>? TcpEndpoints { get; set; } = null;

        /// <summary>
        /// Origins to include.
        /// </summary>
        public List<string>? Origins { get; set; } = null;

        /// <summary>
        /// Protocols to include (series rows only), by enum name.
        /// </summary>
        public List<string>? Protocols { get; set; } = null;

        /// <summary>
        /// Read series rows. Default true.
        /// </summary>
        public bool IncludeSeries { get; set; } = true;

        /// <summary>
        /// Read setup rows. Default true.
        /// </summary>
        public bool IncludeSetup { get; set; } = true;

        /// <summary>
        /// Read counter rows. Default true.
        /// </summary>
        public bool IncludeCounters { get; set; } = true;

        /// <summary>
        /// Read dimension count rows. Default true.
        /// </summary>
        public bool IncludeDimensions { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a query that reads every row.
        /// </summary>
        public AnalyticsBucketQuery()
        {
        }

        #endregion
    }
}
