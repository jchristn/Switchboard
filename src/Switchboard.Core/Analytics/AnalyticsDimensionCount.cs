#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The counts of one dimension value (ANALYTICS.md, <c>GET /analytics/breakdown</c>): requests, and the requests
    /// by status class. Counts stored before status was kept per value have a total and zero in every class. Not
    /// thread-safe.
    /// </summary>
    public sealed class AnalyticsDimensionCount
    {
        #region Public-Members

        /// <summary>
        /// Requests counted.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Requests of status class <see cref="StatusClassEnum.Success"/>.
        /// </summary>
        public long SuccessCount { get; set; } = 0;

        /// <summary>
        /// Requests of status class <see cref="StatusClassEnum.ClientError"/>.
        /// </summary>
        public long ClientErrorCount { get; set; } = 0;

        /// <summary>
        /// Requests of status class <see cref="StatusClassEnum.ServerError"/>.
        /// </summary>
        public long ServerErrorCount { get; set; } = 0;

        /// <summary>
        /// Client and server errors.
        /// </summary>
        public long ErrorCount
        {
            get { return ClientErrorCount + ServerErrorCount; }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with all counts zero.
        /// </summary>
        public AnalyticsDimensionCount()
        {
        }

        /// <summary>
        /// Instantiate with the given counts.
        /// </summary>
        /// <param name="count">Requests.</param>
        /// <param name="success">Successful requests.</param>
        /// <param name="clientError">Client errors.</param>
        /// <param name="serverError">Server errors.</param>
        public AnalyticsDimensionCount(long count, long success, long clientError, long serverError)
        {
            Count = count;
            SuccessCount = success;
            ClientErrorCount = clientError;
            ServerErrorCount = serverError;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add counts.
        /// </summary>
        /// <param name="count">Requests.</param>
        /// <param name="success">Successful requests.</param>
        /// <param name="clientError">Client errors.</param>
        /// <param name="serverError">Server errors.</param>
        public void Add(long count, long success, long clientError, long serverError)
        {
            Count += count;
            SuccessCount += success;
            ClientErrorCount += clientError;
            ServerErrorCount += serverError;
        }

        /// <summary>
        /// Add another value's counts.
        /// </summary>
        /// <param name="other">Counts to add.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="other"/> is null.</exception>
        public void Add(AnalyticsDimensionCount other)
        {
            ArgumentNullException.ThrowIfNull(other);
            Add(other.Count, other.SuccessCount, other.ClientErrorCount, other.ServerErrorCount);
        }

        #endregion
    }
}
