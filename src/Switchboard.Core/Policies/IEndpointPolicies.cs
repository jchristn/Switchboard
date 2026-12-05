#nullable enable

namespace Switchboard.Core.Policies
{
    using System.Collections.Generic;

    /// <summary>
    /// The policy surface shared by the runtime endpoint (<see cref="ApiEndpoint"/>) and its persisted
    /// configuration (<see cref="Models.ApiEndpointConfig"/>), so policies are copied between them with one
    /// routine (<see cref="PolicyCloner"/>). Implementations never return null for these members.
    /// </summary>
    public interface IEndpointPolicies
    {
        /// <summary>
        /// Host names the endpoint serves (exact or <c>*.example.com</c>). Empty means any host.
        /// </summary>
        List<string> Hosts { get; set; }

        /// <summary>
        /// Additional conditions every route of the endpoint requires.
        /// </summary>
        List<MatchCondition> MatchConditions { get; set; }

        /// <summary>
        /// Request and response header rules.
        /// </summary>
        List<HeaderRule> HeaderRules { get; set; }

        /// <summary>
        /// Per-client rate limit.
        /// </summary>
        RateLimitPolicy RateLimit { get; set; }

        /// <summary>
        /// CORS policy. Null inherits the global default (<c>SwitchboardSettings.Cors</c>).
        /// </summary>
        CorsPolicy? Cors { get; set; }

        /// <summary>
        /// Session affinity options.
        /// </summary>
        AffinityPolicy Affinity { get; set; }

        /// <summary>
        /// Built-in authentication.
        /// </summary>
        EndpointAuthenticationPolicy Authentication { get; set; }

        /// <summary>
        /// IP allow or deny list.
        /// </summary>
        IpFilterPolicy IpFilter { get; set; }

        /// <summary>
        /// Maintenance mode.
        /// </summary>
        MaintenancePolicy Maintenance { get; set; }

        /// <summary>
        /// Retry refinements.
        /// </summary>
        RetryPolicy RetryPolicy { get; set; }

        /// <summary>
        /// Phase-specific timeouts.
        /// </summary>
        TimeoutPolicy Timeouts { get; set; }

        /// <summary>
        /// Explicit key-to-origin pinning rules.
        /// </summary>
        List<PinningRule> PinningRules { get; set; }
    }
}
