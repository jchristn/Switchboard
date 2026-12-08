namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// An HTTP protocol version, used for the client's protocol and for the protocol a response came from the origin with.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ClientHttpVersionEnum
    {
        /// <summary>
        /// HTTP/1.1 (HTTP/1.0 is counted here).
        /// </summary>
        [EnumMember(Value = "Http11")]
        Http11,

        /// <summary>
        /// HTTP/2.
        /// </summary>
        [EnumMember(Value = "Http2")]
        Http2,

        /// <summary>
        /// HTTP/3.
        /// </summary>
        [EnumMember(Value = "Http3")]
        Http3
    }
}
