#nullable enable

namespace Switchboard.Core
{
    using System;

    /// <summary>
    /// Thrown when an enumeration query is invalid: a malformed or stale continuation token, an invalid status
    /// filter, or a malformed query-string parameter. The management API returns HTTP 400 with the message.
    /// </summary>
    public class EnumerationQueryException : ArgumentException
    {
        #region Public-Members

        /// <summary>
        /// Name of the offending parameter as the client sent it (for example <c>continuationToken</c>). Never null.
        /// </summary>
        public string Parameter { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="parameter">Name of the offending parameter.</param>
        /// <param name="message">Message describing the problem; it names the parameter.</param>
        public EnumerationQueryException(string parameter, string message)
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
