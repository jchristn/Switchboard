#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Connection to the PepperX node that stores cached responses when
    /// <see cref="ResponseCacheSettings.Store"/> is <see cref="CacheStoreEnum.PepperX"/>.
    /// </summary>
    public class PepperXCacheSettings
    {
        #region Public-Members

        /// <summary>
        /// Base URL of the node's REST API. Default is <c>http://localhost:8100</c>. PepperX has no authentication,
        /// so the node must be reachable only from Switchboard.
        /// </summary>
        public string Url
        {
            get => _Url;
            set => _Url = String.IsNullOrWhiteSpace(value) ? "http://localhost:8100" : value.Trim().TrimEnd('/');
        }

        /// <summary>
        /// Container that holds the entries; created when missing. Default is <c>switchboard-cache</c>.
        /// </summary>
        public string Container
        {
            get => _Container;
            set => _Container = String.IsNullOrWhiteSpace(value) ? "switchboard-cache" : value.Trim();
        }

        /// <summary>
        /// Timeout, in milliseconds, for each call to the node. A call that fails or times out counts as a miss (or
        /// a skipped write) and never fails the client's request. Default is 2,000. Minimum is 100. Maximum is
        /// 60,000. Values are clamped.
        /// </summary>
        public int TimeoutMs
        {
            get => _TimeoutMs;
            set => _TimeoutMs = Math.Clamp(value, 100, 60000);
        }

        #endregion

        #region Private-Members

        private string _Url = "http://localhost:8100";
        private string _Container = "switchboard-cache";
        private int _TimeoutMs = 2000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public PepperXCacheSettings()
        {
        }

        #endregion
    }
}
