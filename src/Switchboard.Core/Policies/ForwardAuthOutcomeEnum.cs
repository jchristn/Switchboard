#nullable enable

namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Outcome of a forward authentication check (<see cref="ForwardAuthenticator"/>).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ForwardAuthOutcomeEnum
    {
        /// <summary>
        /// The service answered 2xx (or a cached 2xx was reused): the request is authenticated.
        /// </summary>
        [EnumMember(Value = "Allowed")]
        Allowed,

        /// <summary>
        /// The service answered with another status, which is relayed to the client.
        /// </summary>
        [EnumMember(Value = "Denied")]
        Denied,

        /// <summary>
        /// The service did not answer within <see cref="ForwardAuthSettings.TimeoutMs"/> (answered 504).
        /// </summary>
        [EnumMember(Value = "TimedOut")]
        TimedOut,

        /// <summary>
        /// The service could not be reached (connection refused, DNS or TLS failure, broken response; answered 503).
        /// </summary>
        [EnumMember(Value = "Unavailable")]
        Unavailable
    }
}
