namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// HTTP version Switchboard uses to talk to an origin.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum OriginProtocolEnum
    {
        /// <summary>
        /// HTTP/1.1. The default.
        /// </summary>
        [EnumMember(Value = "Http11")]
        Http11,
        /// <summary>
        /// HTTP/2. Over https it is negotiated with ALPN; over http it is h2c with prior knowledge, which the origin
        /// must support.
        /// </summary>
        [EnumMember(Value = "Http2")]
        Http2,
        /// <summary>
        /// HTTP/3 (QUIC). https origins only; needs the native QUIC library on the Switchboard host.
        /// </summary>
        [EnumMember(Value = "Http3")]
        Http3,
        /// <summary>
        /// The version the client used for this request. Over http, HTTP/1.1 is always used, since a cleartext
        /// connection cannot negotiate a newer version.
        /// </summary>
        [EnumMember(Value = "MatchClient")]
        MatchClient
    }
}
