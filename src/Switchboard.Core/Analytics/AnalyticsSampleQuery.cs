#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Which gauge sample rows to read: a tier, a window of bucket starts, the gauges, and filters. Following
    /// ANALYTICS.md (<c>GET /analytics/gauges</c>), a dimension filter narrows only the gauges that have that dimension,
    /// and the instance filter narrows only <c>Instance</c> scope gauges. Null or empty lists do not filter. Not
    /// thread-safe.
    /// </summary>
    public sealed class AnalyticsSampleQuery
    {
        #region Public-Members

        /// <summary>
        /// Tier: 1, 15, 60, or 360 minutes.
        /// </summary>
        public int BucketMinutes { get; set; } = 1;

        /// <summary>
        /// Inclusive window start (bucket start), UTC.
        /// </summary>
        public DateTime FromUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Exclusive window end (bucket start), UTC.
        /// </summary>
        public DateTime ToUtc { get; set; } = DateTime.MaxValue;

        /// <summary>
        /// Gauge names (catalog spelling).
        /// </summary>
        public List<string>? Gauges { get; set; } = null;

        /// <summary>
        /// Instance identifiers; narrows <c>Instance</c> scope gauges only.
        /// </summary>
        public List<string>? Instances { get; set; } = null;

        /// <summary>
        /// Listener identifiers.
        /// </summary>
        public List<string>? Listeners { get; set; } = null;

        /// <summary>
        /// Protocol names.
        /// </summary>
        public List<string>? Protocols { get; set; } = null;

        /// <summary>
        /// Endpoint identifiers.
        /// </summary>
        public List<string>? Endpoints { get; set; } = null;

        /// <summary>
        /// Origin identifiers.
        /// </summary>
        public List<string>? Origins { get; set; } = null;

        /// <summary>
        /// Certificate names.
        /// </summary>
        public List<string>? Certificates { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSampleQuery()
        {
        }

        #endregion
    }
}
