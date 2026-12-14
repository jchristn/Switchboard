#nullable enable

namespace Switchboard.Core.Dns
{
    using System;

    /// <summary>
    /// Thrown by <see cref="DnsClient"/> when no DNS server gave a usable answer: every server timed out, failed, refused
    /// the query, or answered with an error other than "no such name".
    /// </summary>
    public class DnsQueryException : Exception
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public DnsQueryException()
        {
        }

        /// <summary>
        /// Instantiate with a message.
        /// </summary>
        /// <param name="message">Message.</param>
        public DnsQueryException(string message) : base(message)
        {
        }

        /// <summary>
        /// Instantiate with a message and the exception that caused it.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="inner">Inner exception.</param>
        public DnsQueryException(string message, Exception inner) : base(message, inner)
        {
        }

        #endregion
    }
}
