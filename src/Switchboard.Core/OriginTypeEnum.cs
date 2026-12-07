namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What kind of traffic an origin server receives. The type decides which endpoints may reference the
    /// origin and which health check runs by default. Routing comes from the endpoint that references the
    /// origin, not from the type.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum OriginTypeEnum
    {
        /// <summary>
        /// An HTTP origin, referenced by HTTP endpoints. The default. Its health check is an HTTP request
        /// (<c>HealthCheckMethod</c> and <c>HealthCheckUrl</c>, refined by <c>HealthCheckRules</c>).
        /// </summary>
        [EnumMember(Value = "Http")]
        Http,
        /// <summary>
        /// A raw TCP origin, referenced by TCP endpoints. Its health check is a TCP connect to the origin's
        /// hostname and port; <c>HealthCheckRules</c> do not apply.
        /// </summary>
        [EnumMember(Value = "Tcp")]
        Tcp
    }
}
