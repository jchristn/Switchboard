namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Why a connection accepted on a TCP listener ended (v7, F11.2). Every reason belongs to one outcome group
    /// (<see cref="TcpOutcomeEnum"/>, see <see cref="TcpCloseReasons.ToOutcome"/>). Used by TCP session history,
    /// the close log line, and the <c>reason</c> label of <c>switchboard_tcp_connection_duration_seconds</c>.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum TcpCloseReasonEnum
    {
        /// <summary>
        /// The client ended its stream (FIN) first, then the origin ended its stream: a clean close started by the
        /// client.
        /// </summary>
        [EnumMember(Value = "ClientFin")]
        ClientFin,
        /// <summary>
        /// The origin ended its stream (FIN) first, then the client ended its stream: a clean close started by the
        /// origin.
        /// </summary>
        [EnumMember(Value = "OriginFin")]
        OriginFin,
        /// <summary>
        /// The client reset the connection (RST), or a socket error occurred on the client side.
        /// </summary>
        [EnumMember(Value = "ClientRst")]
        ClientRst,
        /// <summary>
        /// The origin reset the connection (RST), or a socket error occurred on the origin side.
        /// </summary>
        [EnumMember(Value = "OriginRst")]
        OriginRst,
        /// <summary>
        /// No byte in either direction for the endpoint's <c>IdleTimeoutMs</c>.
        /// </summary>
        [EnumMember(Value = "IdleTimeout")]
        IdleTimeout,
        /// <summary>
        /// Open for the endpoint's <c>MaxConnectionLifetimeMs</c>.
        /// </summary>
        [EnumMember(Value = "LifetimeExceeded")]
        LifetimeExceeded,
        /// <summary>
        /// Every origin the connection tried refused it (or failed with another socket error).
        /// </summary>
        [EnumMember(Value = "ConnectRefused")]
        ConnectRefused,
        /// <summary>
        /// The last origin the connection tried did not answer within <c>ConnectTimeoutMs</c>.
        /// </summary>
        [EnumMember(Value = "ConnectTimeout")]
        ConnectTimeout,
        /// <summary>
        /// The last origin the connection tried has a host name that could not be resolved.
        /// </summary>
        [EnumMember(Value = "DnsError")]
        DnsError,
        /// <summary>
        /// No origin could be tried: every origin is unhealthy, ejected, draining, or at its connection cap.
        /// </summary>
        [EnumMember(Value = "NoHealthyOrigin")]
        NoHealthyOrigin,
        /// <summary>
        /// The listener was at its <c>MaxConnections</c>; the connection was closed at once.
        /// </summary>
        [EnumMember(Value = "RejectedLimit")]
        RejectedLimit,
        /// <summary>
        /// The endpoint's IP filter rejected the client.
        /// </summary>
        [EnumMember(Value = "RejectedFilter")]
        RejectedFilter,
        /// <summary>
        /// No TCP endpoint serves the listener.
        /// </summary>
        [EnumMember(Value = "NoEndpoint")]
        NoEndpoint,
        /// <summary>
        /// Closed by a drain: the endpoint was deleted or moved, the origin left the endpoint, or the origin is draining.
        /// </summary>
        [EnumMember(Value = "Drained")]
        Drained,
        /// <summary>
        /// Closed because Switchboard (or the connection's TCP listener) was stopping.
        /// </summary>
        [EnumMember(Value = "ShutDown")]
        ShutDown,
        /// <summary>
        /// Closed at accept by the listener's <c>AcceptProxyProtocol</c> (v7.1, E9): the peer is not in
        /// <c>TrustedProxies</c> while a header is required, or its PROXY protocol header was missing, malformed, larger
        /// than 64 KiB, cut off, or not complete within <c>ProxyHeaderTimeoutMs</c>.
        /// </summary>
        [EnumMember(Value = "ProxyProtocolRejected")]
        ProxyProtocolRejected,
        /// <summary>
        /// The TCP endpoint's session handler (<c>TcpEndpoint.Handler</c>, v7.1, E8) returned: the handler ended the
        /// session. Both sockets close with a FIN.
        /// </summary>
        [EnumMember(Value = "HandlerClosed")]
        HandlerClosed,
        /// <summary>
        /// The TCP endpoint's session handler (v7.1, E8) threw an exception, or the endpoint names a handler key with no
        /// registered factory (the connection is closed at accept). Both sockets close with a reset.
        /// </summary>
        [EnumMember(Value = "HandlerError")]
        HandlerError
    }
}
