#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Warnings about endpoint policies that rely on shared state while the store shares nothing with other instances.
    /// Used at startup and by <c>POST /config/validate</c> (code <c>SharedStateNotShared</c>). Stateless and thread-safe.
    /// </summary>
    public static class SharedStateValidator
    {
        #region Public-Members

        /// <summary>
        /// Warning code used by <c>/config/validate</c>.
        /// </summary>
        public const string WarningCode = "SharedStateNotShared";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Warnings for one endpoint's policies.
        /// </summary>
        /// <param name="store">The configured shared state store.</param>
        /// <param name="policies">The endpoint's policies; null returns no warnings.</param>
        /// <returns>Warning messages, without the endpoint name; never null.</returns>
        public static List<string> Warnings(SharedStateStoreEnum store, IEndpointPolicies? policies)
        {
            List<string> warnings = new List<string>();
            if (policies == null || store != SharedStateStoreEnum.Memory) return warnings;

            if (!String.IsNullOrWhiteSpace(policies.Affinity?.LearnFromResponseHeader))
                warnings.Add("Affinity.LearnFromResponseHeader is kept in the Memory shared state store, so each Switchboard instance learns on its own. Behind more than one instance, set SharedState.Store to Redis or PepperX.");

            if (policies.RateLimit != null && policies.RateLimit.Enabled && policies.RateLimit.Scope == RateLimitScopeEnum.Shared)
                warnings.Add("RateLimit.Scope Shared counts in the Memory shared state store, so each Switchboard instance counts on its own. Behind more than one instance, set SharedState.Store to Redis or PepperX.");

            return warnings;
        }

        #endregion
    }
}
