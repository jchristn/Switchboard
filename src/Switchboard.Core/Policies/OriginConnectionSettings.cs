#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Connection management for an origin. Switchboard keeps a pooled, keep-alive connection set per origin;
    /// pooled connections are recycled every <see cref="DnsRefreshSeconds"/> so a hostname that moves to new
    /// addresses (DNS failover, blue/green, container rescheduling) is re-resolved without a restart.
    /// </summary>
    public class OriginConnectionSettings
    {
        #region Public-Members

        /// <summary>
        /// Maximum lifetime of a pooled connection in seconds, after which the hostname is re-resolved on the
        /// next connection. Default is 300. Zero keeps connections until they go idle (no forced
        /// re-resolution). Minimum is 0. Maximum is 86,400.
        /// </summary>
        public int DnsRefreshSeconds
        {
            get => _DnsRefreshSeconds;
            set => _DnsRefreshSeconds = Math.Clamp(value, 0, 86400);
        }

        /// <summary>
        /// Seconds an idle pooled connection is kept before closing. Default is 90. Minimum is 1. Maximum is 3,600.
        /// </summary>
        public int IdleConnectionSeconds
        {
            get => _IdleConnectionSeconds;
            set => _IdleConnectionSeconds = Math.Clamp(value, 1, 3600);
        }

        /// <summary>
        /// Maximum concurrent connections to the origin. Zero (the default) is unlimited (bounded in practice
        /// by <c>MaxParallelRequests</c>). Minimum is 0. Maximum is 100,000.
        /// </summary>
        public int MaxConnections
        {
            get => _MaxConnections;
            set => _MaxConnections = Math.Clamp(value, 0, 100000);
        }

        #endregion

        #region Private-Members

        private int _DnsRefreshSeconds = 300;
        private int _IdleConnectionSeconds = 90;
        private int _MaxConnections = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OriginConnectionSettings()
        {
        }

        #endregion
    }
}
