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
        /// At most 64 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxHosts"/>); the management API rejects more with 400.
        /// </summary>
        List<string> Hosts { get; set; }

        /// <summary>
        /// Additional conditions every route of the endpoint requires.
        /// At most 64 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxMatchConditions"/>); the management API rejects more with 400.
        /// </summary>
        List<MatchCondition> MatchConditions { get; set; }

        /// <summary>
        /// Composable match expression (7.4.0): All (AND), Any (OR), and Not groups over conditions
        /// (<see cref="MatchExpression"/>). Combined with <c>MatchConditions</c> by AND: both must hold for the endpoint's
        /// routes to match, and an endpoint with either is tried before endpoints without conditions in its host tier.
        /// Null (the default) adds no condition. At most <see cref="Switchboard.Core.Policies.PolicyValidator.MaxMatchExpressionDepth"/>
        /// levels and <see cref="Switchboard.Core.Policies.PolicyValidator.MaxMatchExpressionNodes"/> nodes; the management
        /// API rejects more with 400.
        /// </summary>
        MatchExpression? Match { get; set; }

        /// <summary>
        /// Request and response header rules.
        /// At most 128 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxHeaderRules"/>); the management API rejects more with 400.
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
        /// Response compression.
        /// </summary>
        CompressionPolicy Compression { get; set; }

        /// <summary>
        /// Response caching.
        /// </summary>
        CachePolicy Cache { get; set; }

        /// <summary>
        /// Explicit key-to-origin pinning rules.
        /// At most 64 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxPinningRules"/>); the management API rejects more with 400.
        /// </summary>
        List<PinningRule> PinningRules { get; set; }

        /// <summary>
        /// Request history volume controls. Null inherits the default (see <see cref="HistoryPolicyResolver"/>).
        /// </summary>
        HistoryPolicy? History { get; set; }

        /// <summary>
        /// Hook settings: the decision handler, WebSocket interceptor, and their limits (<see cref="EndpointHooksPolicy"/>).
        /// Never null.
        /// </summary>
        EndpointHooksPolicy Hooks { get; set; }

        /// <summary>
        /// The request key hashed by the <see cref="LoadBalancingMode.Hash"/> mode, and the mode used for a request without
        /// it (<see cref="LoadBalancingKeyPolicy"/>; 7.4.0). Ignored by the other modes. Never null.
        /// </summary>
        LoadBalancingKeyPolicy LoadBalancingKey { get; set; }

        /// <summary>
        /// What the endpoint does with a request its policies let through (7.4.0): <see cref="EndpointActionEnum.Proxy"/>
        /// (the default) sends it to an origin; <see cref="EndpointActionEnum.Respond"/> and
        /// <see cref="EndpointActionEnum.Redirect"/> answer it from <see cref="Respond"/> or <see cref="Redirect"/> without an
        /// origin. An endpoint that does not proxy must not list origins.
        /// </summary>
        EndpointActionEnum Action { get; set; }

        /// <summary>
        /// The response of an endpoint whose <see cref="Action"/> is <see cref="EndpointActionEnum.Respond"/> (7.4.0). Null
        /// (the default) answers such an endpoint with an empty 200.
        /// </summary>
        StaticResponse? Respond { get; set; }

        /// <summary>
        /// The redirect of an endpoint whose <see cref="Action"/> is <see cref="EndpointActionEnum.Redirect"/> (7.4.0); required
        /// by validation for that action. Default is null.
        /// </summary>
        RedirectResponse? Redirect { get; set; }

        /// <summary>
        /// Origin response interception (7.4.0): rules evaluated in order on the final origin response; the first whose
        /// <c>Match</c> holds replaces the response (<see cref="ResponseRule"/>). Empty (the default) relays every response.
        /// At most <see cref="Switchboard.Core.Policies.PolicyValidator.MaxResponseRules"/> entries; the management API
        /// rejects more with 400.
        /// </summary>
        List<ResponseRule> ResponseRules { get; set; }

        /// <summary>
        /// OpenAPI documentation of the endpoint's routes, by HTTP method and URL pattern (stored with the policies since
        /// 7.4.1). Used only to build the gateway's OpenAPI document; it never changes how a request is handled. An entry
        /// that matches no route of the endpoint is reported with the validation warning <c>OpenApiRouteNotFound</c>. Never
        /// null.
        /// </summary>
        OpenApiEndpointMetadata OpenApiDocumentation { get; set; }
    }
}
