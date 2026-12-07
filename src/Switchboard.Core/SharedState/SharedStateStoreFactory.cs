#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using SyslogLogging;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Creates the shared state store named by <see cref="SharedStateSettings"/>, wrapped with telemetry. Thread-safe.
    /// </summary>
    public static class SharedStateStoreFactory
    {
        #region Public-Methods

        /// <summary>
        /// Create the store. Remote stores do not connect until first used.
        /// </summary>
        /// <param name="settings">Settings. Cannot be null.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <returns>The store, wrapped in an <see cref="InstrumentedSharedStateStore"/>; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        /// <exception cref="ArgumentException">Thrown when a Redis or PepperX endpoint cannot be parsed.</exception>
        public static ISharedStateStore Create(SharedStateSettings settings, LoggingModule? logging)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ISharedStateStore inner;
            switch (settings.Store)
            {
                case SharedStateStoreEnum.PepperX:
                    inner = new RedisSharedStateStore("pepperx", settings.PepperX, logging);
                    break;
                case SharedStateStoreEnum.Redis:
                    inner = new RedisSharedStateStore("redis", settings.Redis, logging);
                    break;
                default:
                    inner = new MemorySharedStateStore(settings.MemoryMaxEntries);
                    break;
            }
            return new InstrumentedSharedStateStore(inner);
        }

        #endregion
    }
}
