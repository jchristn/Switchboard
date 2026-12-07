namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A content coding Switchboard can apply to responses.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum CompressionEncodingEnum
    {
        /// <summary>
        /// Brotli (<c>br</c>). The best ratio for text; supported by every current browser over HTTPS.
        /// </summary>
        [EnumMember(Value = "Brotli")]
        Brotli,
        /// <summary>
        /// gzip (<c>gzip</c>). Supported by virtually every HTTP client.
        /// </summary>
        [EnumMember(Value = "Gzip")]
        Gzip,
        /// <summary>
        /// zlib-wrapped deflate (<c>deflate</c>). Offered only for older clients; gzip is preferred.
        /// </summary>
        [EnumMember(Value = "Deflate")]
        Deflate
    }
}
