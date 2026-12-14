namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The request value a <see cref="RedactionRule"/> applies to (v7.4.0).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RedactionTargetEnum
    {
        /// <summary>
        /// A request header, matched by name (case-insensitive) or name pattern.
        /// </summary>
        [EnumMember(Value = "RequestHeader")]
        RequestHeader,
        /// <summary>
        /// A response header, matched by name (case-insensitive) or name pattern.
        /// </summary>
        [EnumMember(Value = "ResponseHeader")]
        ResponseHeader,
        /// <summary>
        /// A query string parameter, matched by its decoded name (case-insensitive) or name pattern.
        /// </summary>
        [EnumMember(Value = "QueryParameter")]
        QueryParameter,
        /// <summary>
        /// The resolved client address.
        /// </summary>
        [EnumMember(Value = "ClientIp")]
        ClientIp,
        /// <summary>
        /// The request path (without the query string).
        /// </summary>
        [EnumMember(Value = "Path")]
        Path,
        /// <summary>
        /// The captured request body (only when bodies are captured).
        /// </summary>
        [EnumMember(Value = "RequestBody")]
        RequestBody,
        /// <summary>
        /// The captured response body (only when bodies are captured).
        /// </summary>
        [EnumMember(Value = "ResponseBody")]
        ResponseBody
    }
}
