#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Policies;

    /// <summary>
    /// One configured listener as reported by the read-only listener API (<c>GET /listeners</c>,
    /// <c>POST /listeners/enumerate</c>, <c>GET /listeners/{id}</c>). Listeners come from the settings file
    /// (<c>Listeners.Http</c> and <c>Listeners.Tcp</c>) and change only with a restart. Not thread safe; a snapshot.
    /// </summary>
    public class ListenerInfo
    {
        #region Public-Members

        /// <summary>
        /// Listener identifier, unique across HTTP and TCP listeners. Default is an empty string. Never null.
        /// </summary>
        public string Id
        {
            get => _Id;
            set => _Id = value ?? "";
        }

        /// <summary>
        /// HTTP or TCP. Default is <see cref="ListenerTypeEnum.Http"/>.
        /// </summary>
        public ListenerTypeEnum Type { get; set; } = ListenerTypeEnum.Http;

        /// <summary>
        /// Bind address as configured: the host name of an HTTP listener (<c>*</c> for every address) or the IP address
        /// of a TCP listener. Default is an empty string. Never null.
        /// </summary>
        public string Address
        {
            get => _Address;
            set => _Address = value ?? "";
        }

        /// <summary>
        /// Port, 1 to 65535.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// True when the listener terminates TLS. Always false for TCP listeners.
        /// </summary>
        public bool Tls { get; set; } = false;

        /// <summary>
        /// True when the listener is bound and accepting right now. False before startup finishes, after shutdown
        /// stops it, and for a TCP listener that no TCP listener host serves. A listener renamed since startup reports
        /// the state of the running listener it was renamed from (<see cref="RenamedFrom"/>).
        /// </summary>
        public bool Bound { get; set; } = false;

        /// <summary>
        /// The identifier the running listener is bound under when the listener was renamed since startup (a rename
        /// saved through <c>PUT /settings</c> with <c>ListenerRenames</c>), or null when it was not. The running listener
        /// already answers to <see cref="Id"/> and serves the endpoints that name either identifier; a restart binds it
        /// under <see cref="Id"/> everywhere (request history, telemetry, and analytics report the old identifier until
        /// then). <c>GET /listeners/{id}</c> also finds the listener by this identifier until the restart.
        /// </summary>
        public string? RenamedFrom { get; set; } = null;

        /// <summary>
        /// Keep-alive as configured: for an HTTP listener, whether client connections stay open between requests
        /// (<c>IO.EnableKeepAlive</c>); for a TCP listener, whether TCP keepalive probes are sent on client connections
        /// (<c>KeepAlive</c>). Default is true.
        /// </summary>
        public bool KeepAlive { get; set; } = true;

        /// <summary>
        /// Endpoints this listener serves. For an HTTP listener, the endpoints whose <c>Listeners</c> list names it (or
        /// names <see cref="RenamedFrom"/>), plus the endpoints with an empty list (which serve every HTTP listener). For a TCP listener, as reported by
        /// its host (0 when none is registered).
        /// </summary>
        public int EndpointCount { get; set; } = 0;

        /// <summary>
        /// Identifiers of the endpoints this listener serves, in configuration order, capped at
        /// <see cref="MaxEndpoints"/> (100); <see cref="EndpointCount"/> is the full count. Empty for TCP listeners.
        /// Never null.
        /// </summary>
        public List<string> Endpoints
        {
            get => _Endpoints;
            set => _Endpoints = value ?? new List<string>();
        }

        /// <summary>
        /// HTTP requests in flight on this listener, or open connections on a TCP listener (0 when no host is registered).
        /// </summary>
        public int InFlight { get; set; } = 0;

        /// <summary>
        /// The listener's history default, used by endpoints that set no <c>History</c> policy: the request history
        /// default on an HTTP listener (<c>Listeners.Http[].History</c>), the connection log default on a TCP listener
        /// (<c>Listeners.Tcp[].History</c>). Null when not set.
        /// </summary>
        public HistoryPolicy? History { get; set; } = null;

        /// <summary>
        /// For a TCP listener, whether it reads a PROXY protocol header from a load balancer in front of it
        /// (<c>Listeners.Tcp[].AcceptProxyProtocol</c>, v7.1 E9), as configured; a saved change applies at the next
        /// restart. Null for an HTTP listener.
        /// </summary>
        public TcpAcceptProxyProtocolEnum? AcceptProxyProtocol { get; set; } = null;

        /// <summary>
        /// Where the listener is defined. Always <c>SettingsFile</c> in v7.0: listeners are read from the settings file
        /// at startup and are not stored in the database.
        /// </summary>
        public string Source { get; set; } = SettingsFileSource;

        /// <summary>
        /// The most endpoint identifiers listed in <see cref="Endpoints"/>.
        /// </summary>
        public const int MaxEndpoints = 100;

        /// <summary>
        /// The <see cref="Source"/> value of listeners read from the settings file.
        /// </summary>
        public const string SettingsFileSource = "SettingsFile";

        #endregion

        #region Private-Members

        private string _Id = "";
        private string _Address = "";
        private List<string> _Endpoints = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ListenerInfo()
        {
        }

        #endregion
    }
}
