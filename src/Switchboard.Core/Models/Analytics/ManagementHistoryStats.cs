#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;

    /// <summary>
    /// Counts over management API history in a time window, computed in one query.
    /// </summary>
    public class ManagementHistoryStats
    {
        #region Public-Members

        /// <summary>
        /// Calls recorded.
        /// </summary>
        public long TotalRequests { get; set; } = 0;

        /// <summary>
        /// Calls with a status of 400 or more.
        /// </summary>
        public long FailedRequests { get; set; } = 0;

        /// <summary>
        /// Distinct non-null <see cref="ManagementHistoryRecord.Principal"/> values.
        /// </summary>
        public long DistinctPrincipals { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ManagementHistoryStats()
        {
        }

        #endregion
    }
}
