#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Where Switchboard keeps state that several instances may need to agree on: the counters of rate limits with
    /// <c>Scope</c> <c>Shared</c>, and affinity learned from response headers. The default,
    /// <see cref="SharedStateStoreEnum.Memory"/>, keeps both in this process only. Changes require a restart.
    /// </summary>
    public class SharedStateSettings
    {
        #region Public-Members

        /// <summary>
        /// The store. Default is <see cref="SharedStateStoreEnum.Memory"/>.
        /// </summary>
        public SharedStateStoreEnum Store { get; set; } = SharedStateStoreEnum.Memory;

        /// <summary>
        /// Most keys the memory store holds. When a write would pass it, expired keys are dropped first, then the keys
        /// closest to expiry. Default is 1,000,000. Minimum is 1,000. Maximum is 100,000,000. Values are clamped.
        /// </summary>
        public int MemoryMaxEntries
        {
            get => _MemoryMaxEntries;
            set => _MemoryMaxEntries = Math.Clamp(value, 1000, 100000000);
        }

        /// <summary>
        /// The PepperX node's RESP port, used when <see cref="Store"/> is <see cref="SharedStateStoreEnum.PepperX"/>.
        /// Never null.
        /// </summary>
        public RedisSharedStateSettings PepperX
        {
            get => _PepperX;
            set => _PepperX = value ?? new RedisSharedStateSettings();
        }

        /// <summary>
        /// The Redis server, used when <see cref="Store"/> is <see cref="SharedStateStoreEnum.Redis"/>. Never null.
        /// </summary>
        public RedisSharedStateSettings Redis
        {
            get => _Redis;
            set => _Redis = value ?? new RedisSharedStateSettings();
        }

        #endregion

        #region Private-Members

        private int _MemoryMaxEntries = 1000000;
        private RedisSharedStateSettings _PepperX = new RedisSharedStateSettings();
        private RedisSharedStateSettings _Redis = new RedisSharedStateSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SharedStateSettings()
        {
        }

        #endregion
    }
}
