namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Whether a TCP listener reads a PROXY protocol header that a load balancer in front of it (AWS NLB, HAProxy,
    /// another Switchboard) sends before the client's first byte, so the listener learns the real client address (v7.1,
    /// E9). The header is honored only from a peer in the listener's <c>TrustedProxies</c>. The balancer must be
    /// configured to send the same thing.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum TcpAcceptProxyProtocolEnum
    {
        /// <summary>
        /// Nothing is read: the client address is the peer's address, and bytes are relayed from the first one. The
        /// default.
        /// </summary>
        [EnumMember(Value = "None")]
        None,
        /// <summary>
        /// Every connection must come from a trusted peer and start with a valid PROXY protocol version 2 header (a
        /// <c>PROXY</c> command, or <c>LOCAL</c> for a balancer's health probe). A connection from an untrusted peer,
        /// or one whose header is missing, malformed, larger than 64 KiB, or not complete within
        /// <c>ProxyHeaderTimeoutMs</c>, is closed.
        /// </summary>
        [EnumMember(Value = "V2")]
        V2,
        /// <summary>
        /// A trusted peer may send a PROXY protocol version 2 header; a connection that starts with anything else is
        /// relayed as it is, with the peer's address as the client address. A connection from an untrusted peer is never
        /// read for a header: its bytes are relayed as they are. A trusted connection that starts with part of the
        /// header signature and then stalls or breaks it off is closed.
        /// </summary>
        [EnumMember(Value = "V2Optional")]
        V2Optional
    }
}
