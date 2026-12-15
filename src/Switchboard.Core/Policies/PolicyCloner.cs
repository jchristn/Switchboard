#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Deep-copies policy objects between runtime and persisted models, and serializes them for storage and
    /// change detection. Copies never share references, so editing a persisted configuration cannot mutate
    /// a live endpoint mid-request. Thread-safe.
    /// </summary>
    public static class PolicyCloner
    {
        #region Public-Members

        /// <summary>
        /// JSON options used for policy storage: property names as declared, enums as strings, nulls omitted.
        /// </summary>
        public static JsonSerializerOptions JsonOptions
        {
            get => _JsonOptions;
        }

        #endregion

        #region Private-Members

        private static readonly JsonSerializerOptions _JsonOptions = CreateOptions();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Serialize a value for storage. Null serializes to null.
        /// </summary>
        /// <param name="value">Value; may be null.</param>
        /// <returns>JSON text, or null.</returns>
        public static string? Serialize(object? value)
        {
            if (value == null) return null;
            return JsonSerializer.Serialize(value, value.GetType(), _JsonOptions);
        }

        /// <summary>
        /// Deserialize stored JSON. Null, empty, or malformed JSON yields the type's default.
        /// </summary>
        /// <typeparam name="T">Target type.</typeparam>
        /// <param name="json">JSON text; may be null.</param>
        /// <returns>The value, or default.</returns>
        public static T? Deserialize<T>(string? json)
        {
            if (String.IsNullOrWhiteSpace(json)) return default;
            try
            {
                return JsonSerializer.Deserialize<T>(json, _JsonOptions);
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is NotSupportedException)
            {
                return default;
            }
        }

        /// <summary>
        /// Deep-copy a value via a JSON round trip. Null yields null.
        /// </summary>
        /// <typeparam name="T">Type.</typeparam>
        /// <param name="value">Value; may be null.</param>
        /// <returns>An independent copy, or null.</returns>
        public static T? Clone<T>(T? value) where T : class
        {
            if (value == null) return null;
            string json = JsonSerializer.Serialize(value, _JsonOptions);
            return JsonSerializer.Deserialize<T>(json, _JsonOptions);
        }

        /// <summary>
        /// Copy every endpoint policy from one model to another as independent copies.
        /// </summary>
        /// <param name="from">Source.</param>
        /// <param name="to">Destination.</param>
        /// <exception cref="ArgumentNullException">Thrown when either argument is null.</exception>
        public static void CopyEndpointPolicies(IEndpointPolicies from, IEndpointPolicies to)
        {
            ArgumentNullException.ThrowIfNull(from);
            ArgumentNullException.ThrowIfNull(to);

            to.Hosts = Clone(from.Hosts) ?? new List<string>();
            to.MatchConditions = Clone(from.MatchConditions) ?? new List<MatchCondition>();
            to.Match = Clone(from.Match);
            to.HeaderRules = Clone(from.HeaderRules) ?? new List<HeaderRule>();
            to.RateLimit = Clone(from.RateLimit) ?? new RateLimitPolicy();
            to.Cors = Clone(from.Cors);
            to.Affinity = Clone(from.Affinity) ?? new AffinityPolicy();
            to.Authentication = Clone(from.Authentication) ?? new EndpointAuthenticationPolicy();
            to.IpFilter = Clone(from.IpFilter) ?? new IpFilterPolicy();
            to.Maintenance = Clone(from.Maintenance) ?? new MaintenancePolicy();
            to.RetryPolicy = Clone(from.RetryPolicy) ?? new RetryPolicy();
            to.Timeouts = Clone(from.Timeouts) ?? new TimeoutPolicy();
            to.Compression = Clone(from.Compression) ?? new CompressionPolicy();
            to.Cache = Clone(from.Cache) ?? new CachePolicy();
            to.PinningRules = Clone(from.PinningRules) ?? new List<PinningRule>();
            to.History = Clone(from.History);
            to.Hooks = Clone(from.Hooks) ?? new EndpointHooksPolicy();
            to.LoadBalancingKey = Clone(from.LoadBalancingKey) ?? new LoadBalancingKeyPolicy();
            to.Action = from.Action;
            to.Respond = Clone(from.Respond);
            to.Redirect = Clone(from.Redirect);
            to.ResponseRules = Clone(from.ResponseRules) ?? new List<ResponseRule>();
            to.OpenApiDocumentation = Clone(from.OpenApiDocumentation) ?? new OpenApiEndpointMetadata();
        }

        /// <summary>
        /// Copy every origin policy from one model to another as independent copies.
        /// </summary>
        /// <param name="from">Source.</param>
        /// <param name="to">Destination.</param>
        /// <exception cref="ArgumentNullException">Thrown when either argument is null.</exception>
        public static void CopyOriginPolicies(IOriginPolicies from, IOriginPolicies to)
        {
            ArgumentNullException.ThrowIfNull(from);
            ArgumentNullException.ThrowIfNull(to);

            to.HealthCheckRules = Clone(from.HealthCheckRules) ?? new HealthCheckRules();
            to.Connection = Clone(from.Connection) ?? new OriginConnectionSettings();
        }

        /// <summary>
        /// Build a stable signature of every endpoint policy, used for change detection.
        /// </summary>
        /// <param name="policies">Policies.</param>
        /// <returns>Signature text.</returns>
        /// <exception cref="ArgumentNullException">Thrown when the argument is null.</exception>
        public static string EndpointSignature(IEndpointPolicies policies)
        {
            ArgumentNullException.ThrowIfNull(policies);
            return String.Join("|",
                Serialize(policies.Hosts),
                Serialize(policies.MatchConditions),
                Serialize(policies.HeaderRules),
                Serialize(policies.RateLimit),
                Serialize(policies.Cors) ?? "inherit",
                Serialize(policies.Affinity),
                Serialize(policies.Authentication),
                Serialize(policies.IpFilter),
                Serialize(policies.Maintenance),
                Serialize(policies.RetryPolicy),
                Serialize(policies.Timeouts),
                Serialize(policies.Compression),
                Serialize(policies.Cache),
                Serialize(policies.PinningRules),
                Serialize(policies.History) ?? "inherit",
                Serialize(policies.Hooks),
                Serialize(policies.Match) ?? "none",
                Serialize(policies.LoadBalancingKey),
                policies.Action.ToString(),
                Serialize(policies.Respond) ?? "none",
                Serialize(policies.Redirect) ?? "none",
                Serialize(policies.ResponseRules),
                Serialize(policies.OpenApiDocumentation));
        }

        /// <summary>
        /// Build a stable signature of every origin policy, used for change detection.
        /// </summary>
        /// <param name="policies">Policies.</param>
        /// <returns>Signature text.</returns>
        /// <exception cref="ArgumentNullException">Thrown when the argument is null.</exception>
        public static string OriginSignature(IOriginPolicies policies)
        {
            ArgumentNullException.ThrowIfNull(policies);
            return Serialize(policies.HealthCheckRules) + "|" + Serialize(policies.Connection);
        }

        #endregion

        #region Private-Methods

        private static JsonSerializerOptions CreateOptions()
        {
            JsonSerializerOptions options = new JsonSerializerOptions
            {
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                PropertyNameCaseInsensitive = true,
                WriteIndented = false
            };
            options.Converters.Add(new JsonStringEnumConverter());
            return options;
        }

        #endregion
    }
}
