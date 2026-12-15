#nullable enable

namespace Switchboard.Core.Policies
{
    using System.Collections.Generic;

    /// <summary>
    /// A standalone bundle of every endpoint policy, used to persist policies as a single JSON document
    /// (the <c>policies_json</c> column) and to exchange them between models. Members are never null.
    /// </summary>
    public class EndpointPolicySet : IEndpointPolicies
    {
        #region Public-Members

        /// <inheritdoc />
        public List<string> Hosts
        {
            get => _Hosts;
            set => _Hosts = value ?? new List<string>();
        }

        /// <inheritdoc />
        public List<MatchCondition> MatchConditions
        {
            get => _MatchConditions;
            set => _MatchConditions = value ?? new List<MatchCondition>();
        }

        /// <inheritdoc />
        public MatchExpression? Match { get; set; } = null;

        /// <inheritdoc />
        public List<HeaderRule> HeaderRules
        {
            get => _HeaderRules;
            set => _HeaderRules = value ?? new List<HeaderRule>();
        }

        /// <inheritdoc />
        public RateLimitPolicy RateLimit
        {
            get => _RateLimit;
            set => _RateLimit = value ?? new RateLimitPolicy();
        }

        /// <inheritdoc />
        public CorsPolicy? Cors { get; set; } = null;

        /// <inheritdoc />
        public AffinityPolicy Affinity
        {
            get => _Affinity;
            set => _Affinity = value ?? new AffinityPolicy();
        }

        /// <inheritdoc />
        public EndpointAuthenticationPolicy Authentication
        {
            get => _Authentication;
            set => _Authentication = value ?? new EndpointAuthenticationPolicy();
        }

        /// <inheritdoc />
        public IpFilterPolicy IpFilter
        {
            get => _IpFilter;
            set => _IpFilter = value ?? new IpFilterPolicy();
        }

        /// <inheritdoc />
        public MaintenancePolicy Maintenance
        {
            get => _Maintenance;
            set => _Maintenance = value ?? new MaintenancePolicy();
        }

        /// <inheritdoc />
        public RetryPolicy RetryPolicy
        {
            get => _RetryPolicy;
            set => _RetryPolicy = value ?? new RetryPolicy();
        }

        /// <inheritdoc />
        public TimeoutPolicy Timeouts
        {
            get => _Timeouts;
            set => _Timeouts = value ?? new TimeoutPolicy();
        }

        /// <inheritdoc />
        public CompressionPolicy Compression
        {
            get => _Compression;
            set => _Compression = value ?? new CompressionPolicy();
        }

        /// <inheritdoc />
        public CachePolicy Cache
        {
            get => _Cache;
            set => _Cache = value ?? new CachePolicy();
        }

        /// <inheritdoc />
        public List<PinningRule> PinningRules
        {
            get => _PinningRules;
            set => _PinningRules = value ?? new List<PinningRule>();
        }

        /// <summary>
        /// Request history volume controls. Null (the default) inherits.
        /// </summary>
        public HistoryPolicy? History { get; set; } = null;

        /// <inheritdoc />
        public EndpointHooksPolicy Hooks
        {
            get => _Hooks;
            set => _Hooks = value ?? new EndpointHooksPolicy();
        }

        /// <inheritdoc />
        public LoadBalancingKeyPolicy LoadBalancingKey
        {
            get => _LoadBalancingKey;
            set => _LoadBalancingKey = value ?? new LoadBalancingKeyPolicy();
        }

        /// <inheritdoc />
        public EndpointActionEnum Action { get; set; } = EndpointActionEnum.Proxy;

        /// <inheritdoc />
        public StaticResponse? Respond { get; set; } = null;

        /// <inheritdoc />
        public RedirectResponse? Redirect { get; set; } = null;

        /// <inheritdoc />
        public List<ResponseRule> ResponseRules
        {
            get => _ResponseRules;
            set => _ResponseRules = value ?? new List<ResponseRule>();
        }

        /// <inheritdoc />
        public OpenApiEndpointMetadata OpenApiDocumentation
        {
            get => _OpenApiDocumentation;
            set => _OpenApiDocumentation = value ?? new OpenApiEndpointMetadata();
        }

        #endregion

        #region Private-Members

        private List<string> _Hosts = new List<string>();
        private List<MatchCondition> _MatchConditions = new List<MatchCondition>();
        private List<HeaderRule> _HeaderRules = new List<HeaderRule>();
        private RateLimitPolicy _RateLimit = new RateLimitPolicy();
        private AffinityPolicy _Affinity = new AffinityPolicy();
        private EndpointAuthenticationPolicy _Authentication = new EndpointAuthenticationPolicy();
        private IpFilterPolicy _IpFilter = new IpFilterPolicy();
        private MaintenancePolicy _Maintenance = new MaintenancePolicy();
        private RetryPolicy _RetryPolicy = new RetryPolicy();
        private TimeoutPolicy _Timeouts = new TimeoutPolicy();
        private CompressionPolicy _Compression = new CompressionPolicy();
        private CachePolicy _Cache = new CachePolicy();
        private List<PinningRule> _PinningRules = new List<PinningRule>();
        private EndpointHooksPolicy _Hooks = new EndpointHooksPolicy();
        private LoadBalancingKeyPolicy _LoadBalancingKey = new LoadBalancingKeyPolicy();
        private List<ResponseRule> _ResponseRules = new List<ResponseRule>();
        private OpenApiEndpointMetadata _OpenApiDocumentation = new OpenApiEndpointMetadata();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public EndpointPolicySet()
        {
        }

        /// <summary>
        /// Instantiate as an independent copy of another model's policies.
        /// </summary>
        /// <param name="source">Source policies.</param>
        /// <returns>Policy set.</returns>
        /// <exception cref="System.ArgumentNullException">Thrown when source is null.</exception>
        public static EndpointPolicySet From(IEndpointPolicies source)
        {
            EndpointPolicySet set = new EndpointPolicySet();
            PolicyCloner.CopyEndpointPolicies(source, set);
            return set;
        }

        /// <summary>
        /// Serialize a model's policies for storage.
        /// </summary>
        /// <param name="source">Source policies.</param>
        /// <returns>JSON text.</returns>
        /// <exception cref="System.ArgumentNullException">Thrown when source is null.</exception>
        public static string ToJson(IEndpointPolicies source)
        {
            return PolicyCloner.Serialize(From(source)) ?? "{}";
        }

        /// <summary>
        /// Apply stored policies to a model. Null, empty, or malformed JSON applies the defaults.
        /// </summary>
        /// <param name="json">JSON text; may be null.</param>
        /// <param name="target">Target model.</param>
        /// <exception cref="System.ArgumentNullException">Thrown when target is null.</exception>
        public static void ApplyJson(string? json, IEndpointPolicies target)
        {
            EndpointPolicySet set = PolicyCloner.Deserialize<EndpointPolicySet>(json) ?? new EndpointPolicySet();
            PolicyCloner.CopyEndpointPolicies(set, target);
        }

        #endregion
    }
}
