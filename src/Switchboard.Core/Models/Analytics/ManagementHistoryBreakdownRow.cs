#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;

    /// <summary>
    /// One row of the management API usage breakdown (<c>GET /management-history/breakdown</c>): the calls of one route
    /// group, route, or principal in the window.
    /// </summary>
    public class ManagementHistoryBreakdownRow
    {
        #region Public-Members

        /// <summary>
        /// The value grouped by: a route group (<c>origins</c>), a route template, or a principal; <c>(none)</c> for
        /// unauthenticated calls, <c>(unmatched)</c> for paths no route matched, <c>(other)</c> for the rows past
        /// <c>top</c>.
        /// </summary>
        public string Key { get; set; } = "(none)";

        /// <summary>
        /// Calls.
        /// </summary>
        public long Total { get; set; } = 0;

        /// <summary>
        /// Calls with a status below 400.
        /// </summary>
        public long Success { get; set; } = 0;

        /// <summary>
        /// Calls with a status of 400 or more.
        /// </summary>
        public long Failure { get; set; } = 0;

        /// <summary>
        /// Average duration in milliseconds, rounded to two decimals; 0 when there are no calls.
        /// </summary>
        public double AvgDurationMs { get; set; } = 0;

        /// <summary>
        /// The latest call in the window (UTC); null when there are none.
        /// </summary>
        public DateTime? LastUtc { get; set; } = null;

        #endregion
    }
}
