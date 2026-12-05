#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// A standalone bundle of every origin policy, used to persist policies as a single JSON document
    /// (the <c>policies_json</c> column). Members are never null.
    /// </summary>
    public class OriginPolicySet : IOriginPolicies
    {
        #region Public-Members

        /// <inheritdoc />
        public HealthCheckRules HealthCheckRules
        {
            get => _HealthCheckRules;
            set => _HealthCheckRules = value ?? new HealthCheckRules();
        }

        /// <inheritdoc />
        public OriginConnectionSettings Connection
        {
            get => _Connection;
            set => _Connection = value ?? new OriginConnectionSettings();
        }

        #endregion

        #region Private-Members

        private HealthCheckRules _HealthCheckRules = new HealthCheckRules();
        private OriginConnectionSettings _Connection = new OriginConnectionSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OriginPolicySet()
        {
        }

        /// <summary>
        /// Serialize a model's policies for storage.
        /// </summary>
        /// <param name="source">Source policies.</param>
        /// <returns>JSON text.</returns>
        /// <exception cref="System.ArgumentNullException">Thrown when source is null.</exception>
        public static string ToJson(IOriginPolicies source)
        {
            OriginPolicySet set = new OriginPolicySet();
            PolicyCloner.CopyOriginPolicies(source, set);
            return PolicyCloner.Serialize(set) ?? "{}";
        }

        /// <summary>
        /// Apply stored policies to a model. Null, empty, or malformed JSON applies the defaults.
        /// </summary>
        /// <param name="json">JSON text; may be null.</param>
        /// <param name="target">Target model.</param>
        /// <exception cref="System.ArgumentNullException">Thrown when target is null.</exception>
        public static void ApplyJson(string? json, IOriginPolicies target)
        {
            OriginPolicySet set = PolicyCloner.Deserialize<OriginPolicySet>(json) ?? new OriginPolicySet();
            PolicyCloner.CopyOriginPolicies(set, target);
        }

        #endregion
    }
}
