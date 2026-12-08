namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The protocol of an analytics record (ANALYTICS.md, series key). WebSocket, Sse and Grpc are HTTP requests recognized by their upgrade or content type; Tcp and TcpProxyV2 are TCP connections.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AnalyticsProtocolEnum
    {
        /// <summary>
        /// An HTTP/1.1 request.
        /// </summary>
        [EnumMember(Value = "Http11")]
        Http11,

        /// <summary>
        /// An HTTP/2 request.
        /// </summary>
        [EnumMember(Value = "Http2")]
        Http2,

        /// <summary>
        /// An HTTP/3 request.
        /// </summary>
        [EnumMember(Value = "Http3")]
        Http3,

        /// <summary>
        /// A WebSocket upgrade, recorded once when the tunnel closes.
        /// </summary>
        [EnumMember(Value = "WebSocket")]
        WebSocket,

        /// <summary>
        /// A server-sent events response (text/event-stream).
        /// </summary>
        [EnumMember(Value = "Sse")]
        Sse,

        /// <summary>
        /// A gRPC call (application/grpc).
        /// </summary>
        [EnumMember(Value = "Grpc")]
        Grpc,

        /// <summary>
        /// A TCP connection.
        /// </summary>
        [EnumMember(Value = "Tcp")]
        Tcp,

        /// <summary>
        /// A TCP connection that sends a PROXY protocol v2 header to the origin.
        /// </summary>
        [EnumMember(Value = "TcpProxyV2")]
        TcpProxyV2
    }
}
