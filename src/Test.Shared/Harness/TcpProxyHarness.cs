namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Settings;

    /// <summary>
    /// A daemon with one TCP listener (<c>tcp1</c> on 127.0.0.1), raw TCP origins (<see cref="TcpTestOrigin"/>), and one
    /// TCP endpoint (<c>tcp-ep</c>) that relays to all of them. No HTTP listener; the management API is optional and
    /// on its own port. Not thread safe.
    /// </summary>
    public sealed class TcpProxyHarness : IDisposable
    {
        #region Public-Members

        /// <summary>Listener identifier.</summary>
        public const string ListenerId = "tcp1";

        /// <summary>Endpoint identifier.</summary>
        public const string EndpointId = "tcp-ep";

        /// <summary>Port of the TCP listener.</summary>
        public int TcpPort { get; private set; }

        /// <summary>Port of the management API (0 when disabled).</summary>
        public int ManagementPort { get; private set; }

        /// <summary>The origins, in order (identifiers <c>tcp-o1</c>, <c>tcp-o2</c>, ...).</summary>
        public List<TcpTestOrigin> Origins { get; } = new List<TcpTestOrigin>();

        /// <summary>Settings the daemon runs with.</summary>
        public SwitchboardSettings Settings { get; private set; } = null!;

        /// <summary>The daemon, after <see cref="Start"/>.</summary>
        public SwitchboardDaemon Daemon { get; private set; } = null!;

        #endregion

        #region Private-Members

        private readonly int _OriginCount;
        private readonly bool _EnableManagement;
        private readonly Action<SwitchboardSettings>? _Configure;
        private readonly Action<TcpTestOrigin>? _ConfigureOrigin;
        private readonly SwitchboardHostOptions? _HostOptions;
        private readonly string _DbPath = Path.Combine(Path.GetTempPath(), "switchboard_tcp_" + Guid.NewGuid().ToString("N") + ".db");

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Define a harness. Nothing is bound until <see cref="Start"/>.
        /// </summary>
        /// <param name="originCount">Number of origins (0 or more).</param>
        /// <param name="enableManagement">True to run the management API.</param>
        /// <param name="configure">Changes to the settings before the daemon starts; may be null.</param>
        /// <param name="configureOrigin">Changes to each origin (for example its handler) before the daemon starts; may be null.</param>
        /// <param name="hostOptions">Host options for the daemon; null uses the 7.0.1 constructor's defaults. With
        /// <see cref="SwitchboardHostOptions.AutoStart"/> false, <see cref="Start"/> only constructs the daemon and the test
        /// calls <see cref="SwitchboardDaemon.StartAsync"/>.</param>
        public TcpProxyHarness(int originCount, bool enableManagement = false, Action<SwitchboardSettings>? configure = null, Action<TcpTestOrigin>? configureOrigin = null, SwitchboardHostOptions? hostOptions = null)
        {
            _HostOptions = hostOptions;
            _OriginCount = originCount;
            _EnableManagement = enableManagement;
            _Configure = configure;
            _ConfigureOrigin = configureOrigin;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Origin identifier for an origin index (0-based).
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Identifier.</returns>
        public static string OriginId(int index)
        {
            return "tcp-o" + (index + 1);
        }

        /// <summary>
        /// Start the origins and the daemon, then mark the origins healthy (their TCP health checks would pass too,
        /// one interval later).
        /// </summary>
        public void Start()
        {
            for (int i = 0; i < _OriginCount; i++)
            {
                TcpTestOrigin origin = new TcpTestOrigin();
                _ConfigureOrigin?.Invoke(origin);
                Origins.Add(origin);
            }

            TcpPort = TestPorts.Next();
            ManagementPort = TestPorts.Next();

            SwitchboardSettings settings = new SwitchboardSettings();
            settings.Logging.ConsoleLogging = false;
            settings.Logging.EnableColors = false;
            settings.Logging.MinimumSeverity = 7;
            settings.Database.Type = Switchboard.Core.Database.DatabaseTypeEnum.Sqlite;
            settings.Database.Filename = _DbPath;
            settings.RequestHistory.Enable = false;
            settings.Management.Enable = _EnableManagement;
            settings.Management.Hostname = "127.0.0.1";
            settings.Management.Port = ManagementPort;
            settings.Listeners.Http.Clear();
            settings.Shutdown.DrainTimeoutMs = 2000;
            settings.Listeners.Tcp.Add(new TcpListenerSettings { Id = ListenerId, IpAddress = "127.0.0.1", Port = TcpPort });

            for (int i = 0; i < Origins.Count; i++)
            {
                settings.Origins.Add(new OriginServer
                {
                    Identifier = OriginId(i),
                    Name = OriginId(i),
                    Hostname = Origins[i].Address.ToString(),
                    Port = Origins[i].Port,
                    Type = OriginTypeEnum.Tcp,
                    HealthCheckIntervalMs = 1000,
                    HealthyThreshold = 1,
                    UnhealthyThreshold = 1,
                    MaxParallelRequests = 5000
                });
            }

            settings.TcpEndpoints.Add(new TcpEndpoint
            {
                Identifier = EndpointId,
                Name = "TCP endpoint",
                Listener = ListenerId,
                OriginServers = Enumerable.Range(0, Origins.Count).Select(OriginId).ToList(),
                DrainTimeoutMs = 1000
            });

            _Configure?.Invoke(settings);
            Settings = settings;
            Daemon = _HostOptions != null ? new SwitchboardDaemon(settings, _HostOptions) : new SwitchboardDaemon(settings);
            foreach (OriginServer o in Settings.Origins) o.Healthy = true;
        }

        /// <summary>
        /// Connect a client to the TCP listener.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Connected socket.</returns>
        public async Task<Socket> ConnectAsync(CancellationToken token = default)
        {
            Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, TcpPort), token).ConfigureAwait(false);
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset)
            {
                // The listener accepted the connection and reset it (over MaxConnections, for example) before the connect
                // call returned, which Linux reports here. The socket is returned as any other closed connection: reading
                // from it fails.
            }
            return socket;
        }

        /// <summary>
        /// Management API URL for a path under <c>/_sb/v1.0</c>.
        /// </summary>
        /// <param name="path">Path starting with a slash.</param>
        /// <returns>URL.</returns>
        public string ManagementUrl(string path)
        {
            return "http://127.0.0.1:" + ManagementPort + "/_sb/v1.0" + path;
        }

        /// <summary>
        /// Stop the daemon and the origins and delete the database.
        /// </summary>
        public void Dispose()
        {
            try { Daemon?.Dispose(); } catch (Exception) { }
            foreach (TcpTestOrigin origin in Origins) origin.Dispose();
            try { if (File.Exists(_DbPath)) File.Delete(_DbPath); } catch (IOException) { }
        }

        #endregion
    }
}
