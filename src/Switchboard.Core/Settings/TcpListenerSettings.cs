#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core.Policies;

    /// <summary>
    /// One TCP listener for Layer 4 traffic (for example RESP or MCP over TCP). It describes the socket only; the TCP
    /// endpoint bound to it decides where connections go. Listeners are read at startup; changes need a restart.
    /// </summary>
    /// <remarks>Not thread safe for writes; treat as read-only once the listener starts.</remarks>
    public class TcpListenerSettings
    {
        #region Public-Members

        /// <summary>
        /// Listener identifier, unique across <c>Listeners.Http</c> and <c>Listeners.Tcp</c>. Letters, digits,
        /// <c>-</c>, and <c>_</c>, at most 64 characters. Required; an empty or invalid value is reported by settings
        /// validation and stops startup. Default is null.
        /// </summary>
        public string? Id
        {
            get => _Id;
            set => _Id = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// IP address to bind: an IPv4 or IPv6 address, <c>0.0.0.0</c> or <c>*</c> for every IPv4 address, <c>::</c> for
        /// every IPv6 address. Default is <c>0.0.0.0</c>. Null or empty sets the default.
        /// </summary>
        public string IpAddress
        {
            get => _IpAddress;
            set => _IpAddress = String.IsNullOrWhiteSpace(value) ? "0.0.0.0" : value.Trim();
        }

        /// <summary>
        /// Port to bind. Minimum is 1, maximum is 65535; a value outside the range is reported by settings validation and
        /// stops startup. Default is 0 (not set).
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// Length of the queue of connections waiting to be accepted. Default is 512. Minimum is 1, maximum is 65535.
        /// Values are clamped.
        /// </summary>
        public int Backlog
        {
            get => _Backlog;
            set => _Backlog = Math.Clamp(value, 1, 65535);
        }

        /// <summary>
        /// Most connections open at once on this listener. A connection over the limit is closed as soon as it is
        /// accepted. Default is 0, which means no limit. Minimum is 0, maximum is 1,000,000. Values are clamped.
        /// </summary>
        public int MaxConnections
        {
            get => _MaxConnections;
            set => _MaxConnections = Math.Clamp(value, 0, 1000000);
        }

        /// <summary>
        /// Enable TCP keepalive on accepted connections, so dead peers are detected on long idle connections. Default is
        /// true.
        /// </summary>
        public bool KeepAlive { get; set; } = true;

        /// <summary>
        /// Seconds of idle time before the first keepalive probe is sent. Used when <see cref="KeepAlive"/> is true.
        /// Default is 60. Minimum is 1, maximum is 7200. Values are clamped.
        /// </summary>
        public int KeepAliveTimeSeconds
        {
            get => _KeepAliveTimeSeconds;
            set => _KeepAliveTimeSeconds = Math.Clamp(value, 1, 7200);
        }

        /// <summary>
        /// Seconds between keepalive probes when no answer arrives. Used when <see cref="KeepAlive"/> is true. Default
        /// is 10. Minimum is 1, maximum is 600. Values are clamped.
        /// </summary>
        public int KeepAliveIntervalSeconds
        {
            get => _KeepAliveIntervalSeconds;
            set => _KeepAliveIntervalSeconds = Math.Clamp(value, 1, 600);
        }

        /// <summary>
        /// Number of unanswered keepalive probes after which the connection is considered dead. Used when
        /// <see cref="KeepAlive"/> is true. Default is 5. Minimum is 1, maximum is 100. Values are clamped.
        /// </summary>
        public int KeepAliveRetryCount
        {
            get => _KeepAliveRetryCount;
            set => _KeepAliveRetryCount = Math.Clamp(value, 1, 100);
        }

        /// <summary>
        /// Disable Nagle's algorithm on accepted connections, so small writes are sent at once. Default is true.
        /// </summary>
        public bool NoDelay { get; set; } = true;

        /// <summary>
        /// History default for connections accepted on this listener, used when the TCP endpoint does not set its own
        /// <c>History</c> policy. It decides which connections get a TCP session history record and their open and close
        /// log lines (see <see cref="TcpEndpoint.History"/>). Resolution order: the endpoint's <c>History</c>, then this
        /// value, then the built-in default (every connection recorded and logged). Default is null (no listener
        /// default). Read at startup.
        /// </summary>
        public HistoryPolicy? History { get; set; } = null;

        /// <summary>
        /// Read the server name (SNI) from the client's TLS ClientHello into TCP session history (v7, F11.7). TLS is not
        /// terminated: the first bytes the client sends are inspected as they are relayed, unchanged and without waiting
        /// for them, up to <see cref="Tcp.TlsSniCapture.MaxBytes"/> bytes and <see cref="Tcp.TlsSniCapture.TimeoutMs"/>
        /// milliseconds after accept. A connection that is not TLS, sends no SNI, or takes longer records no server
        /// name. Default is true. Read for each new connection.
        /// </summary>
        public bool CaptureSni { get; set; } = true;

        /// <summary>
        /// Read a PROXY protocol header from a load balancer in front of this listener, so the client address used by the
        /// IP filter, TCP session history, analytics, telemetry, and the outbound PROXY v2 header is the real client's
        /// (v7.1, E9). <see cref="TcpAcceptProxyProtocolEnum.None"/> (the default) reads nothing;
        /// <see cref="TcpAcceptProxyProtocolEnum.V2"/> requires a version 2 header from a trusted peer on every
        /// connection; <see cref="TcpAcceptProxyProtocolEnum.V2Optional"/> accepts one from a trusted peer and also lets
        /// connections without one through. Any value other than <c>None</c> needs <see cref="TrustedProxies"/>. Read at
        /// startup; a change needs a restart.
        /// </summary>
        public TcpAcceptProxyProtocolEnum AcceptProxyProtocol { get; set; } = TcpAcceptProxyProtocolEnum.None;

        /// <summary>
        /// Peers whose PROXY protocol header is honored: IPv4 or IPv6 addresses, or CIDR ranges (<c>10.0.0.0/8</c>,
        /// <c>2001:db8::/32</c>). Required, and non-empty, when <see cref="AcceptProxyProtocol"/> is not <c>None</c>
        /// (settings validation reports <c>ProxyProtocolTrustedProxiesRequired</c>); an entry that is not an address or
        /// range is reported as <c>ProxyProtocolTrustedProxyInvalid</c>. At most 256 entries. Blank entries are dropped and
        /// entries are trimmed. Default is an empty list. Null sets an empty list. Read at startup.
        /// </summary>
        public List<string> TrustedProxies
        {
            get => _TrustedProxies;
            set => _TrustedProxies = value == null
                ? new List<string>()
                : value.Where(v => !String.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();
        }

        /// <summary>
        /// Longest wait, in milliseconds, for the whole PROXY protocol header after a connection is accepted. With
        /// <see cref="TcpAcceptProxyProtocolEnum.V2"/> a header that is not complete in time closes the connection. With
        /// <see cref="TcpAcceptProxyProtocolEnum.V2Optional"/> a connection that sends nothing in time is relayed without
        /// one (so a server-first protocol, whose client waits for the origin to speak, starts this much later), and one
        /// that sent part of a header is closed. Default is 3000. Minimum is 100, maximum is 30000. Values are clamped.
        /// Read at startup.
        /// </summary>
        public int ProxyHeaderTimeoutMs
        {
            get => _ProxyHeaderTimeoutMs;
            set => _ProxyHeaderTimeoutMs = Math.Clamp(value, 100, 30000);
        }

        #endregion

        #region Private-Members

        private string? _Id = null;
        private string _IpAddress = "0.0.0.0";
        private int _Backlog = 512;
        private int _MaxConnections = 0;
        private int _KeepAliveTimeSeconds = 60;
        private int _KeepAliveIntervalSeconds = 10;
        private int _KeepAliveRetryCount = 5;
        private List<string> _TrustedProxies = new List<string>();
        private int _ProxyHeaderTimeoutMs = 3000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public TcpListenerSettings()
        {
        }

        #endregion
    }
}
