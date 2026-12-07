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

        /// <summary>
        /// HTTP version used for requests to the origin. Default is <see cref="OriginProtocolEnum.Http11"/>.
        /// </summary>
        public OriginProtocolEnum Protocol { get; set; } = OriginProtocolEnum.Http11;

        /// <summary>
        /// When true (the default), an https origin that does not support the requested HTTP version is reached
        /// with a lower one instead (HTTP/3 to HTTP/2 to HTTP/1.1). When false the request fails, which is useful
        /// to prove an origin really speaks the version. Ignored for h2c (HTTP/2 over http), which cannot fall back.
        /// </summary>
        public bool ProtocolFallback { get; set; } = true;

        /// <summary>
        /// TLS to an https origin: certificate validation, extra trusted CAs, the server name, and a client
        /// certificate. Ignored for http origins. Never null.
        /// </summary>
        public OriginTlsSettings Tls
        {
            get => _Tls;
            set => _Tls = value ?? new OriginTlsSettings();
        }

        #endregion

        #region Private-Members

        private OriginTlsSettings _Tls = new OriginTlsSettings();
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
