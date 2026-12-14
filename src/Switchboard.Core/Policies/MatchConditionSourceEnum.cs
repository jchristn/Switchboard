namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Request attribute a route match condition inspects.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum MatchConditionSourceEnum
    {
        /// <summary>
        /// A request header, by name (case-insensitive).
        /// </summary>
        [EnumMember(Value = "Header")]
        Header,
        /// <summary>
        /// A query-string parameter, by name.
        /// </summary>
        [EnumMember(Value = "Query")]
        Query,
        /// <summary>
        /// A request cookie, by name.
        /// </summary>
        [EnumMember(Value = "Cookie")]
        Cookie,
        /// <summary>
        /// The request method, upper case (7.4.0). The condition's name is not used.
        /// </summary>
        [EnumMember(Value = "Method")]
        Method,
        /// <summary>
        /// The request path without the query string, as received (7.4.0). The condition's name is not used.
        /// </summary>
        [EnumMember(Value = "Path")]
        Path,
        /// <summary>
        /// The client-facing host name, lower case and without the port (7.4.0). Absent when the request names no
        /// host. The condition's name is not used.
        /// </summary>
        [EnumMember(Value = "Host")]
        Host,
        /// <summary>
        /// The resolved client address (forwarding headers from trusted proxies applied), as text (7.4.0). The
        /// condition's name is not used.
        /// </summary>
        [EnumMember(Value = "ClientIp")]
        ClientIp
    }
}
