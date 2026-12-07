#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Inclusive range of HTTP status codes, one term of a <see cref="StatusCodeFilter"/>. Immutable and thread-safe.
    /// </summary>
    public class StatusCodeRange
    {
        #region Public-Members

        /// <summary>
        /// Lowest matching status code (inclusive).
        /// </summary>
        public int Low { get; }

        /// <summary>
        /// Highest matching status code (inclusive). A range with <see cref="High"/> below <see cref="Low"/> matches
        /// nothing.
        /// </summary>
        public int High { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="low">Lowest matching status code (inclusive).</param>
        /// <param name="high">Highest matching status code (inclusive).</param>
        public StatusCodeRange(int low, int high)
        {
            Low = low;
            High = high;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a status code falls inside the range.
        /// </summary>
        /// <param name="statusCode">Status code.</param>
        /// <returns>True when Low &lt;= statusCode &lt;= High.</returns>
        public bool Contains(int statusCode)
        {
            return statusCode >= Low && statusCode <= High;
        }

        #endregion
    }
}
