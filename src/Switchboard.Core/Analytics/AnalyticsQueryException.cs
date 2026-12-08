#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;

    /// <summary>
    /// Thrown when an analytics query is invalid (ANALYTICS.md, Errors): an unknown value, a value out of range, a
    /// parameter the route or the measure does not take, or a window that would return too many points. The
    /// management API returns HTTP 400 with the message, which names the parameter
    /// (<c>Invalid 'groupBy': 'foo' is not one of none, instance, ...</c>).
    /// </summary>
    public class AnalyticsQueryException : ArgumentException
    {
        #region Public-Members

        /// <summary>
        /// Name of the offending query parameter as the contract spells it (for example <c>groupBy</c>). Never null.
        /// </summary>
        public string Parameter { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="parameter">Name of the offending parameter.</param>
        /// <param name="message">Message describing the problem; it names the parameter.</param>
        public AnalyticsQueryException(string parameter, string message)
            : base(message, parameter)
        {
            Parameter = parameter ?? String.Empty;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The message without the parameter suffix that <see cref="ArgumentException"/> appends.
        /// </summary>
        /// <returns>Message.</returns>
        public string Describe()
        {
            string message = Message;
            int suffix = message.LastIndexOf(" (Parameter '", StringComparison.Ordinal);
            return suffix >= 0 ? message.Substring(0, suffix) : message;
        }

        #endregion
    }
}
