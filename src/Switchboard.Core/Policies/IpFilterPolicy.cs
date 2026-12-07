#nullable enable

namespace Switchboard.Core.Policies
{
    using System.Collections.Generic;

    /// <summary>
    /// Per-endpoint IP allow or deny list, evaluated against the resolved client IP (which honors trusted
    /// proxies). A rejected request receives 403 Forbidden. Entries are CIDR ranges (<c>10.0.0.0/8</c>,
    /// <c>2001:db8::/32</c>) or single addresses (<c>192.0.2.10</c>). IPv4-mapped IPv6 client addresses are
    /// compared as IPv4. For a listener-wide list, use <c>Webserver.AccessControl</c>.
    /// </summary>
    public class IpFilterPolicy
    {
        #region Public-Members

        /// <summary>
        /// True to enforce the filter. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// How <see cref="Cidrs"/> is interpreted. Default is <see cref="IpFilterModeEnum.Allow"/>.
        /// </summary>
        public IpFilterModeEnum Mode { get; set; } = IpFilterModeEnum.Allow;

        /// <summary>
        /// CIDR ranges or single addresses. Default is empty. An enabled Allow filter with no entries rejects
        /// every client; an enabled Deny filter with no entries permits every client.
        /// At most 256 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxCidrs"/>); the management API rejects more with 400.
        /// </summary>
        public List<string> Cidrs
        {
            get => _Cidrs;
            set => _Cidrs = value ?? new List<string>();
        }

        #endregion

        #region Private-Members

        private List<string> _Cidrs = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public IpFilterPolicy()
        {
        }

        #endregion
    }
}
