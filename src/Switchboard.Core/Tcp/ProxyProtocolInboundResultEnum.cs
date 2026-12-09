namespace Switchboard.Core.Tcp
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What happened to the inbound PROXY protocol header of one connection accepted on a TCP listener whose
    /// <c>AcceptProxyProtocol</c> is not <c>None</c> (v7.1, E9). The <c>result</c> label of
    /// <c>switchboard_proxy_protocol_inbound_total</c> is <see cref="ProxyProtocolV2.LabelOf"/> of this value.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ProxyProtocolInboundResultEnum
    {
        /// <summary>
        /// A valid header with the <c>PROXY</c> command was read from a trusted peer; its source address and port are
        /// the client's. A header whose address family carries no IP address (<c>UNSPEC</c> or <c>UNIX</c>) is accepted
        /// with the peer's address.
        /// </summary>
        [EnumMember(Value = "Accepted")]
        Accepted,
        /// <summary>
        /// A valid header with the <c>LOCAL</c> command (a balancer's health probe) was read from a trusted peer; the
        /// peer's address is the client's.
        /// </summary>
        [EnumMember(Value = "Local")]
        Local,
        /// <summary>
        /// <c>V2Optional</c> only: a trusted peer sent no header (its first bytes are not the signature, or it sent
        /// nothing within <c>ProxyHeaderTimeoutMs</c>, or it closed before sending anything). The connection is relayed
        /// with the peer's address.
        /// </summary>
        [EnumMember(Value = "Absent")]
        Absent,
        /// <summary>
        /// The peer is not in <c>TrustedProxies</c>. With <c>V2</c> the connection is closed; with <c>V2Optional</c> it is
        /// relayed without being read for a header.
        /// </summary>
        [EnumMember(Value = "Untrusted")]
        Untrusted,
        /// <summary>
        /// The header is malformed (or, with <c>V2</c>, missing: the first bytes are not the signature). The connection
        /// is closed.
        /// </summary>
        [EnumMember(Value = "Invalid")]
        Invalid,
        /// <summary>
        /// The header is larger than 64 KiB. The connection is closed.
        /// </summary>
        [EnumMember(Value = "TooLarge")]
        TooLarge,
        /// <summary>
        /// The peer closed or reset the connection before the header was complete. The connection is closed.
        /// </summary>
        [EnumMember(Value = "Truncated")]
        Truncated,
        /// <summary>
        /// The header was not complete within <c>ProxyHeaderTimeoutMs</c>. The connection is closed.
        /// </summary>
        [EnumMember(Value = "Timeout")]
        Timeout
    }
}
