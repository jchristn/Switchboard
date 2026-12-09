#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// TCP session history record (v7, F11): one connection accepted on a TCP listener, written when it closes, in the
    /// <c>tcp_session_history</c> table. Whether a connection gets a record follows the TCP history policy (the TCP
    /// endpoint's <c>History</c>, then the TCP listener's, then record everything). Not thread-safe.
    /// </summary>
    public class TcpSessionRecord
    {
        #region Public-Members

        /// <summary>
        /// Database identifier (assigned when the record is stored); the primary key. 0 before it is stored.
        /// </summary>
        public long Id { get; set; } = 0;

        /// <summary>
        /// The connection's correlation key, also written on its open and close log lines.
        /// </summary>
        public Guid ConnectionGUID { get; set; } = Guid.NewGuid();

        /// <summary>
        /// The Switchboard instance that relayed the connection (host name and management port, <c>sb-a:9000</c>).
        /// Null when unknown.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? InstanceId { get; set; } = null;

        /// <summary>
        /// Identifier of the TCP listener (<c>Listeners.Tcp[].Id</c>) that accepted the connection.
        /// </summary>
        public string ListenerId
        {
            get => _ListenerId;
            set => _ListenerId = value ?? "";
        }

        /// <summary>
        /// Identifier of the TCP endpoint that took the connection. Null when no endpoint serves the listener.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? TcpEndpointIdentifier { get; set; } = null;

        /// <summary>
        /// Identifier of the origin that served the connection (for an origin expanded from DNS, the instance's name,
        /// such as <c>redis@10.0.0.5</c>). Null when no origin was reached.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? OriginIdentifier { get; set; } = null;

        /// <summary>
        /// The client's IP address. Null when it could not be read. On a listener with <c>AcceptProxyProtocol</c>, the
        /// source the load balancer's PROXY header named (see <see cref="PeerAddress"/>).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ClientAddress { get; set; } = null;

        /// <summary>
        /// The client's port. 0 when it could not be read.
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
        /// The IP address Switchboard connected to on the origin. Null when no origin was reached.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? OriginAddress { get; set; } = null;

        /// <summary>
        /// The origin port Switchboard connected to. Null when no origin was reached.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? OriginPort { get; set; } = null;

        /// <summary>
        /// When the connection was accepted (UTC).
        /// </summary>
        public DateTime ConnectedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the origin connection was established and the PROXY v2 header (if any) was sent (UTC). Null when no
        /// origin was reached.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? OriginConnectedUtc { get; set; } = null;

        /// <summary>
        /// When the connection closed (UTC). Created orderings and the created filters of
        /// <see cref="TcpSessionEnumerationQuery"/> use this time.
        /// </summary>
        public DateTime ClosedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Milliseconds from accept until the origin connection was established and the PROXY v2 header was sent
        /// (<see cref="OriginConnectedUtc"/> minus <see cref="ConnectedUtc"/> at full timer resolution), including failed
        /// attempts on other origins. Null when no origin was reached.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? ConnectLatencyMs { get; set; } = null;

        /// <summary>
        /// Milliseconds spent resolving the connected origin's host name. Null when the origin is an IP address (no
        /// lookup) or no origin was reached.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? DnsMs { get; set; } = null;

        /// <summary>
        /// Milliseconds of the TCP handshake with the connected origin. Null when no origin was reached.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TcpConnectMs { get; set; } = null;

        /// <summary>
        /// Milliseconds spent sending the PROXY v2 header. Null when no header was sent.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? ProxyHeaderMs { get; set; } = null;

        /// <summary>
        /// Origins dialed for this connection, including the one that answered (more than 1 means it failed over).
        /// </summary>
        public int ConnectAttempts { get; set; } = 0;

        /// <summary>
        /// Milliseconds from accept to close, at full timer resolution.
        /// </summary>
        public double DurationMs { get; set; } = 0;

        /// <summary>
        /// Bytes read from the client and written to the origin (the PROXY v2 header is not included).
        /// </summary>
        public long BytesFromClient { get; set; } = 0;

        /// <summary>
        /// Bytes read from the origin and written to the client.
        /// </summary>
        public long BytesToClient { get; set; } = 0;

        /// <summary>
        /// Why the connection ended.
        /// </summary>
        public TcpCloseReasonEnum CloseReason { get; set; } = TcpCloseReasonEnum.ClientFin;

        /// <summary>
        /// The outcome group of <see cref="CloseReason"/>.
        /// </summary>
        public TcpOutcomeEnum Outcome { get; set; } = TcpOutcomeEnum.Clean;

        /// <summary>
        /// True when a PROXY v2 header was sent to the origin.
        /// </summary>
        public bool ProxyProtocol { get; set; } = false;

        /// <summary>
        /// Server name from the client's TLS ClientHello (lower case), when the listener's <c>CaptureSni</c> is on and the
        /// client sent one; null otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? SniHostname { get; set; } = null;

        #endregion

        #region Private-Members

        private string _ListenerId = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TcpSessionRecord()
        {
        }

        #endregion
    }
}
