#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// The policy surface shared by the runtime origin (<see cref="OriginServer"/>) and its persisted
    /// configuration (<see cref="Models.OriginServerConfig"/>). Implementations never return null.
    /// </summary>
    public interface IOriginPolicies
    {
        /// <summary>
        /// Additional active health check criteria.
        /// </summary>
        HealthCheckRules HealthCheckRules { get; set; }

        /// <summary>
        /// Connection pooling and DNS refresh.
        /// </summary>
        OriginConnectionSettings Connection { get; set; }
    }
}
