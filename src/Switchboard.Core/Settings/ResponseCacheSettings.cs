#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Where the response cache keeps its entries. Which endpoints are cached, and how, is each endpoint's
    /// <see cref="Switchboard.Core.Policies.CachePolicy"/>. Changes require a restart.
    /// </summary>
    public class ResponseCacheSettings
    {
        #region Public-Members

        /// <summary>
        /// The store. Default is <see cref="CacheStoreEnum.Memory"/>.
        /// </summary>
        public CacheStoreEnum Store { get; set; } = CacheStoreEnum.Memory;

        /// <summary>
        /// Most bytes the memory store holds (bodies, headers, and keys); the least recently used entries are evicted
        /// beyond it. Default is 67,108,864 (64 MiB). Minimum is 1,048,576 (1 MiB). Maximum is 17,179,869,184
        /// (16 GiB). Values are clamped.
        /// </summary>
        public long MemoryMaxBytes
        {
            get => _MemoryMaxBytes;
            set => _MemoryMaxBytes = Math.Clamp(value, 1048576L, 17179869184L);
        }

        /// <summary>
        /// The PepperX node, used when <see cref="Store"/> is <see cref="CacheStoreEnum.PepperX"/>. Never null.
        /// </summary>
        public PepperXCacheSettings PepperX
        {
            get => _PepperX;
            set => _PepperX = value ?? new PepperXCacheSettings();
        }

        /// <summary>
        /// The Redis server, used when <see cref="Store"/> is <see cref="CacheStoreEnum.Redis"/>. Never null.
        /// </summary>
        public RedisCacheSettings Redis
        {
            get => _Redis;
            set => _Redis = value ?? new RedisCacheSettings();
        }

        #endregion

        #region Private-Members

        private long _MemoryMaxBytes = 67108864L;
        private PepperXCacheSettings _PepperX = new PepperXCacheSettings();
        private RedisCacheSettings _Redis = new RedisCacheSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ResponseCacheSettings()
        {
        }

        #endregion
    }
}
