#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Thrown by <see cref="ClientBodyContent"/> when a streamed request body passes the endpoint's
    /// <c>MaxRequestBodySize</c>.
    /// </summary>
    public sealed class RequestBodyTooLargeException : Exception
    {
        #region Public-Members

        /// <summary>
        /// The limit, in bytes.
        /// </summary>
        public long MaxBytes { get; }

        /// <summary>
        /// Bytes read when the limit was passed.
        /// </summary>
        public long BytesRead { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxBytes">The limit, in bytes.</param>
        /// <param name="bytesRead">Bytes read when the limit was passed.</param>
        public RequestBodyTooLargeException(long maxBytes, long bytesRead)
            : base("The request body passed the endpoint's limit of " + maxBytes + " bytes (" + bytesRead + " bytes read)")
        {
            MaxBytes = maxBytes;
            BytesRead = bytesRead;
        }

        #endregion
    }
}
