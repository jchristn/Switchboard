namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A latency histogram kind: the request kinds kept per series and the connection setup kinds.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LatencyKindEnum
    {
        /// <summary>
        /// Request start to the end of the response.
        /// </summary>
        [EnumMember(Value = "Total")]
        Total,

        /// <summary>
        /// Request start to the first response byte sent.
        /// </summary>
        [EnumMember(Value = "Ttfb")]
        Ttfb,

        /// <summary>
        /// Origin request sent to the origin's response headers.
        /// </summary>
        [EnumMember(Value = "Origin")]
        Origin,

        /// <summary>
        /// Time to first byte minus origin time.
        /// </summary>
        [EnumMember(Value = "Overhead")]
        Overhead,

        /// <summary>
        /// Client TLS handshake.
        /// </summary>
        [EnumMember(Value = "ClientTls")]
        ClientTls,

        /// <summary>
        /// Client connection accept to the first request.
        /// </summary>
        [EnumMember(Value = "ClientFirstRequest")]
        ClientFirstRequest,

        /// <summary>
        /// Wait for an origin slot (MaxParallelRequests) before the request is sent.
        /// </summary>
        [EnumMember(Value = "OriginPoolWait")]
        OriginPoolWait,

        /// <summary>
        /// Origin host name resolution.
        /// </summary>
        [EnumMember(Value = "OriginDns")]
        OriginDns,

        /// <summary>
        /// Origin TCP connect.
        /// </summary>
        [EnumMember(Value = "OriginConnect")]
        OriginConnect,

        /// <summary>
        /// Origin TLS handshake.
        /// </summary>
        [EnumMember(Value = "OriginTls")]
        OriginTls,

        /// <summary>
        /// TCP proxy connect to the origin.
        /// </summary>
        [EnumMember(Value = "TcpOriginConnect")]
        TcpOriginConnect
    }
}
