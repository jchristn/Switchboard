#nullable enable

namespace Switchboard.Core.Policies
{
    using System.Collections.Generic;

    /// <summary>
    /// How Switchboard identifies clients behind other proxies, and which forwarding headers it sends to
    /// origins. The client IP is taken from <c>X-Forwarded-For</c> or <c>Forwarded</c> (RFC 7239) only when
    /// the directly connected peer is listed in <see cref="TrustedProxies"/>; the chain is walked from the
    /// right, skipping trusted hops, so a client cannot spoof its address. The resolved client IP is used by
    /// sticky sessions, rate limiting, IP filtering, request history, and logs.
    /// </summary>
    public class ForwardingSettings
    {
        #region Public-Members

        /// <summary>
        /// CIDR ranges or addresses of proxies whose forwarding headers are trusted. Default is empty (trust
        /// no forwarding headers; the client IP is the connected peer).
        /// </summary>
        public List<string> TrustedProxies
        {
            get => _TrustedProxies;
            set => _TrustedProxies = value ?? new List<string>();
        }

        /// <summary>
        /// True to read <c>X-Forwarded-For</c>, <c>X-Forwarded-Proto</c>, and <c>X-Forwarded-Host</c> from
        /// trusted proxies. Default is true.
        /// </summary>
        public bool TrustXForwardedHeaders { get; set; } = true;

        /// <summary>
        /// True to read the RFC 7239 <c>Forwarded</c> header from trusted proxies. When both forms are present,
        /// <c>Forwarded</c> wins. Default is true.
        /// </summary>
        public bool TrustForwardedHeader { get; set; } = true;

        /// <summary>
        /// True to send <c>X-Forwarded-For</c> to origins. For a trusted peer the incoming chain is preserved
        /// and the peer address appended; otherwise the header contains only the peer address. Default is true.
        /// </summary>
        public bool SendXForwardedFor { get; set; } = true;

        /// <summary>
        /// True to send <c>X-Forwarded-Proto</c> (the client-facing scheme) to origins. Default is true.
        /// </summary>
        public bool SendXForwardedProto { get; set; } = true;

        /// <summary>
        /// True to send <c>X-Forwarded-Host</c> (the client-facing host) to origins. Default is true.
        /// </summary>
        public bool SendXForwardedHost { get; set; } = true;

        /// <summary>
        /// True to send <c>X-Forwarded-Port</c> (the client-facing port) to origins. Default is true.
        /// </summary>
        public bool SendXForwardedPort { get; set; } = true;

        #endregion

        #region Private-Members

        private List<string> _TrustedProxies = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ForwardingSettings()
        {
        }

        #endregion
    }
}
