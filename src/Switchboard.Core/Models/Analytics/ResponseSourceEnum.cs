namespace Switchboard.Core.Models.Analytics
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Who produced a response: the origin, the cache, or Switchboard itself and why.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ResponseSourceEnum
    {
        /// <summary>
        /// Relayed from an origin.
        /// </summary>
        [EnumMember(Value = "Origin")]
        Origin,

        /// <summary>
        /// Served from the response cache.
        /// </summary>
        [EnumMember(Value = "Cache")]
        Cache,

        /// <summary>
        /// No route matched (400).
        /// </summary>
        [EnumMember(Value = "NoRoute")]
        NoRoute,

        /// <summary>
        /// Rejected by the IP filter (403).
        /// </summary>
        [EnumMember(Value = "IpFilter")]
        IpFilter,

        /// <summary>
        /// Answered by the maintenance response.
        /// </summary>
        [EnumMember(Value = "Maintenance")]
        Maintenance,

        /// <summary>
        /// Blocked by a protocol rule (HTTP/1.0 blocked, unsupported upgrade, bad content encoding).
        /// </summary>
        [EnumMember(Value = "Blocked")]
        Blocked,

        /// <summary>
        /// Rejected by the CORS policy.
        /// </summary>
        [EnumMember(Value = "Cors")]
        Cors,

        /// <summary>
        /// Authentication or authorization failed (401 or 403).
        /// </summary>
        [EnumMember(Value = "AuthFailed")]
        AuthFailed,

        /// <summary>
        /// Rate limited or the origins were at capacity (429).
        /// </summary>
        [EnumMember(Value = "RateLimited")]
        RateLimited,

        /// <summary>
        /// The request body was too large (413).
        /// </summary>
        [EnumMember(Value = "TooLarge")]
        TooLarge,

        /// <summary>
        /// An origin timeout (504).
        /// </summary>
        [EnumMember(Value = "Timeout")]
        Timeout,

        /// <summary>
        /// No origin could answer (502 or 503), or the gateway failed before an origin answered.
        /// </summary>
        [EnumMember(Value = "NoOrigin")]
        NoOrigin,

        /// <summary>
        /// The embedding application's decision hook answered the request (<see cref="Switchboard.Core.GatewayDecision.Respond(int, string, byte[], System.Collections.Specialized.NameValueCollection)"/>)
        /// without contacting an origin, whatever the status. Hook failures (500, 503, 504) are recorded as
        /// <see cref="NoOrigin"/> and <see cref="Timeout"/> like other gateway failures. Since 7.1.0.
        /// </summary>
        [EnumMember(Value = "Hook")]
        Hook,

        /// <summary>
        /// The endpoint answered by itself: its <c>Action</c> is <c>Respond</c> or <c>Redirect</c>, so no origin was
        /// contacted, whatever the status. Since 7.4.0.
        /// </summary>
        [EnumMember(Value = "Static")]
        Static,

        /// <summary>
        /// An origin answered, and a response rule (<c>ResponseRules</c>) replaced its response with a static response, a
        /// redirect, an error template, or the response of the origin it forwarded to. Since 7.4.0.
        /// </summary>
        [EnumMember(Value = "Intercepted")]
        Intercepted
    }
}
