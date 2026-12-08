#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Connection to the server that holds shared state when <see cref="SharedStateSettings.Store"/> is
    /// <see cref="SharedStateStoreEnum.Redis"/> (a Redis server) or <see cref="SharedStateStoreEnum.PepperX"/> (a
    /// PepperX node's RESP port). It may be the same server the response cache uses; the key prefixes keep the two
    /// apart.
    /// </summary>
    public class RedisSharedStateSettings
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
        /// Database number. On PepperX, database <c>n</c> is the container <c>resp{n}</c>. Default is 0. Minimum is 0.
        /// Maximum is 255. Values are clamped.
        /// </summary>
        public int Database
        {
            get => _Database;
            set => _Database = Math.Clamp(value, 0, 255);
        }

        /// <summary>
        /// Prefix of every key the store writes. Instances that should share limits and learned affinity must use the
        /// same prefix; separate deployments on one server should use different ones. Default is
        /// <c>switchboard-state:</c>.
        /// </summary>
        public string KeyPrefix
        {
            get => _KeyPrefix;
            set => _KeyPrefix = String.IsNullOrWhiteSpace(value) ? "switchboard-state:" : value.Trim();
        }

        /// <summary>
        /// Timeout, in milliseconds, for connecting and for each command. A command that fails or times out is a store
        /// failure: shared rate limits apply <c>RateLimit.OnStoreFailure</c>, and learned affinity falls back to
        /// normal origin selection. Default is 500. Minimum is 50. Maximum is 60,000. Values are clamped.
        /// </summary>
        public int TimeoutMs
        {
            get => _TimeoutMs;
            set => _TimeoutMs = Math.Clamp(value, 50, 60000);
        }

        #endregion

        #region Private-Members

        private string _Endpoint = "localhost:6379";
        private int _Database = 0;
        private string _KeyPrefix = "switchboard-state:";
        private int _TimeoutMs = 500;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RedisSharedStateSettings()
        {
        }

        #endregion
    }
}
