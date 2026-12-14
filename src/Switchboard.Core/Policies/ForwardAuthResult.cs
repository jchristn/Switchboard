#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Specialized;

    /// <summary>
    /// Result of a forward authentication check (<see cref="ForwardAuthenticator"/>).
    /// </summary>
    public class ForwardAuthResult
    {
        #region Public-Members

        /// <summary>
        /// Outcome.
        /// </summary>
        public ForwardAuthOutcomeEnum Outcome { get; set; } = ForwardAuthOutcomeEnum.Unavailable;

        /// <summary>
        /// Status the service answered with; 0 when it did not answer.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// For <see cref="ForwardAuthOutcomeEnum.Denied"/>: the service's body, at most
        /// <see cref="ForwardAuthenticator.MaxRelayedBodyBytes"/> bytes. Empty otherwise. Never null.
        /// </summary>
        public byte[] Body
        {
            get => _Body;
            set => _Body = value ?? Array.Empty<byte>();
        }

        /// <summary>
        /// For <see cref="ForwardAuthOutcomeEnum.Denied"/>: the service's headers relayed to the client
        /// (<see cref="ForwardAuthenticator.RelayedResponseHeaders"/>). Never null.
        /// </summary>
        public NameValueCollection RelayHeaders
        {
            get => _RelayHeaders;
            set => _RelayHeaders = value ?? new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
        }

        /// <summary>
        /// For <see cref="ForwardAuthOutcomeEnum.Allowed"/>: the headers of <see cref="ForwardAuthSettings.ResponseHeaders"/>
        /// the service answered with, to set on the origin request. Never null.
        /// </summary>
        public NameValueCollection CopyHeaders
        {
            get => _CopyHeaders;
            set => _CopyHeaders = value ?? new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
        }

        /// <summary>
        /// For <see cref="ForwardAuthOutcomeEnum.Allowed"/>: the value of <see cref="ForwardAuthSettings.IdentityHeader"/>,
        /// or null.
        /// </summary>
        public string? Identity { get; set; } = null;

        /// <summary>
        /// True when the result was reused from the success cache and no subrequest was sent.
        /// </summary>
        public bool FromCache { get; set; } = false;

        /// <summary>
        /// Time spent on the subrequest; zero for a cached result.
        /// </summary>
        public TimeSpan Duration { get; set; } = TimeSpan.Zero;

        /// <summary>
        /// For a failure to reach the service: the exception type name (never its message, which may carry the URL),
        /// or <c>cancelled</c> when the client went away. Null otherwise.
        /// </summary>
        public string? Error { get; set; } = null;

        #endregion

        #region Private-Members

        private byte[] _Body = Array.Empty<byte>();
        private NameValueCollection _RelayHeaders = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
        private NameValueCollection _CopyHeaders = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ForwardAuthResult()
        {
        }

        #endregion
    }
}
