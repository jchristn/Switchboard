#nullable enable

namespace Switchboard.Core.Dns
{
    using System;

    /// <summary>
    /// Thrown when a DNS message cannot be built (an invalid name) or parsed (truncated, malformed, or a compression loop).
    /// </summary>
    public class DnsFormatException : Exception
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public DnsFormatException()
        {
        }

        /// <summary>
        /// Instantiate with a message.
        /// </summary>
        /// <param name="message">Message.</param>
        public DnsFormatException(string message) : base(message)
        {
        }

        /// <summary>
        /// Instantiate with a message and the exception that caused it.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="inner">Inner exception.</param>
        public DnsFormatException(string message, Exception inner) : base(message, inner)
        {
        }

        #endregion
    }
}
