#nullable enable

namespace Switchboard.Core.Certificates
{
    /// <summary>
    /// What the on-demand TLS gate decided for a name (7.4.0).
    /// </summary>
    public enum OnDemandGateResultEnum
    {
        /// <summary>
        /// Every configured gate allowed the name.
        /// </summary>
        Allowed,
        /// <summary>
        /// A gate refused the name (allow-list, ask URL, or host hook), or no gate is configured and no issuer rule sends
        /// the name to the internal CA.
        /// </summary>
        Refused,
        /// <summary>
        /// The name was refused, or failed to issue, recently; it is not asked again until the cache entry expires.
        /// </summary>
        NegativeCached
    }
}
