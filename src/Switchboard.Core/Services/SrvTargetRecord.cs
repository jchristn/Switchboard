#nullable enable

namespace Switchboard.Core.Services
{
    using System.Collections.Generic;
    using System.Net;

    /// <summary>
    /// One SRV record and the addresses of its target (<see cref="SrvLookupResult"/>, 7.4.0).
    /// </summary>
    public class SrvTargetRecord
    {
        #region Public-Members

        /// <summary>
        /// Target host name, without the trailing dot. Never null.
        /// </summary>
        public string Target { get; set; } = "";

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// Priority: lower values are preferred.
        /// </summary>
        public int Priority { get; set; } = 0;

        /// <summary>
        /// Relative weight among records of the same priority; 0 asks for a very small share.
        /// </summary>
        public int Weight { get; set; } = 0;

        /// <summary>
        /// The target's addresses, when known (from the answer's additional section or a lookup of the target); empty when
        /// the caller must resolve the target. Never null.
        /// </summary>
        public List<IPAddress> Addresses { get; set; } = new List<IPAddress>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SrvTargetRecord()
        {
        }

        #endregion
    }
}
