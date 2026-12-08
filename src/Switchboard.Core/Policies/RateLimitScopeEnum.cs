namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Where a rate limit's requests are counted.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RateLimitScopeEnum
    {
        /// <summary>
        /// Each Switchboard instance counts on its own, with a token bucket in memory. Behind N instances a client can
        /// make up to N times the limit. The v6 behavior.
        /// </summary>
        [EnumMember(Value = "Instance")]
        Instance,
        /// <summary>
        /// Every Switchboard instance counts in the shared state store (<c>SharedState</c> settings), with a sliding
        /// window counter, so the limit holds across instances.
        /// </summary>
        [EnumMember(Value = "Shared")]
        Shared
    }
}
