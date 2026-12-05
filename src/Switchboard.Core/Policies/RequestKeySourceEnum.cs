namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Where a per-request key (rate-limit partition, affinity key, or pinning key) is read from.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RequestKeySourceEnum
    {
        /// <summary>
        /// The resolved client IP address (honors trusted proxies; see ForwardingSettings).
        /// </summary>
        [EnumMember(Value = "ClientIp")]
        ClientIp,
        /// <summary>
        /// The value of the request header named by the key name.
        /// </summary>
        [EnumMember(Value = "Header")]
        Header,
        /// <summary>
        /// The value of the request cookie named by the key name.
        /// </summary>
        [EnumMember(Value = "Cookie")]
        Cookie,
        /// <summary>
        /// The value of the query-string parameter named by the key name.
        /// </summary>
        [EnumMember(Value = "Query")]
        Query,
        /// <summary>
        /// The value of the route parameter named by the key name, for example 'tenant' in /t/{tenant}/{*rest}.
        /// </summary>
        [EnumMember(Value = "RouteParameter")]
        RouteParameter,
        /// <summary>
        /// The authenticated identity (AuthContext.Identity) established by built-in authentication or the authentication callback.
        /// </summary>
        [EnumMember(Value = "AuthIdentity")]
        AuthIdentity,
        /// <summary>
        /// A single shared key, so every request shares one partition. Only meaningful for rate limiting.
        /// </summary>
        [EnumMember(Value = "Global")]
        Global
    }
}
