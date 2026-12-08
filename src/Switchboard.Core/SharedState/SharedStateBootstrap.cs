#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using SyslogLogging;
    using Switchboard.Core.Services;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Startup wiring for the shared state store: creates it from <see cref="SwitchboardSettings.SharedState"/>, hands
    /// it to the gateway's shared rate limiter and learned affinity, registers it for <c>switchboard_shared_state_up</c>,
    /// opens a remote store's connection in the background, and warns about store settings the server cannot honor and
    /// about endpoints that rely on shared state while the store shares nothing. Thread-safe.
    /// </summary>
    public static class SharedStateBootstrap
    {
        #region Public-Methods

        /// <summary>
        /// Create the store and attach it to the gateway.
        /// </summary>
        /// <param name="settings">Settings. Cannot be null.</param>
        /// <param name="gateway">Gateway service. Cannot be null.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <returns>The store; the caller disposes it (after the gateway). Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings or gateway is null.</exception>
        /// <exception cref="ArgumentException">Thrown when a Redis or PepperX endpoint cannot be parsed.</exception>
        public static ISharedStateStore Start(SwitchboardSettings settings, GatewayService gateway, LoggingModule? logging)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(gateway);

            ISharedStateStore store = SharedStateStoreFactory.Create(settings.SharedState, logging);
            SharedStateTelemetry.SetStore(store);
            if (store is InstrumentedSharedStateStore instrumented) instrumented.Analytics = gateway.Analytics;
            gateway.SharedRateLimiter = new SharedRateLimiter(store, gateway.RateLimiter, logging);
            gateway.LearnedAffinity = new LearnedAffinityService(store, logging);
            logging?.Info("[SwitchboardDaemon] shared state store: " + store.Name);
            foreach (string warning in SharedStateValidator.StoreWarnings(settings.SharedState))
                logging?.Warn("[SwitchboardDaemon] " + warning);

            // Connect now rather than on the first request, so the health gauge is meaningful from the start.
            if (store.IsShared) _ = store.PingAsync();

            foreach (ApiEndpoint endpoint in settings.Endpoints)
            {
                if (endpoint == null) continue;
                foreach (string warning in SharedStateValidator.Warnings(settings.SharedState.Store, endpoint))
                    logging?.Warn("[SwitchboardDaemon] endpoint " + endpoint.Identifier + ": " + warning);
            }

            return store;
        }

        /// <summary>
        /// Detach and dispose a store created by <see cref="Start(SwitchboardSettings, GatewayService, LoggingModule)"/>.
        /// </summary>
        /// <param name="store">Store; null does nothing.</param>
        public static void Stop(ISharedStateStore? store)
        {
            if (store == null) return;
            SharedStateTelemetry.ClearStore(store);
            store.Dispose();
        }

        #endregion
    }
}
