#nullable enable

namespace Switchboard.Core.Database
{
    using System.Collections.Generic;

    /// <summary>
    /// The child lists of one TCP endpoint, read from <c>tcp_endpoint_origins</c> and <c>tcp_endpoint_cidrs</c> in
    /// their stored order.
    /// </summary>
    /// <remarks>Not thread safe.</remarks>
    public class TcpEndpointLists
    {
        #region Public-Members

        /// <summary>
        /// Origin identifiers, in order. Never null.
        /// </summary>
        public List<string> Origins { get; } = new List<string>();

        /// <summary>
        /// IP filter entries (addresses or CIDR ranges), in order. Never null.
        /// </summary>
        public List<string> Cidrs { get; } = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with empty lists.
        /// </summary>
        public TcpEndpointLists()
        {
        }

        #endregion
    }
}
