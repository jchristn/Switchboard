#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Warnings about endpoint policies that rely on shared state while the store shares nothing with other instances
    /// (the Memory store, or a host store whose <see cref="ISharedStateStore.IsShared"/> is false; used at startup, by
    /// <c>POST /config/validate</c>, and by <c>ApplyConfigurationAsync</c>, code <c>SharedStateNotShared</c>), and about store settings
    /// the server cannot honor (used at startup). Stateless and thread-safe.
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
        /// Warnings for one endpoint's policies, by the configured store. The same as
        /// <see cref="Warnings(bool, IEndpointPolicies)"/> with <c>store != Memory</c>.
        /// </summary>
        /// <param name="store">The configured shared state store.</param>
        /// <param name="policies">The endpoint's policies; null returns no warnings.</param>
        /// <returns>Warning messages, without the endpoint name; never null.</returns>
        public static List<string> Warnings(SharedStateStoreEnum store, IEndpointPolicies? policies)
        {
            return Warnings(store != SharedStateStoreEnum.Memory, policies);
        }

        /// <summary>
        /// Warnings for one endpoint's policies, by what the effective store does (7.2.0): a host-supplied store
        /// (<see cref="SwitchboardHostOptions.SharedStateStore"/>) is judged by its <see cref="ISharedStateStore.IsShared"/>.
        /// </summary>
        /// <param name="storeIsShared">True when the effective store keeps state other instances can see.</param>
        /// <param name="policies">The endpoint's policies; null returns no warnings.</param>
        /// <returns>Warning messages, without the endpoint name; never null.</returns>
        public static List<string> Warnings(bool storeIsShared, IEndpointPolicies? policies)
        {
            return Warnings(storeIsShared, storeIsShared, policies);
        }

        /// <summary>
        /// Warnings about the store's own settings: a password set for PepperX, which has no authentication on its RESP
        /// port, so the password protects nothing.
        /// </summary>
        /// <param name="settings">Shared state settings; null returns no warnings.</param>
        /// <returns>Warning messages; never null.</returns>
        public static List<string> StoreWarnings(SharedStateSettings? settings)
        {
            List<string> warnings = new List<string>();
            if (settings == null) return warnings;

            if (settings.Store == SharedStateStoreEnum.PepperX && !String.IsNullOrEmpty(settings.PepperX.Password))
                warnings.Add("SharedState.PepperX.Password is set, but PepperX has no authentication on its RESP port: the password is not checked and protects nothing. Keep the PepperX RESP port on a private network.");

            return warnings;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Warnings for one endpoint's policies when shared rate limits and learned affinity use different stores
        /// (<see cref="SwitchboardHostOptions.LearnedAffinityStore"/>).
        /// </summary>
        /// <param name="rateLimitStoreIsShared">True when the store of shared rate limits is shared.</param>
        /// <param name="affinityStoreIsShared">True when the store of learned affinity is shared.</param>
        /// <param name="policies">The endpoint's policies; null returns no warnings.</param>
        /// <returns>Warning messages, without the endpoint name; never null.</returns>
        internal static List<string> Warnings(bool rateLimitStoreIsShared, bool affinityStoreIsShared, IEndpointPolicies? policies)
        {
            List<string> warnings = new List<string>();
            if (policies == null) return warnings;

            if (!affinityStoreIsShared && !String.IsNullOrWhiteSpace(policies.Affinity?.LearnFromResponseHeader))
                warnings.Add("Affinity.LearnFromResponseHeader is kept in a shared state store that is not shared (the Memory store, or a host store whose IsShared is false), so each Switchboard instance learns on its own. Behind more than one instance, set SharedState.Store to Redis or PepperX, or supply a shared store from the host.");

            if (!rateLimitStoreIsShared && policies.RateLimit != null && policies.RateLimit.Enabled && policies.RateLimit.Scope == RateLimitScopeEnum.Shared)
                warnings.Add("RateLimit.Scope Shared counts in a shared state store that is not shared (the Memory store, or a host store whose IsShared is false), so each Switchboard instance counts on its own. Behind more than one instance, set SharedState.Store to Redis or PepperX, or supply a shared store from the host.");

            return warnings;
        }

        #endregion
    }
}
