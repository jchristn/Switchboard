#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A connection open now on one of this Switchboard instance's TCP listeners (v7, F11.4), read from memory by
    /// <c>GET /tcp-sessions/active</c>. A snapshot: counters keep moving after it is taken. Not thread-safe.
    /// </summary>
    public class TcpActiveSession
    {
        #region Public-Members

        /// <summary>
        /// The connection's correlation key; its history record (if kept) has the same value.
        /// </summary>
        public Guid ConnectionGUID { get; set; } = Guid.Empty;

        /// <summary>
        /// The Switchboard instance holding the connection (host name and management port).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? InstanceId { get; set; } = null;

        /// <summary>
        /// Identifier of the TCP listener that accepted the connection.
        /// </summary>
        public string ListenerId { get; set; } = "";

        /// <summary>
        /// Identifier of the TCP endpoint, or null while none has been found.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? TcpEndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Identifier of the origin (a DNS instance's name), or null while connecting.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? OriginIdentifier { get; set; } = null;

        /// <summary>
        /// The client's IP address, or null when it could not be read.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ClientAddress { get; set; } = null;

        /// <summary>
        /// The client's port.
        /// </summary>
        public int ClientPort { get; set; } = 0;

        /// <summary>
        /// The address of the load balancer that sent the inbound PROXY protocol header, when the listener's
        /// <c>AcceptProxyProtocol</c> read one (v7.1, E9); <see cref="ClientAddress"/> and <see cref="ClientPort"/> are
        /// then the client the header named (or this peer, for a <c>LOCAL</c> header). Null when no header was read.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? PeerAddress { get; set; } = null;

        /// <summary>
        /// True when a valid inbound PROXY protocol header was read from a trusted peer and removed before relaying
        /// (v7.1, E9). Not to be confused with <see cref="ProxyProtocol"/>, which is the header sent to the origin.
        /// </summary>
        public bool ProxyProtocolReceived { get; set; } = false;

        /// <summary>
        /// The origin IP address, or null while connecting.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? OriginAddress { get; set; } = null;

        /// <summary>
        /// The origin port, or null while connecting.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? OriginPort { get; set; } = null;

        /// <summary>
        /// When the connection was accepted (UTC).
        /// </summary>
        public DateTime ConnectedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the origin connection was established (UTC), or null while connecting.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? OriginConnectedUtc { get; set; } = null;

        /// <summary>
        /// Milliseconds since the connection was accepted.
        /// </summary>
        public double AgeMs { get; set; } = 0;

        /// <summary>
        /// Bytes read from the client and written to the origin so far.
        /// </summary>
        public long BytesFromClient { get; set; } = 0;

        /// <summary>
        /// Bytes read from the origin and written to the client so far.
        /// </summary>
        public long BytesToClient { get; set; } = 0;

        /// <summary>
        /// True when a PROXY v2 header was sent to the origin.
        /// </summary>
        public bool ProxyProtocol { get; set; } = false;

        /// <summary>
        /// Server name from the client's TLS ClientHello, once read; null otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? SniHostname { get; set; } = null;

        /// <summary>
        /// True when the connection is in a drain and will be closed at its drain deadline.
        /// </summary>
        public bool Draining { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TcpActiveSession()
        {
        }

        #endregion
    }
}
