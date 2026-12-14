#nullable enable

namespace Switchboard.Core.Acme
{
    using System;

    /// <summary>
    /// A DNS provider could not publish or remove an ACME DNS-01 challenge record (7.4.0). The message says why and never
    /// contains credentials.
    /// </summary>
    public sealed class DnsProviderException : Exception
    {
        #region Public-Members

        /// <summary>
        /// HTTP status of the provider API's answer, or 0 when the failure was not an HTTP answer.
        /// </summary>
        public int StatusCode { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="statusCode">HTTP status, or 0.</param>
        /// <param name="inner">Inner exception, or null.</param>
        public DnsProviderException(string message, int statusCode = 0, Exception? inner = null)
            : base(message, inner)
        {
            StatusCode = statusCode;
        }

        #endregion
    }
}
