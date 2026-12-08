namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A dimension analytics can filter or group by.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AnalyticsDimensionEnum
    {
        /// <summary>
        /// No grouping.
        /// </summary>
        [EnumMember(Value = "None")]
        None,

        /// <summary>
        /// Switchboard instance.
        /// </summary>
        [EnumMember(Value = "Instance")]
        Instance,

        /// <summary>
        /// Listener.
        /// </summary>
        [EnumMember(Value = "Listener")]
        Listener,

        /// <summary>
        /// Protocol.
        /// </summary>
        [EnumMember(Value = "Protocol")]
        Protocol,

        /// <summary>
        /// Client HTTP version.
        /// </summary>
        [EnumMember(Value = "ClientHttpVersion")]
        ClientHttpVersion,

        /// <summary>
        /// HTTP endpoint.
        /// </summary>
        [EnumMember(Value = "Endpoint")]
        Endpoint,

        /// <summary>
        /// TCP endpoint.
        /// </summary>
        [EnumMember(Value = "TcpEndpoint")]
        TcpEndpoint,

        /// <summary>
        /// Origin server.
        /// </summary>
        [EnumMember(Value = "Origin")]
        Origin,

        /// <summary>
        /// Origin protocol.
        /// </summary>
        [EnumMember(Value = "OriginProtocol")]
        OriginProtocol,

        /// <summary>
        /// Status class.
        /// </summary>
        [EnumMember(Value = "StatusClass")]
        StatusClass,

        /// <summary>
        /// HTTP status code.
        /// </summary>
        [EnumMember(Value = "StatusCode")]
        StatusCode,

        /// <summary>
        /// Response source.
        /// </summary>
        [EnumMember(Value = "Source")]
        Source,

        /// <summary>
        /// TCP close reason.
        /// </summary>
        [EnumMember(Value = "CloseReason")]
        CloseReason,

        /// <summary>
        /// TCP outcome.
        /// </summary>
        [EnumMember(Value = "Outcome")]
        Outcome,

        /// <summary>
        /// Client TLS version.
        /// </summary>
        [EnumMember(Value = "TlsVersion")]
        TlsVersion,

        /// <summary>
        /// Client TLS cipher suite.
        /// </summary>
        [EnumMember(Value = "CipherSuite")]
        CipherSuite,

        /// <summary>
        /// Certificate served.
        /// </summary>
        [EnumMember(Value = "Certificate")]
        Certificate,

        /// <summary>
        /// gRPC status code.
        /// </summary>
        [EnumMember(Value = "GrpcStatus")]
        GrpcStatus,

        /// <summary>
        /// Request host.
        /// </summary>
        [EnumMember(Value = "Host")]
        Host,

        /// <summary>
        /// Client address.
        /// </summary>
        [EnumMember(Value = "ClientIp")]
        ClientIp,

        /// <summary>
        /// User agent family.
        /// </summary>
        [EnumMember(Value = "UserAgent")]
        UserAgent,

        /// <summary>
        /// Credential.
        /// </summary>
        [EnumMember(Value = "Credential")]
        Credential
    }
}
