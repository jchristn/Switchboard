#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Services;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Startup wiring for the shared state store: creates it from <see cref="SwitchboardSettings.SharedState"/> (or adopts
    /// a host-supplied store, 7.2.0), hands
    /// it to the gateway's shared rate limiter and learned affinity, registers it for <c>switchboard_shared_state_up</c>,
    /// opens a remote store's connection in the background, and warns about store settings the server cannot honor and
    /// about endpoints that rely on shared state while the store shares nothing. Thread-safe.
    /// </summary>
    public static class SharedStateBootstrap
    {
        #region Public-Methods

        /// <summary>
        /// Create the store and attach it to the gateway. The same as
        /// <see cref="Start(SwitchboardSettings, GatewayService, LoggingModule, ISharedStateStore, ISharedStateStore, int)"/>
        /// with no host stores.
        /// </summary>
        /// <param name="settings">Settings. Cannot be null.</param>
        /// <param name="gateway">Gateway service. Cannot be null.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <returns>The store; the caller disposes it (after the gateway). Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings or gateway is null.</exception>
        /// <exception cref="ArgumentException">Thrown when a Redis or PepperX endpoint cannot be parsed.</exception>
        public static ISharedStateStore Start(SwitchboardSettings settings, GatewayService gateway, LoggingModule? logging)
        {
            return Start(settings, gateway, logging, null, null, HostSharedStateStore.DefaultTimeoutMs);
        }

        /// <summary>
        /// Create or adopt the stores and attach them to the gateway (7.2.0). A host store
        /// (<paramref name="hostStore"/>) is used instead of the store named by <c>SharedState.Store</c>, whose settings
        /// are then ignored; <paramref name="hostAffinityStore"/>, when set, is used for learned affinity only. Host stores
        /// are wrapped so that every operation is bounded by <paramref name="hostStoreTimeoutMs"/> and instrumented like
        /// the built-in stores, and are never disposed: <see cref="Stop(ISharedStateStore)"/> disposes only stores this
        /// method created.
        /// </summary>
        /// <param name="settings">Settings. Cannot be null.</param>
        /// <param name="gateway">Gateway service. Cannot be null.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="hostStore">Host store for rate limits and learned affinity; null builds the store from the
        /// settings.</param>
        /// <param name="hostAffinityStore">Host store for learned affinity only; null uses the other store.</param>
        /// <param name="hostStoreTimeoutMs">Operation timeout for host stores, in milliseconds. Values are clamped to 50
        /// through 60000.</param>
        /// <returns>The store of shared rate limits (and of learned affinity unless <paramref name="hostAffinityStore"/>
        /// is set; that one is <c>gateway.LearnedAffinity.Store</c>); the caller passes both to
        /// <see cref="Stop(ISharedStateStore)"/> (after the gateway). Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings or gateway is null.</exception>
        /// <exception cref="ArgumentException">Thrown when a Redis or PepperX endpoint cannot be parsed.</exception>
        public static ISharedStateStore Start(
            SwitchboardSettings settings,
            GatewayService gateway,
            LoggingModule? logging,
            ISharedStateStore? hostStore,
            ISharedStateStore? hostAffinityStore,
            int hostStoreTimeoutMs)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(gateway);

            ISharedStateStore store = hostStore != null
                ? WrapHostStore(hostStore, hostStoreTimeoutMs)
                : SharedStateStoreFactory.Create(settings.SharedState, logging);
            ISharedStateStore affinityStore = store;
            if (hostAffinityStore != null && !ReferenceEquals(hostAffinityStore, hostStore))
                affinityStore = WrapHostStore(hostAffinityStore, hostStoreTimeoutMs);

            SharedStateTelemetry.SetStore(store);
            if (store is InstrumentedSharedStateStore instrumented) instrumented.Analytics = gateway.Analytics;
            if (affinityStore is InstrumentedSharedStateStore affinityInstrumented) affinityInstrumented.Analytics = gateway.Analytics;
            gateway.SharedRateLimiter = new SharedRateLimiter(store, gateway.RateLimiter, logging);
            gateway.LearnedAffinity = new LearnedAffinityService(affinityStore, logging);

            if (hostStore != null)
            {
                logging?.Info("[SwitchboardDaemon] shared state store: " + HostSharedStateStore.DisplayName(hostStore)
                    + " (supplied by the host; SharedState.Store and its settings are ignored)");
            }
            else
            {
                logging?.Info("[SwitchboardDaemon] shared state store: " + store.Name);
                foreach (string warning in SharedStateValidator.StoreWarnings(settings.SharedState))
                    logging?.Warn("[SwitchboardDaemon] " + warning);
            }
            if (!ReferenceEquals(affinityStore, store))
                logging?.Info("[SwitchboardDaemon] learned affinity store: " + HostSharedStateStore.DisplayName(hostAffinityStore) + " (supplied by the host)");

            // Connect now rather than on the first request, so the health gauge is meaningful from the start.
            if (store.IsShared) _ = PingQuietlyAsync(store);
            if (!ReferenceEquals(affinityStore, store) && affinityStore.IsShared) _ = PingQuietlyAsync(affinityStore);

            bool storeShared = store.IsShared;
            bool affinityShared = affinityStore.IsShared;
            foreach (ApiEndpoint endpoint in settings.Endpoints)
            {
                if (endpoint == null) continue;
                foreach (string warning in SharedStateValidator.Warnings(storeShared, affinityShared, endpoint))
                    logging?.Warn("[SwitchboardDaemon] endpoint " + endpoint.Identifier + ": " + warning);
            }

            return store;
        }

        /// <summary>
        /// Detach and dispose a store returned by <see cref="Start(SwitchboardSettings, GatewayService, LoggingModule)"/>
        /// or its overload. A host store is detached but not disposed: its wrapper's dispose does not reach it.
        /// </summary>
        /// <param name="store">Store; null does nothing.</param>
        public static void Stop(ISharedStateStore? store)
        {
            if (store == null) return;
            SharedStateTelemetry.ClearStore(store);
            store.Dispose();
        }

        #endregion

        #region Private-Methods

        private static ISharedStateStore WrapHostStore(ISharedStateStore hostStore, int timeoutMs)
        {
            return new InstrumentedSharedStateStore(new HostSharedStateStore(hostStore, timeoutMs));
        }

        private static async Task PingQuietlyAsync(ISharedStateStore store)
        {
            try
            {
                await store.PingAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The health gauge and the first operations report the failure.
            }
        }

        #endregion
    }
}
