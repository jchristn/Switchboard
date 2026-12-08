namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a TCP endpoint sends to the origin before the first relayed byte, so the origin can learn the client's
    /// address. The origin must be configured to expect the same thing.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum TcpProxyProtocolEnum
    {
        /// <summary>
        /// Nothing: the origin sees Switchboard's address. The default.
        /// </summary>
        [EnumMember(Value = "None")]
        None,
        /// <summary>
        /// The binary PROXY protocol version 2 header (TCP over IPv4 or IPv6, with the client's source address and
        /// port and the listener's destination address and port), followed by a TLV of type 0xE0 that carries the
        /// listener <c>Id</c>.
        /// </summary>
        [EnumMember(Value = "V2")]
        V2
    }
}
