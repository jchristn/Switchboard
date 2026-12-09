#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using Switchboard.Core.Models;

    /// <summary>
    /// Management API reporting of host-supplied shared state stores (7.2.0): the settings view names them as
    /// <c>host:&lt;Name&gt;</c>, explains that <c>SharedState</c> settings do not apply while one is in use, and
    /// <c>POST /config/validate</c> judges <c>SharedStateNotShared</c> by the effective stores.
    /// </summary>
    public partial class ManagementService
    {
        #region Internal-Members

        /// <summary>
        /// The host-supplied shared state store as reported by the settings view (<c>host:&lt;Name&gt;</c>), or null when
        /// the store is built from <c>SharedState.Store</c>. Set by the daemon.
        /// </summary>
        internal string? HostSharedStateStoreName { get; set; } = null;

        /// <summary>
        /// The host-supplied store used for learned affinity (<c>host:&lt;Name&gt;</c>), or null when learned affinity
        /// uses the store built from <c>SharedState.Store</c>. Set by the daemon.
        /// </summary>
        internal string? HostLearnedAffinityStoreName { get; set; } = null;

        /// <summary>
        /// Whether the effective stores of shared rate limits and of learned affinity are shared with other instances, for
        /// <c>SharedStateNotShared</c>. Null derives both from <c>SharedState.Store</c>. Set by the daemon.
        /// </summary>
        internal Func<(bool StoreShared, bool AffinityStoreShared)>? SharedStateSharing { get; set; } = null;

        #endregion

        #region Private-Methods-SharedState

        // Name the host stores in the settings view, and say that SharedState changes are stored but do not apply here.
        private void DescribeHostStores(SettingsResponse view)
        {
            string? store = HostSharedStateStoreName;
            string? affinity = HostLearnedAffinityStoreName;
            if (store == null && affinity == null) return;

            view.SharedStateStoreInUse = store;
            view.LearnedAffinityStoreInUse = affinity;
            view.RestartRequiredNote = store != null
                ? "SharedState is stored and takes effect after a restart only on an instance without a host store: this instance uses the shared state store supplied by the host application (" + store + ")."
                : "SharedState takes effect after a restart for shared rate limits only: learned affinity on this instance uses the store supplied by the host application (" + affinity + ").";
        }

        private (bool? StoreShared, bool? AffinityStoreShared) EffectiveSharing()
        {
            Func<(bool StoreShared, bool AffinityStoreShared)>? source = SharedStateSharing;
            if (source == null) return (null, null);
            (bool storeShared, bool affinityShared) = source();
            return (storeShared, affinityShared);
        }

        #endregion
    }
}
