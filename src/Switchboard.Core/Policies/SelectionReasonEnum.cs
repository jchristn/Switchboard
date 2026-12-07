namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Why an origin was selected for a request.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum SelectionReasonEnum
    {
        /// <summary>
        /// No origin was selected.
        /// </summary>
        [EnumMember(Value = "None")]
        None,
        /// <summary>
        /// An explicit pinning rule matched.
        /// </summary>
        [EnumMember(Value = "Pinned")]
        Pinned,
        /// <summary>
        /// A canary header binding matched.
        /// </summary>
        [EnumMember(Value = "Canary")]
        Canary,
        /// <summary>
        /// A valid session-affinity cookie named the origin.
        /// </summary>
        [EnumMember(Value = "Cookie")]
        Cookie,
        /// <summary>
        /// Sticky-session hashing chose the origin.
        /// </summary>
        [EnumMember(Value = "Sticky")]
        Sticky,
        /// <summary>
        /// The endpoint's load-balancing mode chose the origin (or only one origin was available).
        /// </summary>
        [EnumMember(Value = "LoadBalancer")]
        LoadBalancer,
        /// <summary>
        /// Learned affinity (<c>Affinity.LearnFromResponseHeader</c>) named the origin.
        /// </summary>
        [EnumMember(Value = "Learned")]
        Learned
    }
}
