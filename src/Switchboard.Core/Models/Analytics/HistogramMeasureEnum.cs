namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The distribution <c>GET /analytics/histogram</c> returns (<c>measure</c>): a latency kind or a body size.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum HistogramMeasureEnum
    {
        /// <summary>
        /// Start to end.
        /// </summary>
        [EnumMember(Value = "Total")]
        Total,

        /// <summary>
        /// Start to first byte.
        /// </summary>
        [EnumMember(Value = "Ttfb")]
        Ttfb,

        /// <summary>
        /// Time waiting on the origin.
        /// </summary>
        [EnumMember(Value = "Origin")]
        Origin,

        /// <summary>
        /// Gateway overhead.
        /// </summary>
        [EnumMember(Value = "Overhead")]
        Overhead,

        /// <summary>
        /// Client TLS handshake.
        /// </summary>
        [EnumMember(Value = "ClientTls")]
        ClientTls,

        /// <summary>
        /// Client connection accepted to first request parsed.
        /// </summary>
        [EnumMember(Value = "ClientFirstRequest")]
        ClientFirstRequest,

        /// <summary>
        /// Wait for an origin connection.
        /// </summary>
        [EnumMember(Value = "OriginPoolWait")]
        OriginPoolWait,

        /// <summary>
        /// Origin DNS lookup.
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
        /// TCP endpoint origin connect.
        /// </summary>
        [EnumMember(Value = "TcpOriginConnect")]
        TcpOriginConnect,

        /// <summary>
        /// Request body size.
        /// </summary>
        [EnumMember(Value = "RequestBytes")]
        RequestBytes,

        /// <summary>
        /// Response body size.
        /// </summary>
        [EnumMember(Value = "ResponseBytes")]
        ResponseBytes
    }
}
