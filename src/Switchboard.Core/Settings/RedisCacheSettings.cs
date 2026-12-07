#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Connection to the Redis server (or any server that speaks the Redis protocol, such as PepperX's RESP port)
    /// that stores cached responses when <see cref="ResponseCacheSettings.Store"/> is <see cref="CacheStoreEnum.Redis"/>.
    /// </summary>
    public class RedisCacheSettings
    {
        #region Public-Members

        /// <summary>
        /// Server address as <c>host:port</c>. Default is <c>localhost:6379</c>. StackExchange.Redis configuration
        /// options may follow, separated by commas (for example <c>redis:6379,ssl=true,user=switchboard</c>); put the
        /// password in <see cref="Password"/>, which the management API masks, not here.
        /// </summary>
        public string Endpoint
        {
            get => _Endpoint;
            set => _Endpoint = String.IsNullOrWhiteSpace(value) ? "localhost:6379" : value.Trim();
        }

        /// <summary>
        /// Password (<c>AUTH</c>), or null when the server has none. Default is null.
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// Database number. Default is 0. Minimum is 0. Maximum is 255. Values are clamped.
        /// </summary>
        public int Database
        {
            get => _Database;
            set => _Database = Math.Clamp(value, 0, 255);
        }

        /// <summary>
        /// Prefix of every key the store writes, so one server can hold other data, or several Switchboard
        /// deployments, without a purge touching them. Default is <c>switchboard-cache:</c>.
        /// </summary>
        public string KeyPrefix
        {
            get => _KeyPrefix;
            set => _KeyPrefix = String.IsNullOrWhiteSpace(value) ? "switchboard-cache:" : value.Trim();
        }

        /// <summary>
        /// Timeout, in milliseconds, for connecting and for each command. A command that fails or times out counts as
        /// a miss (or a skipped write) and never fails the client's request. Default is 2,000. Minimum is 100.
        /// Maximum is 60,000. Values are clamped.
        /// </summary>
        public int TimeoutMs
        {
            get => _TimeoutMs;
            set => _TimeoutMs = Math.Clamp(value, 100, 60000);
        }

        #endregion

        #region Private-Members

        private string _Endpoint = "localhost:6379";
        private int _Database = 0;
        private string _KeyPrefix = "switchboard-cache:";
        private int _TimeoutMs = 2000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RedisCacheSettings()
        {
        }

        #endregion
    }
}
