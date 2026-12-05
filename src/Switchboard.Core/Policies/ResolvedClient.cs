#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// The client-facing view of a request after applying trusted forwarding headers.
    /// </summary>
    public class ResolvedClient
    {
        #region Public-Members

        /// <summary>
        /// Resolved client address. Null when unknown.
        /// </summary>
        public string? ClientIp { get; set; } = null;

        /// <summary>
        /// Client-facing scheme (<c>http</c> or <c>https</c>). Default is <c>http</c>.
        /// </summary>
        public string Scheme { get; set; } = "http";

        /// <summary>
        /// Client-facing host (may include a port). Null when unknown.
        /// </summary>
        public string? Host { get; set; } = null;

        /// <summary>
        /// Client-facing port. Null when unknown.
        /// </summary>
        public int? Port { get; set; } = null;

        /// <summary>
        /// True when the directly connected peer is a trusted proxy.
        /// </summary>
        public bool PeerTrusted { get; set; } = false;

        /// <summary>
        /// Incoming <c>X-Forwarded-For</c> chain when the peer is trusted (preserved upstream). Null otherwise.
        /// </summary>
        public string? TrustedForwardedFor { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ResolvedClient()
        {
        }

        #endregion
    }
}
