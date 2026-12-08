namespace Switchboard.Core.Services
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Readiness state of a Switchboard instance, reported on the readiness path (<c>/_sb/ready</c>) and by
    /// <c>GET /instance</c>. Only <see cref="Ready"/> answers 200; every other state answers 503.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum InstanceStateEnum
    {
        /// <summary>
        /// The daemon is still starting its listeners and services.
        /// </summary>
        [EnumMember(Value = "Starting")]
        Starting,

        /// <summary>
        /// The instance is ready for traffic.
        /// </summary>
        [EnumMember(Value = "Ready")]
        Ready,

        /// <summary>
        /// Drained through <c>POST /instance/drain</c>: readiness answers 503 so load balancers stop sending new
        /// traffic, but every listener keeps serving.
        /// </summary>
        [EnumMember(Value = "Drained")]
        Drained,

        /// <summary>
        /// Shutting down: readiness answers 503 for the readiness grace period, then the listeners stop accepting and
        /// requests in flight are drained.
        /// </summary>
        [EnumMember(Value = "ShuttingDown")]
        ShuttingDown
    }
}
