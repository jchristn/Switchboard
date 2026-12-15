namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What an endpoint does with a request once its policies (IP filter, maintenance, authentication, the decision
    /// hook, rate limit, and body size) let it through (7.4.0).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum EndpointActionEnum
    {
        /// <summary>
        /// Proxy the request to one of the endpoint's origins (the default, and the only behavior before 7.4.0).
        /// </summary>
        [EnumMember(Value = "Proxy")]
        Proxy,
        /// <summary>
        /// Answer with the endpoint's <c>Respond</c> settings (status, headers, and a templated body), without an origin.
        /// </summary>
        [EnumMember(Value = "Respond")]
        Respond,
        /// <summary>
        /// Answer with a redirect built from the endpoint's <c>Redirect</c> settings, without an origin.
        /// </summary>
        [EnumMember(Value = "Redirect")]
        Redirect
    }
}
