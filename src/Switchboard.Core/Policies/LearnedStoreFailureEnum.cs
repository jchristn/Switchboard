#nullable enable

namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What learned affinity (<see cref="AffinityPolicy.LearnFromResponseHeader"/>) does when the store cannot be read:
    /// the operation threw, timed out, or the store reports itself unavailable (7.2.0). Affinity is a routing
    /// optimization, not an access control, so failing open (<see cref="Balance"/>, or <see cref="LocalFallback"/>
    /// behind several instances) is recommended.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LearnedStoreFailureEnum
    {
        /// <summary>
        /// Normal origin selection, as if nothing were recorded. The default (7.1.0 behavior).
        /// </summary>
        [EnumMember(Value = "Balance")]
        Balance,
        /// <summary>
        /// Use this instance's own memory of entries it recorded or refreshed within their time-to-live; otherwise
        /// <see cref="Balance"/>. Counted with the outcome <c>local_fallback</c>.
        /// </summary>
        [EnumMember(Value = "LocalFallback")]
        LocalFallback,
        /// <summary>
        /// A request that carries a learned key is answered 503 (rejection policy <c>affinity_store_unavailable</c>)
        /// with <c>Retry-After: 1</c>. Requests without a key are balanced. Only for origins where a misrouted request is
        /// harmful, for example one that silently creates a new session for an unknown identifier and loses state.
        /// </summary>
        [EnumMember(Value = "Reject503")]
        Reject503
    }
}
