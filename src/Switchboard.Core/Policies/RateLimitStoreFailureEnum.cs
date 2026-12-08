namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a rate limit with <see cref="RateLimitScopeEnum.Shared"/> scope does when the shared state store cannot be
    /// reached. Either way Switchboard logs a warning (at most once a minute per endpoint) and counts the request in
    /// <c>switchboard_rate_limit_store_failures_total</c>.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RateLimitStoreFailureEnum
    {
        /// <summary>
        /// Enforce the limit per instance instead, with the same token bucket as <see cref="RateLimitScopeEnum.Instance"/>
        /// scope, until the store answers again. Behind N instances a client can make up to N times the limit meanwhile.
        /// </summary>
        [EnumMember(Value = "LocalFallback")]
        LocalFallback,
        /// <summary>
        /// Let every request through, without <c>RateLimit-*</c> headers, until the store answers again.
        /// </summary>
        [EnumMember(Value = "FailOpen")]
        FailOpen
    }
}
