#nullable enable

namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What happens to a learned affinity entry when the origin it names is not available to this instance (unhealthy,
    /// ejected, or draining past <see cref="AffinityPolicy.DrainTimeoutMs"/>) (7.2.0).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LearnedUnavailableEnum
    {
        /// <summary>
        /// Remove the entry from the store and select normally. The default (7.1.0 behavior).
        /// </summary>
        [EnumMember(Value = "Forget")]
        Forget,
        /// <summary>
        /// Select normally for this request but keep the entry, so the session returns to its origin once this instance
        /// sees it available again. The entry still ends at its time-to-live. Health views differ briefly between
        /// instances, so this keeps one instance's transient failed check from removing the entry for all of them.
        /// </summary>
        [EnumMember(Value = "Keep")]
        Keep
    }
}
