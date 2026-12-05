namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What happens when a pinning rule matches but its target origin cannot serve the request.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PinningFallbackEnum
    {
        /// <summary>
        /// Fall back to normal origin selection across the endpoint's pool.
        /// </summary>
        [EnumMember(Value = "Pool")]
        Pool,
        /// <summary>
        /// Reject the request with 503 Service Unavailable.
        /// </summary>
        [EnumMember(Value = "Reject")]
        Reject
    }
}
