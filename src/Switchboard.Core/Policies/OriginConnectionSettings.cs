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
        /// When true, the origin's hostname is resolved every <see cref="DnsRefreshSeconds"/> (once, plus on each change
        /// of the hostname, when that is 0) and each A and AAAA address becomes a virtual instance named
        /// <c>origin@address</c>, with its own health checks, passive ejection, drain state, and connection counts.
        /// Endpoints that list the origin balance across its instances; each instance connects to its own address
        /// while <c>Host</c> and TLS still use the hostname. An address that leaves DNS drains (no new requests,
        /// requests in flight finish) and is removed once idle; a new address joins and ramps up with
        /// <c>SlowStartMs</c>. Instances are never stored. Default is false. Not used with <c>Protocol</c>
        /// <c>Http3</c> (QUIC resolves the hostname itself).
        /// </summary>
        public bool ExpandAddresses { get; set; } = false;

        /// <summary>
        /// DNS SRV discovery (7.4.0): when set, the origin's instances come from the SRV records of <c>Srv.Name</c>, one per
        /// target address and port (<c>origin@address:port</c>), refreshed from the records' time to live, instead of from
        /// the hostname's A and AAAA records. The hostname is still sent as <c>Host</c> and used for TLS. Cannot be combined
        /// with <see cref="ExpandAddresses"/> or <c>Protocol</c> <c>Http3</c>. Null (the default) turns discovery off.
        /// </summary>
        public OriginSrvSettings? Srv { get; set; } = null;

        /// <summary>
        /// The most addresses turned into instances when <see cref="ExpandAddresses"/> is true (or, with <see cref="Srv"/>,
        /// the most target address and port pairs); the lowest addresses in ordinal order are kept (with SRV, the lowest
        /// priorities first). Default is 64. Minimum is 1. Maximum is 1,024.
        /// </summary>
        public int MaxAddresses
        {
            get => _MaxAddresses;
            set => _MaxAddresses = Math.Clamp(value, 1, 1024);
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

        /// <summary>
        /// True when the origin is expanded into instances, from A and AAAA records or from SRV records.
        /// </summary>
        internal bool Expands
        {
            get => ExpandAddresses || Srv != null;
        }

        #endregion

        #region Private-Members

        private OriginTlsSettings _Tls = new OriginTlsSettings();
        private int _DnsRefreshSeconds = 300;
        private int _IdleConnectionSeconds = 90;
        private int _MaxConnections = 0;
        private int _MaxAddresses = 64;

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
