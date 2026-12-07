#nullable enable

namespace Switchboard.Core.Acme
{
    using System;

    /// <summary>
    /// An ACME operation failed: the service returned an error (an RFC 7807 problem document), a challenge was not
    /// validated, or the order did not finish in time.
    /// </summary>
    public sealed class AcmeException : Exception
    {
        #region Public-Members

        /// <summary>
        /// The problem type URN the service returned (for example <c>urn:ietf:params:acme:error:rateLimited</c>), or null.
        /// </summary>
        public string? ProblemType { get; }

        /// <summary>
        /// HTTP status of the response that failed, or 0 when the failure was not an HTTP response.
        /// </summary>
        public int StatusCode { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="problemType">Problem type URN, or null.</param>
        /// <param name="statusCode">HTTP status, or 0.</param>
        /// <param name="inner">Inner exception, or null.</param>
        public AcmeException(string message, string? problemType = null, int statusCode = 0, Exception? inner = null)
            : base(message, inner)
        {
            ProblemType = problemType;
            StatusCode = statusCode;
        }

        #endregion
    }
}
