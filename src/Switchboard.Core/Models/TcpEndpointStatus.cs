#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// Live state of one TCP endpoint on this Switchboard instance, returned by <c>GET /tcp-endpoints/status</c>.
    /// A snapshot; not thread safe.
    /// </summary>
    public class TcpEndpointStatus
    {
        #region Public-Members

        /// <summary>
        /// Endpoint identifier. Never null.
        /// </summary>
        public string Identifier { get; set; } = "";

        /// <summary>
        /// GUID derived from the identifier.
        /// </summary>
        public Guid GUID { get; set; } = Guid.Empty;

        /// <summary>
        /// Display name; may be null.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Listener the endpoint serves; may be null.
        /// </summary>
        public string? Listener { get; set; } = null;

        /// <summary>
        /// True when this instance runs the endpoint's TCP listener and it is accepting connections. False means the
        /// endpoint is inactive here (another instance sharing the database may serve it).
        /// </summary>
        public bool ListenerActive { get; set; } = false;

        /// <summary>
        /// Connections open on the endpoint on this instance.
        /// </summary>
        public int ActiveConnections { get; set; } = 0;

        /// <summary>
        /// Open connections that are draining (closed when they end, or at their drain deadline).
        /// </summary>
        public int DrainingConnections { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TcpEndpointStatus()
        {
        }

        #endregion
    }
}
