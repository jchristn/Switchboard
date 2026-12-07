#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Thrown when an origin's TLS settings name a certificate file that cannot be read.
    /// </summary>
    public sealed class OriginTlsException : Exception
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="inner">Inner exception, or null.</param>
        public OriginTlsException(string message, Exception? inner) : base(message, inner)
        {
        }
    }
}
