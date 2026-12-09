#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// How one TCP connection accepted by a TCP listener ended, handed to <see cref="SwitchboardCallbacks.TcpSessionCompleted"/>
    /// once per connection after it closed: relayed connections, connections served by a TCP session handler, and
    /// connections closed at accept (no endpoint, IP filter, PROXY header refused, connection limit, handler not
    /// registered, no origin). The same facts as the TCP session history record, whether or not the history policy keeps
    /// it, plus the handler's <see cref="State"/>. Carries no payload bytes. <see cref="ClientAddress"/> is included for the
    /// application's own records; Switchboard never logs it from here. The properties are init-only so a host can build a
    /// summary in its own tests. Serializes to JSON; <see cref="State"/> is never serialized. Not thread-safe; the callback
    /// owns the instance.
    /// </summary>
    public class TcpSessionSummary
    {
        #region Public-Members

        /// <summary>
        /// The connection's identifier (the session history record's <c>ConnectionGUID</c>, and
        /// <c>TcpSessionContext.ConnectionId</c> for a handler session).
        /// </summary>
        public Guid ConnectionId { get; init; } = Guid.Empty;

        /// <summary>
        /// Identifier of the TCP listener that accepted the connection. Never null.
        /// </summary>
        public string ListenerId { get; init; } = "";

        /// <summary>
        /// Identifier of the TCP endpoint that served the listener, or null when none did.
        /// </summary>
        public string? EndpointId { get; init; } = null;

        /// <summary>
        /// The TCP endpoint's <c>Handler</c> key when a TCP session handler was named, or null for the byte relay.
        /// </summary>
        public string? HandlerKey { get; init; } = null;

        /// <summary>
        /// Identifier of the origin the connection was last connected to, or null when none was connected.
        /// </summary>
        public string? OriginId { get; init; } = null;

        /// <summary>
        /// The client's address: from the load balancer's PROXY protocol header when the listener accepted one, else the
        /// socket peer. Null when unknown. Switchboard never logs it from here.
        /// </summary>
        public string? ClientAddress { get; init; } = null;

        /// <summary>
        /// The client's port (from the PROXY header when one was accepted). 0 when unknown.
        /// </summary>
        public int ClientPort { get; init; } = 0;

        /// <summary>
        /// The socket peer (the load balancer) when a PROXY protocol header was accepted, else null.
        /// </summary>
        public string? PeerAddress { get; init; } = null;

        /// <summary>
        /// True when the client address came from an inbound PROXY protocol v2 header.
        /// </summary>
        public bool ProxyProtocolReceived { get; init; } = false;

        /// <summary>
        /// The TLS server name the client asked for, when the listener captures SNI and one was seen; else null.
        /// </summary>
        public string? SniHostname { get; init; } = null;

        /// <summary>
        /// When the connection was accepted, UTC.
        /// </summary>
        public DateTime ConnectedUtc { get; init; } = DateTime.MinValue;

        /// <summary>
        /// When the connection closed, UTC.
        /// </summary>
        public DateTime ClosedUtc { get; init; } = DateTime.MinValue;

        /// <summary>
        /// Time from accept to close, in milliseconds.
        /// </summary>
        public double DurationMs { get; init; } = 0;

        /// <summary>
        /// Bytes received from the client (for a handler session, what the handler read from the client).
        /// </summary>
        public long BytesFromClient { get; init; } = 0;

        /// <summary>
        /// Bytes sent to the client (for a handler session, what the handler wrote to the client).
        /// </summary>
        public long BytesToClient { get; init; } = 0;

        /// <summary>
        /// Origin connection attempts, counting failovers and a handler's later dials.
        /// </summary>
        public int ConnectAttempts { get; init; } = 0;

        /// <summary>
        /// Why the connection closed.
        /// </summary>
        public TcpCloseReasonEnum CloseReason { get; init; } = TcpCloseReasonEnum.ClientFin;

        /// <summary>
        /// The close reason's outcome group.
        /// </summary>
        public TcpOutcomeEnum Outcome { get; init; } = TcpOutcomeEnum.Clean;

        /// <summary>
        /// The TCP session handler's <c>TcpSessionContext.State</c> when the session ended, handed back unchanged. Null for
        /// the byte relay or when the handler set none. Never serialized.
        /// </summary>
        [JsonIgnore]
        public object? State { get; init; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TcpSessionSummary()
        {
        }

        #endregion
    }
}
