#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;

    /// <summary>
    /// A DNS query or update failed: the server did not answer, the answer was malformed, or it refused.
    /// </summary>
    internal sealed class DnsQueryException : Exception
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="inner">Inner exception, or null.</param>
        public DnsQueryException(string message, Exception? inner = null)
            : base(message, inner)
        {
        }
    }
}
