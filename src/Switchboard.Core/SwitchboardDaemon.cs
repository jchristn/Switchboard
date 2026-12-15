namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Sockets;
    using System.Reflection;
    using System.Runtime.Loader;
    using System.Threading;
    using System.Threading.Tasks;
    using SerializationHelper;
    using Switchboard.Core.Acme;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Switchboard.
    /// </summary>
    public class SwitchboardDaemon : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Code of the warning <see cref="ApplyConfigurationAsync"/> returns when the configuration was committed to the
        /// database but loading it into the running configuration failed; the next reload applies it. Value is
        /// <c>ConfigurationReloadPending</c>.
        /// </summary>
        public const string ConfigurationReloadPendingCode = "ConfigurationReloadPending";

        /// <summary>
        /// Switchboard callbacks.  Attach handlers to these methods to integrate your application logic into Switchboard.
        /// Default is an empty instance; never null (assigning null installs an empty instance).
        /// <para>
        /// Assignment rule: every part of the daemon that consults callbacks (the HTTP gateway, which also handles
        /// WebSocket upgrades, and the TCP proxy) reads this one current instance, and reads it once per use into a
        /// local. Assigning a new instance therefore applies to requests and connections that start after the
        /// assignment; one already in progress keeps the instance it read, so it never sees half of one set and half of
        /// another. Changing a delegate on the current instance (for example
        /// <c>daemon.Callbacks.AuthenticateAndAuthorize = ...</c>) takes effect at that delegate's next read. To have
        /// callbacks in place before the first connection can arrive, construct with
        /// <see cref="SwitchboardHostOptions.AutoStart"/> false, assign them, then call <see cref="StartAsync"/>. The
        /// start step logs a <c>HookHandlerNotRegistered</c> warning for every decision handler, WebSocket interceptor,
        /// and TCP session handler key the callbacks cannot resolve, and an assignment after the start checks again.
        /// </para>
        /// Thread safe.
        /// </summary>
        public SwitchboardCallbacks Callbacks
        {
            get
            {
                return _Callbacks;
            }
            set
            {
                // Null resets to an empty instance. Every consumer is rebound so an assignment made after construction
                // takes effect on the next request or connection instead of being silently ignored.
                SwitchboardCallbacks callbacks;
                lock (_CallbacksLock)
                {
                    _Callbacks = value ?? new SwitchboardCallbacks();
                    ApplyCallbacks();
                    callbacks = _Callbacks;
                }

                // Once started, check the new set's keys (D2); before that, the start step checks them.
                if (_GatewayService != null) WarnUnresolvedHooks(callbacks);
            }
        }

        /// <summary>
        /// What runs the scripts in <c>Scripting</c>, so the management API can report their state (<c>GET /scripts</c>).
        /// The <c>Switchboard.Scripting</c> package sets it. The daemon does not dispose it. Null when nothing runs scripts.
        /// Added in 7.5.0.
        /// </summary>
        public Switchboard.Core.Scripting.IScriptHost ScriptHost
        {
            get => _ScriptHost;
            set
            {
                _ScriptHost = value;
                ManagementService management = _ManagementService;
                if (management != null) management.ScriptHost = value;
            }
        }

        /// <summary>
        /// Whether the listeners have been started: true once the constructor (with
        /// <see cref="SwitchboardHostOptions.AutoStart"/> true) or <see cref="StartAsync"/> has bound them and readiness
        /// reports ready. Stays true after <see cref="StopAsync"/> and disposal.
        /// </summary>
        public bool IsStarted
        {
            get => Volatile.Read(ref _Started) == 1;
        }

        /// <summary>
        /// Automatic TLS (ACME) service; null when <c>Acme.Enable</c> is false.
        /// </summary>
        public AcmeCertificateService AcmeService
        {
            get => _AcmeService;
        }

        /// <summary>
        /// Per-name certificates (7.4.0): SNI selection, on-demand TLS, and the internal CA. Null when
        /// <c>Certificates</c> has no host names, on-demand TLS is off, and the internal CA is off (TLS listeners then
        /// work exactly as before).
        /// </summary>
        public Switchboard.Core.Certificates.CertificateManager Certificates
        {
            get => _Certificates;
        }

        /// <summary>
        /// The management listener's web server (management API, dashboard backend, OpenAPI documents, Swagger UI, and
        /// liveness). Null when <c>Management.Enable</c> is false.
        /// </summary>
        public Webserver ManagementWebserver
        {
            get => _ManagementWebserver;
        }

        /// <summary>
        /// The running HTTP listeners for gateway traffic, one per <c>Listeners.Http</c> entry, in configuration order.
        /// Never null.
        /// </summary>
        public IReadOnlyList<GatewayListener> Listeners
        {
            get => _Listeners;
        }

        /// <summary>
        /// The service that expands origins with <c>Connection.ExpandAddresses</c> into one instance per DNS address.
        /// Assign its <c>Resolver</c> to use another DNS source (tests). Never null after construction.
        /// </summary>
        public OriginAddressExpansionService OriginExpansion
        {
            get => _OriginExpansion;
        }

        /// <summary>
        /// Origin status and drain in process (7.1.0): list origins and DNS instances with health, drain state, and
        /// activity; drain, undrain, and wait for an origin to go idle. The management API's drain routes use this same
        /// object. Never null after construction; usable before <see cref="StartAsync"/> (health and activity are
        /// reported once started).
        /// </summary>
        public SwitchboardOrigins Origins
        {
            get => _Origins;
        }

        /// <summary>
        /// Learned affinity in process (7.2.0): look up, record, and forget the origin a session value routes to on an
        /// endpoint that learns affinity (<c>Affinity.LearnFromResponseHeader</c>), in the store the gateway uses, so a
        /// change applies on every instance sharing that store. Never null after construction; its members throw
        /// <see cref="InvalidOperationException"/> until the daemon has started (the store is attached at start).
        /// </summary>
        public SwitchboardLearnedAffinity LearnedAffinity
        {
            get => _LearnedAffinity;
        }

        /// <summary>
        /// New identifiers of running listeners renamed since startup through <c>PUT /settings</c>. The gateway and the TCP
        /// proxy let a renamed listener answer to its new identifier until a restart binds it under that identifier.
        /// Never null.
        /// </summary>
        public ListenerAliasMap ListenerAliases
        {
            get => _ListenerAliases;
        }

        /// <summary>
        /// The TCP proxy (v7): relays connections accepted on the TCP listeners. Null until the listeners are started
        /// (<see cref="IsStarted"/>), then never null.
        /// </summary>
        public Switchboard.Core.Tcp.TcpProxyService TcpProxy
        {
            get => _TcpProxy;
        }

        /// <summary>
        /// The running TCP listeners, one per <c>Listeners.Tcp</c> entry, in configuration order. Never null.
        /// </summary>
        public IReadOnlyList<Switchboard.Core.Tcp.TcpListenerHost> TcpListeners
        {
            get => _TcpListeners;
        }

        /// <summary>
        /// The instance's readiness, answered on <see cref="Constants.ReadinessPath"/> on every listener:
        /// <see cref="InstanceStateEnum.Starting"/> until every listener is started (by the constructor, or by
        /// <see cref="StartAsync"/> when <see cref="SwitchboardHostOptions.AutoStart"/> is false), then ready unless
        /// drained through the management API, and <see cref="InstanceStateEnum.ShuttingDown"/> from
        /// <see cref="StopAsync"/> or disposal on. Never null.
        /// </summary>
        public InstanceReadiness Readiness
        {
            get => _Readiness;
        }

        /// <summary>
        /// The analytics recorder (ANALYTICS.md). Null before the database is initialized.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder AnalyticsRecorder
        {
            get => _AnalyticsRecorder;
        }

        /// <summary>
        /// The analytics flush service, which writes this instance's buckets. Null before the database is initialized.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsFlushService AnalyticsFlush
        {
            get => _AnalyticsFlush;
        }

        /// <summary>
        /// The analytics read side used by the analytics API. Null before the database is initialized.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsReader AnalyticsReader
        {
            get => _AnalyticsReader;
        }

        /// <summary>
        /// The analytics gauge sampler (ANALYTICS.md, Gauges). Null before the listeners are started.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsGaugeSampler AnalyticsSampler
        {
            get => _AnalyticsSampler;
        }

        /// <summary>
        /// The storage measurement behind <c>GET /analytics/storage</c> (ANALYTICS.md). Null before the listeners are
        /// started.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsStorageService AnalyticsStorage
        {
            get => _AnalyticsStorage;
        }

        /// <summary>
        /// Answers the analytics API (series, breakdowns, histograms, gauges, the catalog, the reset, and the live
        /// route). Null before the listeners are started.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsQueryService AnalyticsQuery
        {
            get => _AnalyticsQuery;
        }

        /// <summary>
        /// What shutdown drains besides the HTTP listeners. TCP listener hosts register here (as
        /// <see cref="IListenerHost"/>, which the listener API also reads for <c>Bound</c>); at shutdown each one is told
        /// to stop accepting and is waited for, together with the HTTP listeners, up to <c>Shutdown.DrainTimeoutMs</c>.
        /// Never null.
        /// </summary>
        public DrainableRegistry Drainables
        {
            get => _Drainables;
        }

        /// <summary>
        /// Switchboard client for database operations.
        /// Use this to seed or manage data programmatically.
        /// </summary>
        public SwitchboardClient Client
        {
            get => _Client;
        }

        /// <summary>
        /// Management service. Null when the management API is disabled, and until the listeners are started
        /// (<see cref="IsStarted"/>). Exposed so hosts and tests can access management-service seams (for example the
        /// restart action).
        /// </summary>
        public ManagementService ManagementService
        {
            get => _ManagementService;
        }

        /// <summary>
        /// Management API history recorder. Null when the management API is disabled, and until the listeners are started
        /// (<see cref="IsStarted"/>). Exposed so hosts and tests can
        /// read its counters and wait for queued records (<see cref="ManagementHistoryCaptureService.FlushAsync"/>).
        /// </summary>
        public ManagementHistoryCaptureService ManagementHistoryService
        {
            get => _ManagementHistoryService;
        }

        /// <summary>
        /// Logging module.
        /// When set, propagates to all internal services.
        /// </summary>
        public LoggingModule Logging
        {
            get => _Logging;
            set
            {
                _Logging = value ?? throw new ArgumentNullException(nameof(Logging));

                // Propagate to all services that hold a reference
                if (_HealthCheckService != null)
                    _HealthCheckService.Logging = value;

                if (_GatewayService != null)
                    _GatewayService.Logging = value;

                if (_OpenApiService != null)
                    _OpenApiService.Logging = value;

                if (_RequestHistoryService != null)
                    _RequestHistoryService.Logging = value;

                if (_ManagementService != null)
                    _ManagementService.Logging = value;

                if (_ManagementHistoryService != null)
                    _ManagementHistoryService.Logging = value;

                if (_ConfigurationReloadService != null)
                    _ConfigurationReloadService.Logging = value;

                _Completion.Logging = value;
            }
        }

        #endregion

        #region Private-Members

        private static string _Header = "[SwitchboardDaemon] ";
        private static int _ProcessId = Environment.ProcessId;
        private SwitchboardSettings _Settings = null;
        private volatile SwitchboardCallbacks _Callbacks = new SwitchboardCallbacks();
        private readonly object _CallbacksLock = new object();
        private readonly object _LoopsLock = new object();
        private readonly SwitchboardHostOptions _Options;
        private int _StartRequested = 0;
        private int _Started = 0;
        private Serializer _Serializer = new Serializer();
        private LoggingModule _Logging = null;
        private TelemetryService _TelemetryService = null;
        private HealthCheckService _HealthCheckService = null;
        private GatewayService _GatewayService = null;
        private OpenApiService _OpenApiService = null;
        private Webserver _ManagementWebserver = null;
        private WebserverSettings _ManagementWebserverSettings = null;
        private readonly CancellationTokenSource _ManagementConnections = new CancellationTokenSource();
        private List<GatewayListener> _Listeners = new List<GatewayListener>();
        private readonly InstanceReadiness _Readiness = new InstanceReadiness();
        private readonly DrainableRegistry _Drainables = new DrainableRegistry();
        private int _StopStarted = 0;
        private int _ListenersStopped = 0;

        private IDatabaseDriver _DatabaseDriver = null;
        private SwitchboardClient _Client = null;
        private SwitchboardOrigins _Origins = null;
        private SwitchboardLearnedAffinity _LearnedAffinity = null;
        private ManagementService _ManagementService = null;
        private RequestHistoryCaptureService _RequestHistoryService = null;
        private ManagementHistoryCaptureService _ManagementHistoryService = null;
        private Switchboard.Core.Analytics.AnalyticsRecorder _AnalyticsRecorder = null;
        private Switchboard.Core.Analytics.AnalyticsFlushService _AnalyticsFlush = null;
        private Switchboard.Core.Analytics.AnalyticsReader _AnalyticsReader = null;
        private Switchboard.Core.Analytics.AnalyticsGaugeSampler _AnalyticsSampler = null;
        private Switchboard.Core.Analytics.AnalyticsStorageService _AnalyticsStorage = null;
        private readonly DateTime _StartedUtc = DateTime.UtcNow;
        private Switchboard.Core.Analytics.AnalyticsQueryService _AnalyticsQuery = null;
        private ResponseCacheService _ResponseCache = null;
        private Switchboard.Core.SharedState.ISharedStateStore _SharedState = null;
        private Switchboard.Core.SharedState.ISharedStateStore _LearnedAffinityStore = null;
        private AcmeCertificateService _AcmeService = null;
        private Switchboard.Core.Certificates.CertificateManager _Certificates = null;
        private Switchboard.Core.Scripting.IScriptHost _ScriptHost = null;
        private AcmeChallengeListener _AcmeListener = null;
        private ConfigurationReloadService _ConfigurationReloadService = null;
        private OriginAddressExpansionService _OriginExpansion = null;
        private Switchboard.Core.Tcp.TcpProxyService _TcpProxy = null;
        private readonly ListenerAliasMap _ListenerAliases = new ListenerAliasMap();
        private TcpSessionCaptureService _TcpSessionService = null;
        private readonly CompletionDispatcher _Completion = new CompletionDispatcher();
        private readonly HistoryCleanupPacer _HistoryCleanupPacer = new HistoryCleanupPacer();
        private List<Switchboard.Core.Tcp.TcpListenerHost> _TcpListeners = new List<Switchboard.Core.Tcp.TcpListenerHost>();

        private bool _IsDisposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start: validate the settings, open the database, seed the default administrator when there
        /// are no users, import the settings' resources, then bind every listener and start every background service.
        /// The same as <see cref="SwitchboardDaemon(SwitchboardSettings, SwitchboardHostOptions)"/> with default
        /// <see cref="SwitchboardHostOptions"/>.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        /// <exception cref="ListenerConfigurationException">Thrown when the listener configuration is invalid (for example
        /// endpoints with no <c>Listeners.Http</c>, or the management port shared with a listener), or when a listener
        /// cannot bind. Nothing is left running.</exception>
        public SwitchboardDaemon(SwitchboardSettings settings)
            : this(settings, new SwitchboardHostOptions())
        {
        }

        /// <summary>
        /// Instantiate for an embedding host (7.1.0). The constructor validates the settings, opens the database, seeds
        /// the default administrator when <see cref="SwitchboardHostOptions.SeedDefaultAdmin"/> is true and there are no
        /// users, and imports the settings' origins, endpoints, TCP endpoints, and blocked headers. With
        /// <see cref="SwitchboardHostOptions.AutoStart"/> true it then binds every listener and starts every background
        /// service, as <see cref="SwitchboardDaemon(SwitchboardSettings)"/> does. With it false nothing listens and no
        /// background loop runs (health checks, configuration reload, DNS expansion, analytics flush and sampling,
        /// history writers and cleanup, ACME, the shared state store, telemetry export) until <see cref="StartAsync"/>.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="options">Host options; copied, so later changes to the instance have no effect.</param>
        /// <exception cref="ArgumentNullException">Thrown when settings or options is null.</exception>
        /// <exception cref="ManagementConfigurationException">Thrown when <see cref="SwitchboardHostOptions.SeedDefaultAdmin"/>
        /// is false, <c>Management.Enable</c> is true, and <c>Management.AdminToken</c> is null, empty, only whitespace, or
        /// <see cref="Constants.DefaultAdminToken"/>. Thrown before the database is opened; nothing is left running.</exception>
        /// <remarks>With <see cref="SwitchboardHostOptions.SeedDefaultAdmin"/> false, a database seeded by an earlier start
        /// still holds the default administrator and its credential. The constructor logs a warning when that user still
        /// has the default password or that credential still accepts the default bearer token (never logging either);
        /// remove or change them.</remarks>
        /// <exception cref="ListenerConfigurationException">Thrown when the listener configuration is invalid (for example
        /// endpoints with no <c>Listeners.Http</c>, or the management port shared with a listener), or, with
        /// <see cref="SwitchboardHostOptions.AutoStart"/> true, when a listener cannot bind. Nothing is left running.</exception>
        public SwitchboardDaemon(SwitchboardSettings settings, SwitchboardHostOptions options)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            ArgumentNullException.ThrowIfNull(options);
            _Options = new SwitchboardHostOptions
            {
                AutoStart = options.AutoStart,
                SeedDefaultAdmin = options.SeedDefaultAdmin,
                PersistGeneratedSecrets = options.PersistGeneratedSecrets,
                SettingsFilePath = options.SettingsFilePath,
                SharedStateStore = options.SharedStateStore,
                LearnedAffinityStore = options.LearnedAffinityStore,
                SharedStateStoreTimeoutMs = options.SharedStateStoreTimeoutMs,
                DnsProvider = options.DnsProvider
            };
            _HistoryCleanupPacer.PressureSource = HistoryWriterQueueFill;

            try
            {
                InitializeGlobals();
                if (_Options.AutoStart)
                {
                    Interlocked.Exchange(ref _StartRequested, 1);
                    StartServicesAsync(false, CancellationToken.None).GetAwaiter().GetResult();
                }
            }
            catch (Exception e) when (e is ListenerConfigurationException || e is ManagementConfigurationException)
            {
                _Logging?.Alert(_Header + e.Message);
                Dispose();
                throw;
            }

            if (_Options.AutoStart)
                _Logging.Info(_Header + "Switchboard Server started using process ID " + _ProcessId);
            else
                _Logging.Info(_Header + "Switchboard prepared using process ID " + _ProcessId + "; listeners start when the host calls StartAsync");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Dispose.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_IsDisposed)
            {
                if (disposing)
                {
                    // Stop accepting everywhere first, then let requests in flight finish (up to the drain timeout)
                    // before anything they depend on is torn down. After StopAsync this does not wait again.
                    _Readiness.BeginShutdown();
                    StopListeners();

                    if (_ConfigurationReloadService != null) _ConfigurationReloadService.ConfigurationChanged = null;
                    _ConfigurationReloadService?.Dispose();
                    _ConfigurationReloadService = null;

                    // Health probes stop with the daemon (they used to keep probing origins after Dispose).
                    StopHealthChecks();

                    _OriginExpansion?.Dispose();
                    _OriginExpansion = null;

                    _Certificates?.Dispose();
                    _Certificates = null;

                    _AcmeService?.Dispose();
                    _AcmeService = null;

                    _AcmeListener?.Dispose();
                    _AcmeListener = null;

                    _ManagementService?.Dispose();
                    _ManagementService = null;

                    _ManagementHistoryService?.Dispose();
                    _ManagementHistoryService = null;

                    _RequestHistoryService?.Dispose();
                    _RequestHistoryService = null;

                    _OpenApiService?.Dispose();
                    _OpenApiService = null;

                    _GatewayService?.Dispose();
                    _ResponseCache?.Dispose();
                    _ResponseCache = null;
                    // Host-supplied stores (SwitchboardHostOptions) are wrapped; stopping the wrapper never disposes them.
                    if (!ReferenceEquals(_LearnedAffinityStore, _SharedState))
                        Switchboard.Core.SharedState.SharedStateBootstrap.Stop(_LearnedAffinityStore);
                    _LearnedAffinityStore = null;
                    Switchboard.Core.SharedState.SharedStateBootstrap.Stop(_SharedState);
                    _SharedState = null;
                    _GatewayService = null;

                    _TelemetryService?.Dispose();
                    _TelemetryService = null;

                    foreach (GatewayListener listener in _Listeners) listener.Dispose();
                    _Listeners.Clear();

                    // TCP proxy (v7): connections still open after the drain in StopListeners are closed here.
                    foreach (Switchboard.Core.Tcp.TcpListenerHost tcpListener in _TcpListeners)
                    {
                        _Drainables.Unregister(tcpListener);
                        tcpListener.Dispose();
                    }
                    _TcpListeners.Clear();
                    _TcpProxy?.Dispose();
                    _TcpProxy = null;

                    // After the proxy, so the sessions it closed at shutdown are written.
                    _TcpSessionService?.Dispose();
                    _TcpSessionService = null;

                    // After the gateway and the TCP proxy, so their last summaries are delivered (E6). StopListeners
                    // already drained what was queued while requests finished; this waits for the rest.
                    _Completion.Dispose(TimeSpan.FromMilliseconds(Math.Max(0, _Settings?.Shutdown?.DrainTimeoutMs ?? 0)));

                    _AnalyticsStorage?.Dispose();
                    _AnalyticsStorage = null;

                    _AnalyticsSampler?.Dispose();
                    _AnalyticsSampler = null;

                    // After the gateway and the TCP proxy, so their last records are in the final flush.
                    Switchboard.Core.Telemetry.AnalyticsTelemetry.ClearSource(_AnalyticsFlush);
                    _AnalyticsFlush?.Dispose();
                    _AnalyticsFlush = null;

                    CloseManagementConnections();
                    _ManagementWebserver?.Dispose();
                    _ManagementWebserver = null;
                    _ManagementConnections.Dispose();

                    _DatabaseDriver?.Dispose();
                    _DatabaseDriver = null;

                    _Client = null;

                    _Logging?.Dispose();
                    _Logging = null;

                    _Serializer = null;
                    _Settings = null;

                    _IsDisposed = true;
                }
            }
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Start a daemon constructed with <see cref="SwitchboardHostOptions.AutoStart"/> false (7.1.0): start the
        /// background services, bind every HTTP listener, every TCP listener, and the management listener, and mark
        /// readiness ready, so <see cref="Constants.ReadinessPath"/> answers 200 from then on. Callbacks assigned before
        /// this call are in place for the first request and the first connection. Must not run concurrently with
        /// <see cref="Dispose()"/> or <see cref="StopAsync"/>.
        /// </summary>
        /// <param name="token">Cancellation token, checked before each step that binds or waits (the first DNS expansion
        /// and the ACME certificate load). Cancelling throws <see cref="OperationCanceledException"/>.</param>
        /// <returns>Task that completes when every listener is started.</returns>
        /// <exception cref="ObjectDisposedException">Thrown after <see cref="Dispose()"/>.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the daemon was already started (by this method, or by the
        /// constructor with <see cref="SwitchboardHostOptions.AutoStart"/> true), or when <see cref="StopAsync"/> was
        /// called first.</exception>
        /// <exception cref="ListenerConfigurationException">Thrown when a listener cannot bind, including a port that
        /// another process took since construction.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        /// <remarks>When this method throws for any reason other than being called at the wrong time, whatever it started
        /// is stopped and the daemon is disposed; build a new one to try again.</remarks>
        public async Task StartAsync(CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(_IsDisposed, this);
            if (Volatile.Read(ref _StopStarted) == 1)
                throw new InvalidOperationException("The daemon was stopped; construct a new SwitchboardDaemon to start again.");
            if (Interlocked.Exchange(ref _StartRequested, 1) == 1)
                throw new InvalidOperationException("The daemon is already started; StartAsync runs once, and not at all when SwitchboardHostOptions.AutoStart is true.");

            try
            {
                await StartServicesAsync(true, token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // Nothing is left half running: the listeners and services that did start are stopped with the rest.
                _Logging?.Alert(_Header + "start failed: " + e.Message);
                Dispose();
                throw;
            }

            _Logging.Info(_Header + "Switchboard Server started using process ID " + _ProcessId);
        }

        /// <summary>
        /// Shut down gracefully: report not ready on <see cref="Constants.ReadinessPath"/>, keep serving for
        /// <c>Shutdown.ReadinessGraceMs</c> so load balancers stop sending traffic, stop accepting on every listener (and
        /// every registered <see cref="Drainables"/> entry), then wait up to <c>Shutdown.DrainTimeoutMs</c> for HTTP
        /// requests and TCP connections in flight. Call <see cref="Dispose()"/> afterwards to release everything; it does
        /// not drain again, but it does wait for a TCP session handler still running past the drain (through the handler's
        /// exit window, about 9 seconds at most) so that session's record and summary are written before history and the
        /// completion queue stop. Only the first call does the work; later calls return at once.
        /// </summary>
        /// <param name="token">Cancellation token. Cancelling ends the grace period and the drain wait early.</param>
        /// <returns>Task.</returns>
        public async Task StopAsync(CancellationToken token = default)
        {
            if (_IsDisposed) return;
            if (Interlocked.Exchange(ref _StopStarted, 1) == 1) return;

            _Readiness.BeginShutdown();
            int graceMs = _Settings?.Shutdown?.ReadinessGraceMs ?? 0;
            int drainMs = _Settings?.Shutdown?.DrainTimeoutMs ?? 0;
            _Logging?.Info(_Header + "shutting down: readiness reports not ready"
                + (graceMs > 0 ? "; serving for " + graceMs + "ms before listeners stop accepting" : "")
                + "; requests in flight get up to " + drainMs + "ms");

            if (graceMs > 0)
            {
                try
                {
                    await Task.Delay(graceMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            await StopListenersAsync(TimeSpan.FromMilliseconds(drainMs), token).ConfigureAwait(false);

            // Nothing is served any more, so origins are no longer probed.
            StopHealthChecks();
        }

        /// <summary>
        /// Describe the configured listeners with their runtime state (bound, in flight, endpoints served), in
        /// configuration order: HTTP listeners, then TCP listeners. TCP listeners are reported bound only when an
        /// <see cref="IListenerHost"/> for them is registered in <see cref="Drainables"/>. A listener renamed since
        /// startup is described through the running listener it was renamed from (<see cref="ListenerInfo.RenamedFrom"/>).
        /// </summary>
        /// <returns>Listeners. Never null.</returns>
        public List<ListenerInfo> DescribeListeners()
        {
            return ManagementService.DescribeListeners(_Settings, _Listeners.ToList(), _Drainables, _ListenerAliases);
        }

        /// <summary>
        /// Collect every metric now and render it in Prometheus text exposition format 0.0.4 (v7.4.0), the same text the
        /// management listener serves at <c>Telemetry.Metrics.Prometheus.Path</c>. Lets an embedding application expose
        /// the metrics on its own server. Thread-safe; scrapes are serialized.
        /// </summary>
        /// <returns>The text, or null when <c>Telemetry.Metrics.Prometheus.Enable</c> was false at start, before the start
        /// step, and after disposal.</returns>
        public string GetPrometheusMetrics()
        {
            return _TelemetryService?.ScrapePrometheus();
        }

        /// <summary>
        /// The open WebSocket connections on endpoints with a <c>Hooks.WebSocketInterceptor</c>, oldest first, so the
        /// application can close one (<see cref="IWebSocketConnectionHandle.CloseAsync"/>), for example when a session is
        /// revoked. Byte-relayed tunnels on endpoints without an interceptor are not listed. Thread-safe; the list is a
        /// snapshot.
        /// </summary>
        /// <param name="endpointIdentifier">Only this endpoint's connections; null lists every endpoint's.</param>
        /// <returns>Handles. Never null; empty before the gateway starts and after disposal.</returns>
        public List<IWebSocketConnectionHandle> GetWebSocketConnections(string endpointIdentifier = null)
        {
            GatewayService gateway = _GatewayService;
            return gateway == null ? new List<IWebSocketConnectionHandle>() : gateway.GetWebSocketConnections(endpointIdentifier);
        }

        /// <summary>
        /// Replace the whole running configuration with one defined in code (7.1.0): origins, HTTP endpoints, TCP
        /// endpoints, and blocked headers. The configuration is validated first with the checks behind
        /// <c>POST /config/validate</c>; any error throws <see cref="SwitchboardConfigurationException"/> and nothing
        /// changes. Otherwise the database rows are replaced in one transaction and the running configuration follows in
        /// the same step, so a later reload never brings back a removed resource. Warnings are logged.
        /// Applied resources count as the host's own configuration, like settings-file resources: the management API
        /// lists them with <c>Source</c> <c>SettingsFile</c> and refuses to change or delete them (409); drain and undrain
        /// still work. An origin whose identifier was already running keeps its health, ejection, drain, and DNS-expanded
        /// instances, so requests in flight and the next ones are not disturbed. A new origin takes traffic once its first
        /// health check passes (as at startup), so to move traffic to a new origin with no gap, apply it first and route to
        /// it in a later apply. Callable before <see cref="StartAsync"/>; the health checks follow once started.
        /// Thread safe: applies, and the background reload, run one at a time.
        /// </summary>
        /// <param name="configuration">The whole configuration. Cannot be null; null entries in its lists are ignored.</param>
        /// <param name="token">Cancellation token, honored until the rows are committed.</param>
        /// <returns>Every warning found; empty when there were none. Never null. Includes a
        /// <see cref="ConfigurationReloadPendingCode"/> warning when the configuration was committed but loading it into the
        /// running configuration failed (for example a database read error right after the commit): the apply is not undone
        /// and is not reported as failed; the background reload (every few seconds once started) or
        /// <see cref="ReloadConfigurationAsync"/> makes it live.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="configuration"/> is null.</exception>
        /// <exception cref="ObjectDisposedException">Thrown after <see cref="Dispose()"/>.</exception>
        /// <exception cref="SwitchboardConfigurationException">Thrown when the configuration has an error; nothing changed.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled before the commit.</exception>
        public async Task<List<ConfigurationIssue>> ApplyConfigurationAsync(SwitchboardConfiguration configuration, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            ConfigurationReloadService reload = _ConfigurationReloadService;
            ObjectDisposedException.ThrowIf(_IsDisposed || reload == null, this);
            token.ThrowIfCancellationRequested();

            ConfigurationReplacement rows = ConfigurationProjection.ToRows(configuration, DateTime.UtcNow);
            List<ConfigurationIssue> issues = ConfigurationProjection.CheckIdentifiers(configuration);
            (bool storeShared, bool affinityShared) = EffectiveSharedStateSharing();
            issues.AddRange(ConfigurationValidator.Validate(rows.Endpoints, rows.Origins, rows.Routes, rows.Mappings, rows.TcpEndpoints, _Settings, _Callbacks, storeShared, affinityShared));
            if (issues.Any(i => !i.IsWarning))
            {
                _Logging?.Warn(_Header + "configuration not applied: " + issues.Count(i => !i.IsWarning) + " error(s)");
                throw new SwitchboardConfigurationException(issues);
            }

            List<ConfigurationIssue> warnings = issues.Where(i => i.IsWarning).ToList();
            foreach (ConfigurationIssue warning in warnings)
                _Logging?.Warn(_Header + "configuration warning " + warning.Code + ": " + warning.Message);

            Exception reloadFailure = await reload.ReplaceAsync(rows, token).ConfigureAwait(false);
            _Logging?.Info(_Header + "configuration applied: "
                + rows.Origins.Count + " origin(s), "
                + rows.Endpoints.Count + " endpoint(s), "
                + rows.TcpEndpoints.Count + " TCP endpoint(s), "
                + rows.BlockedHeaders.Count + " blocked header(s)"
                + (reloadFailure != null ? "; the running configuration follows at the next reload" : ""));
            if (reloadFailure != null)
            {
                // The rows are committed, so the apply succeeded; only the step that makes them live failed, and the
                // background reload (or ReloadConfigurationAsync) retries it.
                warnings.Add(new ConfigurationIssue(
                    ConfigurationReloadPendingCode,
                    "The configuration was saved, but loading it into the running configuration failed (" + reloadFailure.GetType().Name
                        + "); the next configuration reload applies it. Call ReloadConfigurationAsync to retry now.",
                    true));
            }
            return warnings;
        }

        /// <summary>
        /// The hook buffer budget of the running gateway (SB-5), or null before it starts. For tests and diagnostics.
        /// </summary>
        internal Switchboard.Core.Services.HookBufferBudget HookBufferBudget
        {
            get => _GatewayService?.HookBuffers;
        }

        /// <summary>
        /// Read the stored configuration now instead of at the next poll (7.1.0), for a host that changed the database
        /// through the management API or from another instance and wants the change live at once. Waits for an apply in
        /// progress. Callable before <see cref="StartAsync"/>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the configuration changed; false when it matched what was running.</returns>
        /// <exception cref="ObjectDisposedException">Thrown after <see cref="Dispose()"/>.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public async Task<bool> ReloadConfigurationAsync(CancellationToken token = default)
        {
            ConfigurationReloadService reload = _ConfigurationReloadService;
            ObjectDisposedException.ThrowIf(_IsDisposed || reload == null, this);
            return await reload.ReloadAsync(token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        // Redaction rules (v7.4.0) are checked when saved; rules from the settings file are checked here. Invalid rules
        // never stop startup: a rule whose expression does not compile matches no name and replaces values whole.
        private void WarnHistoryRedaction()
        {
            foreach (ListenerValidationIssue issue in ListenerValidator.ValidateHistoryRedaction(_Settings.Listeners, _Settings.RequestHistory))
                _Logging.Warn(_Header + "settings: " + issue.Code + ": " + issue.Message);

            bool hashes = HistoryRedactor.AnyHashRule(_Settings.RequestHistory.Redaction.Rules)
                || _Settings.Listeners.Http.Exists(l => l?.History?.Redaction != null && HistoryRedactor.AnyHashRule(l.History.Redaction.Rules))
                || _Settings.Endpoints.Exists(e => e?.History?.Redaction != null && HistoryRedactor.AnyHashRule(e.History.Redaction.Rules));
            if (hashes && HistoryRedactor.UsesProcessKey(_Settings.RequestHistory.Redaction.HashKey, _Settings.Management.SecretEncryptionKey))
                _Logging.Warn(_Header + "request history Hash redaction rules use a per-process key (neither RequestHistory.Redaction.HashKey nor Management.SecretEncryptionKey is set); hashes will differ after a restart and between instances");
        }

        // Stop the health probes: detach the service from the reload and DNS expansion loops, then dispose it. Idempotent.
        private void StopHealthChecks()
        {
            HealthCheckService health = Interlocked.Exchange(ref _HealthCheckService, null);
            if (health == null) return;
            if (_ConfigurationReloadService != null) _ConfigurationReloadService.HealthCheckService = null;
            if (_OriginExpansion != null) _OriginExpansion.HealthCheckService = null;
            health.Dispose();
        }

        // Log a warning for every HTTP endpoint whose Hooks policy names a decision handler or WebSocket interceptor, and
        // every TCP endpoint whose Handler names a key, that the given callbacks cannot resolve (D2). Runs in the start
        // step, before any listener accepts, and again whenever Callbacks is assigned after that.
        private void WarnUnresolvedHooks(SwitchboardCallbacks callbacks)
        {
            SwitchboardSettings settings = _Settings;
            LoggingModule logging = _Logging;
            if (settings == null || logging == null) return;
            if (settings.Endpoints != null)
            {
                foreach (ApiEndpoint endpoint in settings.Endpoints.ToList())
                {
                    if (endpoint == null) continue;
                    string key = HookHandlerValidator.UnresolvedDecisionHandler(callbacks, endpoint);
                    if (key != null) logging.Warn(_Header + HookHandlerValidator.WarningCode + ": " + HookHandlerValidator.DecisionMessage(endpoint.Identifier, key));
                    string bodyFilter = HookHandlerValidator.UnresolvedRequestBodyFilter(callbacks, endpoint);
                    if (bodyFilter != null) logging.Warn(_Header + HookHandlerValidator.WarningCode + ": " + HookHandlerValidator.RequestBodyFilterMessage(endpoint.Identifier, bodyFilter));
                    string interceptor = HookHandlerValidator.UnresolvedWebSocketInterceptor(callbacks, endpoint);
                    if (interceptor != null) logging.Warn(_Header + HookHandlerValidator.WarningCode + ": " + HookHandlerValidator.WebSocketMessage(endpoint.Identifier, interceptor));
                }
            }
            if (settings.TcpEndpoints != null)
            {
                foreach (TcpEndpoint tcpEndpoint in settings.TcpEndpoints.ToList())
                {
                    if (tcpEndpoint == null) continue;
                    string handler = HookHandlerValidator.UnresolvedTcpSessionHandler(callbacks, tcpEndpoint);
                    if (handler != null) logging.Warn(_Header + HookHandlerValidator.WarningCode + ": " + HookHandlerValidator.TcpSessionMessage(tcpEndpoint.Identifier, handler));
                }
            }
        }

        // Pushes the current callbacks into every service that consults them. Called with _CallbacksLock held, from the
        // Callbacks setter and right after the start path creates each consumer, so an assignment that races with
        // StartAsync is never lost.
        private void ApplyCallbacks()
        {
            SwitchboardCallbacks callbacks = _Callbacks;
            _GatewayService?.SetCallbacks(callbacks);
            Switchboard.Core.Tcp.TcpProxyService tcpProxy = _TcpProxy;
            if (tcpProxy != null) tcpProxy.Callbacks = callbacks;
        }

        // After PUT /settings: start the loops it switched on, and rebuild the OpenAPI document with the new metadata and
        // schemas at the next request.
        private void OnSettingsApplied()
        {
            StartLoopsInUse();
            _OpenApiService?.InvalidateDocument();
        }

        // E2.4: start the background loops of what is switched on now. Each start is idempotent, so this runs at start and
        // again after every settings change; a loop that was started keeps running when its setting is switched off.
        private void StartLoopsInUse()
        {
            SwitchboardSettings settings = _Settings;
            if (settings == null) return;
            lock (_LoopsLock)
            {
                bool analytics = settings.Analytics.Enable;
                bool histories = settings.RequestHistory.Enable || settings.TcpSessionHistory.Enable
                    || (settings.Management.Enable && settings.ManagementHistory.Enable);
                if (analytics)
                {
                    _AnalyticsFlush?.Start();
                    _AnalyticsSampler?.Start();
                }
                if (analytics || histories) _AnalyticsStorage?.Start();
                if (settings.TcpSessionHistory.Enable) _TcpSessionService?.EnsureStarted();
                if (settings.ManagementHistory.Enable) _ManagementHistoryService?.EnsureStarted();
            }
        }

        // Fill of the fullest history writer queue (request, TCP session, management history). The writers share the
        // database, so the history cleanups (which share _HistoryCleanupPacer) yield to all of them.
        private double HistoryWriterQueueFill()
        {
            double fill = 0;
            RequestHistoryCaptureService requests = _RequestHistoryService;
            TcpSessionCaptureService sessions = _TcpSessionService;
            ManagementHistoryCaptureService calls = _ManagementHistoryService;
            if (requests != null) fill = Math.Max(fill, requests.QueueFill);
            if (sessions != null) fill = Math.Max(fill, sessions.QueueFill);
            if (calls != null) fill = Math.Max(fill, calls.QueueFill);
            return fill;
        }

        // Learned sessions by origin for the AffinitySessions gauge: a DNS instance's sessions roll up to its origin.
        internal static IReadOnlyDictionary<string, long> AffinitySessionsByOrigin(IReadOnlyDictionary<string, long> sessions, List<OriginServer> origins)
        {
            Dictionary<string, long> byOrigin = new Dictionary<string, long>(StringComparer.Ordinal);
            if (sessions == null || sessions.Count == 0) return byOrigin;
            Dictionary<string, string> parents = new Dictionary<string, string>(StringComparer.Ordinal);
            if (origins != null)
            {
                foreach (OriginServer origin in origins.ToList())
                {
                    if (origin == null || String.IsNullOrEmpty(origin.Identifier)) continue;
                    foreach (OriginServer instance in origin.Instances)
                        if (instance != null && !String.IsNullOrEmpty(instance.Identifier)) parents[instance.Identifier] = origin.Identifier;
                }
            }
            foreach (KeyValuePair<string, long> entry in sessions)
            {
                string id = parents.TryGetValue(entry.Key, out string parent) ? parent : entry.Key;
                byOrigin.TryGetValue(id, out long count);
                byOrigin[id] = count + entry.Value;
            }
            return byOrigin;
        }

        private void CreateDefaultAdminIfNeeded()
        {
            int userCount = _Client.Users.CountAsync().GetAwaiter().GetResult();
            if (userCount > 0)
                return;

            _Logging.Info(_Header + "first startup detected, creating default administrator account...");

            // Create default admin user
            Models.UserMaster adminUser = new Models.UserMaster(Constants.DefaultAdminUsername, isAdmin: true)
            {
                Email = Constants.DefaultAdminEmail,
                FirstName = "Default",
                LastName = "Administrator",
                Active = true,
                PasswordHash = PasswordHasher.Hash(Constants.DefaultAdminPassword),
                PasswordChangedUtc = DateTime.UtcNow,
                MustChangePassword = false
            };

            adminUser = _Client.Users.CreateAsync(adminUser).GetAwaiter().GetResult();

            // Create credential for admin user with known token
            string bearerToken = Constants.DefaultAdminToken;
            Models.Credential adminCredential = new Models.Credential
            {
                UserGUID = adminUser.GUID,
                Name = "Default Admin Credential",
                Description = "Auto-generated credential created on first startup",
                BearerToken = bearerToken,
                Active = true,
                // The default administrator must be able to administer — a read-only default
                // credential can authenticate but cannot create/update/delete anything.
                IsReadOnly = false
            };

            adminCredential = _Client.Credentials.CreateAsync(adminCredential).GetAwaiter().GetResult();

            // The password and bearer token are never written to standard output or the log: they are the documented
            // defaults (README, "Default credentials"), and library code must not print secrets on behalf of its host.
            _Logging.Warn(_Header + "created default administrator '" + adminUser.Username + "' (" + adminUser.Email + ", user " + adminUser.GUID
                + ") and credential " + adminCredential.GUID + " with the documented default password and bearer token; change both before exposing Switchboard");
        }

        // Warn about default credentials that still work: the default administrator's password always, and, when the host
        // turned seeding off (E1.5), the default bearer token too, since a database seeded by an earlier start keeps both.
        // Neither the password nor the token is ever logged.
        private void WarnIfDefaultCredentials()
        {
            string seedingOff = _Options.SeedDefaultAdmin ? "" : " (SeedDefaultAdmin is false, but an earlier start seeded it)";
            try
            {
                Models.UserMaster admin = _Client.Users.GetByUsernameAsync(Constants.DefaultAdminUsername).GetAwaiter().GetResult();
                if (admin != null && admin.Active && PasswordHasher.Verify(Constants.DefaultAdminPassword, admin.PasswordHash))
                    _Logging.Warn(_Header + "user '" + admin.Username + "' still has the default password" + seedingOff + "; change it on the Users page or with PUT /me/password, or deactivate the user, before exposing Switchboard");

                if (!_Options.SeedDefaultAdmin && _Client.Credentials is Client.Implementations.CredentialMethods credentials)
                {
                    Models.Credential stale = credentials.FindUsableByBearerTokenAsync(Constants.DefaultAdminToken).GetAwaiter().GetResult();
                    if (stale != null)
                        _Logging.Warn(_Header + "credential " + stale.GUID + " still accepts the documented default bearer token" + seedingOff + "; delete it, deactivate it, or regenerate its token before exposing Switchboard");
                }
            }
            catch (Exception e) when (e is InvalidOperationException || e is System.Data.Common.DbException)
            {
                _Logging.Warn(_Header + "could not check for default administrator credentials: " + e.Message);
            }
        }

        private void ImportSettingsToDatabase()
        {
            SettingsImportService importService = new SettingsImportService(
                _Settings,
                _Client,
                _Logging);

            // Runs even when the settings file defines nothing, so resources an earlier settings file defined are
            // released to the API (each with a warning).
            if (importService.HasItemsToImportAsync().GetAwaiter().GetResult())
                _Logging.Info(_Header + "synchronizing the settings file's resources with the database...");

            ImportResult result = importService.ImportAsync().GetAwaiter().GetResult();

            if (result.EndpointsImported > 0 || result.OriginsImported > 0 || result.BlockedHeadersImported > 0 || result.TcpEndpointsImported > 0)
            {
                _Logging.Info(_Header + "import complete: " + result.EndpointsImported + " endpoints, "
                    + result.OriginsImported + " origins, " + result.RoutesImported + " routes, "
                    + result.MappingsImported + " mappings, " + result.RewritesImported + " rewrites, "
                    + result.BlockedHeadersImported + " blocked headers, " + result.TcpEndpointsImported + " TCP endpoints imported");
            }

            if (result.EndpointsUpdated > 0 || result.OriginsUpdated > 0 || result.TcpEndpointsUpdated > 0)
            {
                _Logging.Info(_Header + "updated from the settings file: " + result.EndpointsUpdated + " endpoints, "
                    + result.OriginsUpdated + " origins, " + result.TcpEndpointsUpdated + " TCP endpoints");
            }

            if (result.EndpointsSkipped > 0 || result.OriginsSkipped > 0 || result.TcpEndpointsSkipped > 0)
            {
                _Logging.Debug(_Header + "already up to date: " + result.EndpointsSkipped + " endpoints, "
                    + result.OriginsSkipped + " origins, " + result.TcpEndpointsSkipped + " TCP endpoints");
            }

            if (result.InvalidPatternsSkipped > 0)
            {
                _Logging.Warn(_Header + "skipped " + result.InvalidPatternsSkipped + " route(s) or rewrite(s) with invalid URL patterns");
            }
        }

        private void InitializeGlobals()
        {
            #region Logging

            List<SyslogLogging.SyslogServer> syslogServers = new List<SyslogLogging.SyslogServer>();

            if (_Settings.Logging.Servers != null && _Settings.Logging.Servers.Count > 0)
            {
                foreach (Switchboard.Core.Settings.SyslogServer server in _Settings.Logging.Servers)
                {
                    syslogServers.Add(
                        new SyslogLogging.SyslogServer
                        {
                            Hostname = server.Hostname,
                            Port = server.Port
                        }
                    );
                }
            }

            if (syslogServers.Count > 0)
                _Logging = new LoggingModule(syslogServers);
            else
                _Logging = new LoggingModule();

            _Logging.Settings.MinimumSeverity = (Severity)_Settings.Logging.MinimumSeverity;
            // ConsoleLogging is an explicit choice, so skip SyslogLogging's interactive-terminal check: it fails in
            // containers, Kubernetes pods, systemd services, and with redirected stdout, where stdout is still
            // collected (docker logs, kubectl logs, journald). DetectConsole must be set before EnableConsole.
            _Logging.Settings.DetectConsole = false;
            _Logging.Settings.EnableConsole = _Settings.Logging.ConsoleLogging;
            _Logging.Settings.EnableColors = _Settings.Logging.EnableColors;

            // LogFilename stays as configured (a settings save writes it back); the logger gets the joined path. A name
            // that earlier saves prefixed with the directory again and again is repaired first.
            string configuredLogFilename = _Settings.Logging.LogFilename;
            bool logFilenameRepaired = _Settings.Logging.RepairLogFilename();

            if (!String.IsNullOrEmpty(_Settings.Logging.LogDirectory))
            {
                if (!Directory.Exists(_Settings.Logging.LogDirectory))
                    Directory.CreateDirectory(_Settings.Logging.LogDirectory);
            }

            if (!String.IsNullOrEmpty(_Settings.Logging.LogFilename))
            {
                _Logging.Settings.FileLogging = FileLoggingMode.FileWithDate;
                _Logging.Settings.LogFilename = _Settings.Logging.ResolveLogFilename();
            }

            if (logFilenameRepaired)
            {
                _Logging.Warn(_Header + "Logging.LogFilename '" + configuredLogFilename + "' repeated the log directory '"
                    + _Settings.Logging.LogDirectory + "'; using '" + _Settings.Logging.LogFilename + "' (the next settings save writes it back)");
            }

            #endregion

            #region Management-Validation

            // E1.5: a host that turns default seeding off must not leave the management API open to the documented
            // default token. AdminToken defaults to that token, so an explicit choice cannot be told from the default.
            // A whitespace-only token counts as not set.
            if (!_Options.SeedDefaultAdmin && _Settings.Management.Enable
                && (String.IsNullOrWhiteSpace(_Settings.Management.AdminToken)
                    || String.Equals(_Settings.Management.AdminToken.Trim(), Constants.DefaultAdminToken, StringComparison.Ordinal)))
            {
                throw new ManagementConfigurationException(
                    ManagementConfigurationException.CodeAdminTokenRequired,
                    ManagementConfigurationException.CodeAdminTokenRequired + ": SeedDefaultAdmin is false and Management.Enable is true, but Management.AdminToken is "
                        + (String.IsNullOrWhiteSpace(_Settings.Management.AdminToken) ? "not set" : "the documented default")
                        + ". Set Management.AdminToken to a secret of your own, or set Management.Enable to false.");
            }

            #endregion

            #region Listener-Validation

            // A Webserver section from v6 now sets only the management listener's bind settings.
            string legacyWebserver = _Settings.ApplyLegacyWebserver();
            if (legacyWebserver != null) _Logging.Warn(_Header + legacyWebserver);
            string legacyShutdown = _Settings.ApplyLegacyShutdownTimeout();
            if (legacyShutdown != null) _Logging.Warn(_Header + legacyShutdown);

            // An invalid listener configuration never reaches socket binding.
            List<ListenerValidationIssue> listenerErrors = ListenerValidator.Validate(_Settings.Listeners, _Settings.Management);
            if (listenerErrors.Count > 0) throw new ListenerConfigurationException(listenerErrors);

            // Before any socket is bound: a port another process already serves stops startup, also where the operating
            // system would let this instance bind a more specific address beside it (macOS, Windows).
            CheckPortsNotInUse();

            #endregion

            #region Database

            _Logging.Info(_Header + "initializing database (" + _Settings.Database.Type + ")");

            // E2.1: an in-memory store is private to this daemon and lost when it ends; with the management API on, changes
            // made through it look saved but do not survive a restart, so that case is a warning.
            if (_Settings.Database.IsInMemory())
            {
                string memory = "the database is in memory (Database.Filename " + DatabaseSettings.InMemoryFilename
                    + "): configuration, users, credentials, history, and analytics are lost when this daemon is disposed or the process exits";
                if (_Settings.Management.Enable) _Logging.Warn(_Header + memory + "; changes made through the management API do not survive a restart");
                else _Logging.Info(_Header + memory);
            }

            _DatabaseDriver = DatabaseDriverFactory.Create(_Settings.Database.Type, _Settings.Database.BuildConnectionString());
            _DatabaseDriver.OpenAsync().GetAwaiter().GetResult();
            _DatabaseDriver.InitializeSchemaAsync().GetAwaiter().GetResult();
            foreach (KeyValuePair<string, int> kvp in _DatabaseDriver.OrphanRowsRemoved)
                _Logging.Warn(_Header + "removed " + kvp.Value + " orphan row(s) from " + kvp.Key + " whose endpoint, origin, or user no longer exists");

            _Client = SwitchboardClient.CreateAsync(_DatabaseDriver).GetAwaiter().GetResult();
            _Origins = new SwitchboardOrigins(_Settings, _Client, () => _Logging);
            _LearnedAffinity = new SwitchboardLearnedAffinity(_Settings, () => IsStarted ? _GatewayService?.LearnedAffinity : null, () => _Logging);

            // Analytics (F1, F2, F7): the recorder is created even when Analytics.Enable is off, so it can be switched
            // on without a restart; off, every record call is one volatile read.
            _AnalyticsRecorder = new Switchboard.Core.Analytics.AnalyticsRecorder(_Settings.Analytics);
            _AnalyticsFlush = new Switchboard.Core.Analytics.AnalyticsFlushService(
                _Settings,
                _AnalyticsRecorder,
                _DatabaseDriver,
                _Settings.Analytics.ResolveInstanceId(_Settings.Management.Port),
                Constants.SoftwareVersion,
                _Logging);
            _AnalyticsReader = new Switchboard.Core.Analytics.AnalyticsReader(_DatabaseDriver, _AnalyticsFlush);
            Switchboard.Core.Telemetry.AnalyticsTelemetry.SetSource(_AnalyticsFlush);
            _Logging.Info(_Header + "analytics instance " + _AnalyticsFlush.InstanceId + (_Settings.Analytics.Enable ? "" : " (recording off)"));

            // Key for storing credential tokens encrypted at rest so administrators can reveal them. When the management
            // API is enabled and no key is configured, one is generated and saved to the settings file (unless the host
            // turned that off or has no settings file). ACME needs one as well, for the account key and the certificate's
            // private key.
            string keyFilePath = _Options.PersistGeneratedSecrets ? _Options.SettingsFilePath : null;
            _Client.TokenCipher = Switchboard.Core.Security.SecretEncryptionKeyLoader.Resolve(_Settings.Management, keyFilePath, _Logging, _Settings.Management.Enable || _Settings.Acme.Enable || _Settings.Certificates.IsActive);

            _Logging.Info(_Header + "database initialized successfully");

            // Check if this is first startup (no users exist). An embedding host can turn seeding off (E1.5).
            if (_Options.SeedDefaultAdmin) CreateDefaultAdminIfNeeded();
            WarnIfDefaultCredentials();

            // Import configuration from settings file to database
            ImportSettingsToDatabase();

            // Project database-managed configuration (dashboard/management API changes) into the live
            // in-memory settings. The file-loaded settings are the baseline; database-only resources
            // are merged on top so they take effect without a restart. Hydrate once now, before the
            // gateway and health-check services are constructed, so they see the full configuration.
            _ConfigurationReloadService = new ConfigurationReloadService(_Settings, _Client, _Logging);
            try
            {
                _ConfigurationReloadService.ReloadAsync().GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                _Logging.Warn(_Header + "unable to load database configuration at startup, using file settings only: " + e.Message);
            }

            // Endpoints from the settings file and the database are known now. Refuse to start when none of them could
            // be served, rather than run and proxy nothing.
            ListenerValidationIssue noListeners = ListenerValidator.CheckHttpListenersPresent(_Settings.Listeners, _Settings.Endpoints.Count);
            if (noListeners != null) throw new ListenerConfigurationException(new List<ListenerValidationIssue> { noListeners });

            foreach (ListenerValidationIssue warning in ListenerValidator.EndpointWarnings(
                _Settings.Listeners,
                _Settings.Endpoints.Where(e => e != null).Select(e => new KeyValuePair<string, List<string>>(e.Identifier, e.Listeners))))
                _Logging.Warn(_Header + warning.Message);

            // TCP endpoints (v7): problems are logged; an endpoint whose listener is not here is inactive.
            Dictionary<string, OriginTypeEnum> originTypes = new Dictionary<string, OriginTypeEnum>(StringComparer.Ordinal);
            foreach (OriginServer o in _Settings.Origins.Where(o => o != null && !String.IsNullOrEmpty(o.Identifier))) originTypes[o.Identifier] = o.Type;
            foreach (TcpEndpoint tcpEndpoint in _Settings.TcpEndpoints.Where(t => t != null))
                foreach (ListenerValidationIssue issue in TcpEndpointValidator.Validate(tcpEndpoint, _Settings.Listeners, originTypes, _Settings.TcpEndpoints, true))
                    _Logging.Warn(_Header + issue.Code + ": " + issue.Message);

            #endregion

            // Created here so a host can replace its Resolver before StartAsync; it resolves nothing until started.
            _OriginExpansion = new OriginAddressExpansionService(_Settings, _Logging);
            _OriginExpansion.Analytics = _AnalyticsRecorder;
        }

        // The start path: everything that binds a socket or runs in the background. Runs once, from the constructor when
        // AutoStart is true (deferred false, exactly the 7.0.1 order), or from StartAsync (deferred true: the ports are
        // probed again, since another process may have taken one since construction).
        private async Task StartServicesAsync(bool deferred, CancellationToken token)
        {
            if (deferred)
            {
                token.ThrowIfCancellationRequested();
                CheckPortsNotInUse();
            }

            // E2.4: loops for analytics and the histories run only while they are on; StartLoopsInUse (at the end of
            // this method, and after PUT /settings) starts the ones switched on later.
            if (_Settings.Analytics.Enable) _AnalyticsFlush.Start();

            #region Services

            // Construct telemetry first so the shared meter/activity source have a listening provider
            // before the hot path (health checks, gateway) begins recording measurements.
            // The Prometheus scrape endpoint (v7.4.0) needs the meter provider even when OTLP telemetry is off.
            if (_Settings.Telemetry.Enable || _Settings.Telemetry.Metrics.Prometheus.Enable)
            {
                _TelemetryService = new TelemetryService(
                    _Settings.Telemetry,
                    _Settings,
                    _Logging);

                if (_Settings.Telemetry.Enable) _Logging.Info(_Header + "telemetry enabled");
                if (_Settings.Telemetry.Metrics.Prometheus.Enable && !_Settings.Management.Enable)
                    _Logging.Warn(_Header + "settings: " + PrometheusSettingsValidator.CodeManagementDisabled
                        + ": the Prometheus scrape endpoint is enabled but Management.Enable is false; GetPrometheusMetrics still returns the text");
            }

            // Started once: a second start step (which StartAsync refuses) would otherwise leave the first probing.
            _HealthCheckService?.Dispose();
            _HealthCheckService = new HealthCheckService(
                _Settings,
                _Logging,
                _Serializer);
            _HealthCheckService.Analytics = _AnalyticsRecorder;

            // Reconcile health checks on every subsequent reload. The database is watched whatever Management.Enable
            // is: another instance sharing the database (or a tool writing to it) can change the configuration, so a
            // gateway-only instance must pick those changes up too.
            _ConfigurationReloadService.HealthCheckService = _HealthCheckService;
            _ConfigurationReloadService.StartMonitor();

            lock (_CallbacksLock)
            {
                _GatewayService = new GatewayService(
                    _Settings,
                    _Callbacks,
                    _Logging,
                    _Serializer);
                ApplyCallbacks();
            }

            // Hook keys this process cannot resolve (D2): HTTP decision handlers, WebSocket interceptors, and TCP session
            // handlers. Checked here, before any listener accepts, so a host that constructs with AutoStart false and
            // assigns callbacks before StartAsync is checked against them; assigning Callbacks later checks again.
            WarnUnresolvedHooks(_Callbacks);

            _GatewayService.Analytics = _AnalyticsRecorder;
            _GatewayService.AnalyticsInstanceId = _AnalyticsFlush.InstanceId;
            _Completion.Logging = _Logging;
            _GatewayService.Completion = _Completion;
            _GatewayService.ListenerAliases = _ListenerAliases;

            // Origins expanded from DNS (Connection.ExpandAddresses, or Connection.Srv since 7.4.0): instances refreshed in the background.
            _OriginExpansion.HealthCheckService = _HealthCheckService;
            GatewayService gatewayForExpansion = _GatewayService;
            _OriginExpansion.InstanceRemoved = id => gatewayForExpansion.HttpClients.Remove(id);
            if (_Settings.Origins.Exists(o => o != null && o.Connection.Expands))
            {
                using (CancellationTokenSource firstResolve = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    firstResolve.CancelAfter(TimeSpan.FromSeconds(5));
                    try { await _OriginExpansion.PassAsync(firstResolve.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { _Logging.Warn(_Header + "DNS expansion of origins did not finish within 5 seconds; it continues in the background"); }
                }
            }
            _OriginExpansion.Start();

            _ResponseCache = new ResponseCacheService(_Settings.ResponseCache, _Logging);
            _GatewayService.ResponseCache = _ResponseCache;
            _Logging.Info(_Header + "response cache store: " + _ResponseCache.Store.Name);
            _SharedState = Switchboard.Core.SharedState.SharedStateBootstrap.Start(
                _Settings,
                _GatewayService,
                _Logging,
                _Options.SharedStateStore,
                _Options.LearnedAffinityStore,
                _Options.SharedStateStoreTimeoutMs);
            _LearnedAffinityStore = _GatewayService.LearnedAffinity?.Store ?? _SharedState;

            if (_Client != null)
            {
                SwitchboardClient client = _Client;
                _GatewayService.CredentialLookup = (key, lookupToken) => client.Credentials.ValidateBearerTokenAsync(key, lookupToken);
            }

            foreach (string problem in PolicyValidator.ValidateGlobal(_Settings.Forwarding, _Settings.Cors, _Settings.ErrorResponses))
                _Logging.Warn(_Header + "settings: " + problem);
            foreach (string problem in PolicyValidator.ValidateAcme(_Settings.Acme))
                _Logging.Warn(_Header + "settings: " + problem + " The first " + AcmeSettings.MaxHostNames + " in name order go into the certificate order.");
            foreach (string problem in PolicyValidator.ValidateAcmeDns(_Settings.Acme, _Options.DnsProvider != null))
                _Logging.Warn(_Header + "settings: " + problem);
            foreach (ListenerValidationIssue issue in CertificatesSettingsValidator.Validate(_Settings.Certificates, _Settings.Acme, _Options.OnDemandTlsAllowed != null))
                _Logging.Warn(_Header + "settings: " + issue.Code + ": " + issue.Message);

            WarnHistoryRedaction();

            if (String.IsNullOrEmpty(_Settings.AffinityCookieSecret)
                && _Settings.Endpoints.Exists(e => e != null && e.Affinity.Cookie.Enabled))
                _Logging.Warn(_Header + "AffinityCookieSecret is not set; affinity cookies use a per-process key and will not survive a restart or be shared across instances");

            // The gateway's OpenAPI document follows the running configuration: a reload that changed something marks it stale.
            _OpenApiService = new OpenApiService(
                _Settings,
                _Logging);
            _ConfigurationReloadService.ConfigurationChanged = _OpenApiService.InvalidateDocument;

            if (_Client != null)
            {
                if (_Settings.RequestHistory.Enable)
                {
                    _RequestHistoryService = new RequestHistoryCaptureService(
                        _Settings.RequestHistory,
                        _Client,
                        _Logging);

                    _GatewayService.RequestHistoryService = _RequestHistoryService;
                    _RequestHistoryService.Analytics = _AnalyticsRecorder;
                    _RequestHistoryService.CleanupPacer = _HistoryCleanupPacer;
                    _RequestHistoryService.HashSecretSource = () => _Settings.Management.SecretEncryptionKey;

                    _Logging.Info(_Header + "request history capture enabled");
                }

                if (_Settings.Management.Enable)
                {
                    _ManagementService = new ManagementService(
                        _Settings.Management,
                        _Client,
                        _Logging,
                        _Settings,
                        _Options.SettingsFilePath);
                    // A host without a settings file refuses PUT /settings (409 SettingsFileDisabled) instead of
                    // applying changes that a restart would silently drop.
                    _ManagementService.SettingsFileDisabled = _Options.SettingsFilePath == null;
                    _ManagementService.ResponseCache = _ResponseCache;
                    _ManagementService.HostSharedStateStoreName = Switchboard.Core.SharedState.HostSharedStateStore.DisplayName(_Options.SharedStateStore);
                    _ManagementService.ScriptHost = _ScriptHost;
                    _ManagementService.HostDnsProvider = _Options.DnsProvider != null;
                    _ManagementService.HostOnDemandGate = _Options.OnDemandTlsAllowed != null;
                    _ManagementService.HostLearnedAffinityStoreName = Switchboard.Core.SharedState.HostSharedStateStore.DisplayName(_Options.LearnedAffinityStore ?? _Options.SharedStateStore);
                    _ManagementService.SharedStateSharing = EffectiveSharedStateSharing;
                    _ManagementService.AnalyticsRecorder = _AnalyticsRecorder;
                    _ManagementService.AnalyticsReader = _AnalyticsReader;

                    _ManagementService.CredentialsChanged = () => _GatewayService?.ClearCredentialCache();
                    _ManagementService.CallbacksSource = () => _Callbacks;
                    _ManagementService.Readiness = _Readiness;
                    _ManagementService.ListenerSource = DescribeListeners;
                    _ManagementService.ListenerAliases = _ListenerAliases;
                    _ManagementService.Origins = _Origins;
                    _ManagementService.IsSettingsFileEndpoint = _ConfigurationReloadService.IsSettingsFileEndpoint;
                    _ManagementService.IsSettingsFileOrigin = _ConfigurationReloadService.IsSettingsFileOrigin;
                    _ManagementService.IsSettingsFileTcpEndpoint = _ConfigurationReloadService.IsSettingsFileTcpEndpoint;
                    _ManagementService.IsSettingsFileBlockedHeader = _ConfigurationReloadService.IsSettingsFileBlockedHeader;

                    // Management API history (F10): always created with the management API, so ManagementHistory.Enable
                    // can be switched on and off without a restart.
                    _ManagementHistoryService = new ManagementHistoryCaptureService(
                        _Settings.ManagementHistory,
                        _Client,
                        _Logging,
                        _Settings.Analytics.ResolveInstanceId(_Settings.Management.Port),
                        _Settings.Management.BasePath);
                    _ManagementService.ManagementHistoryCapture = _ManagementHistoryService;
                    _ManagementHistoryService.Analytics = _AnalyticsRecorder;
                    _ManagementHistoryService.CleanupPacer = _HistoryCleanupPacer;

                    _Logging.Info(_Header + "management API enabled at " + _Settings.Management.BasePath);
                }
            }

            #endregion

            #region ACME

            // Automatic TLS: serve the stored certificate (or a temporary self-signed one) before the listener starts.
            if (_Settings.Acme.Enable && _Client != null)
            {
                foreach (HttpListenerSettings l in _Settings.Listeners.Http.Where(l => l.Ssl.Enable && !String.IsNullOrEmpty(l.Ssl.PfxCertificateFile)))
                    _Logging.Info(_Header + "ACME is enabled; listener '" + l.Id + "' keeps its own Ssl.PfxCertificateFile");
                _AcmeService = new AcmeCertificateService(_Settings, new AcmeStore(_Client.AcmeRecords, _Client.TokenCipher), _Logging);
                _AcmeService.Analytics = _AnalyticsRecorder;
                _AcmeService.DnsProvider = _Options.DnsProvider;
                await _AcmeService.InitializeAsync(token).ConfigureAwait(false);
                if (_ManagementService != null) _ManagementService.Acme = _AcmeService;
            }

            #endregion

            #region Certificates

            // Per-name certificates (7.4.0): only when a feature needs them, so other configurations run as before.
            if (_Settings.Certificates.IsActive && _Client != null)
            {
                _Certificates = new Switchboard.Core.Certificates.CertificateManager(
                    _Settings,
                    _Client.TlsCertificates,
                    _Client.AcmeRecords,
                    _Client.TokenCipher,
                    _AcmeService,
                    _Options.OnDemandTlsAllowed,
                    _Logging);
                await _Certificates.InitializeAsync(token).ConfigureAwait(false);
                if (_ManagementService != null) _ManagementService.Certificates = _Certificates;
            }

            #endregion

            #region Listeners

            if (_Settings.OpenApi != null && _Settings.OpenApi.Enable && !_Settings.Management.Enable)
                _Logging.Warn(_Header + "OpenApi.Enable is set, but the gateway OpenAPI document is served on the management listener only, and Management.Enable is false");

            try
            {
                HttpChallengeProvider challenges = _AcmeService?.ChallengeProvider;
                foreach (HttpListenerSettings listenerSettings in _Settings.Listeners.Http)
                {
                    GatewayListener listener = new GatewayListener(listenerSettings, _GatewayService, challenges, _Readiness, _Logging);
                    _Listeners.Add(listener);
                    StartListener(listenerSettings.Id, listener.Url, listener.Start);
                }

                // TCP listeners (v7): one socket per Listeners.Tcp entry; connections go to the TCP proxy.
                // TCP session history (v7, F11): written by its own background writer when a database is open.
                if (_Client != null)
                {
                    _TcpSessionService = new TcpSessionCaptureService(_Settings, _Client, _Logging, _Settings.Analytics.ResolveInstanceId(_Settings.Management.Port));
                    _TcpSessionService.Analytics = _AnalyticsRecorder;
                    _TcpSessionService.CleanupPacer = _HistoryCleanupPacer;
                }
                _TcpProxy = new Switchboard.Core.Tcp.TcpProxyService(_Settings, _Logging, _TcpSessionService);
                _TcpProxy.Analytics = _AnalyticsRecorder;
                _TcpProxy.ListenerAliases = _ListenerAliases;
                _TcpProxy.Completion = _Completion;
                // Before the first TCP listener accepts, so its first connection sees the callbacks assigned so far
                // (TCP session handlers, E8, and the TCP completion callback, E6).
                lock (_CallbacksLock) ApplyCallbacks();
                foreach (TcpListenerSettings tcpSettings in _Settings.Listeners.Tcp.Where(t => t != null))
                {
                    Switchboard.Core.Tcp.TcpListenerHost tcpListener = new Switchboard.Core.Tcp.TcpListenerHost(tcpSettings, _TcpProxy, _Logging);
                    _TcpListeners.Add(tcpListener);
                    StartListener(tcpSettings.Id, tcpListener.Url, tcpListener.Start);
                    _Drainables.Register(tcpListener);
                }
                if (_ManagementService != null) _ManagementService.TcpProxy = _TcpProxy;

                // Analytics API (F4, F5): windowed answers from the stored rollups plus this instance's unwritten
                // records; the live route from the listeners, the TCP proxy, and the gateway in memory.
                _AnalyticsQuery = new Switchboard.Core.Analytics.AnalyticsQueryService(
                    _DatabaseDriver,
                    _AnalyticsReader,
                    _AnalyticsFlush,
                    _Settings,
                    _AnalyticsFlush.InstanceId,
                    Constants.SoftwareVersion);
                _AnalyticsQuery.HttpListeners = () => _Listeners.ToList();
                _AnalyticsQuery.TcpListeners = () => _TcpListeners.ToList();
                _AnalyticsQuery.TcpProxy = _TcpProxy;
                _AnalyticsQuery.Gateway = _GatewayService;
                _AnalyticsQuery.Readiness = _Readiness;
                if (_ManagementService != null) _ManagementService.Analytics = _AnalyticsQuery;

                if (_Settings.Management.Enable && _ManagementService != null)
                    StartManagementListener();
                else
                    _Logging.Info(_Header + "management API disabled; no management listener started");
            }
            catch (ListenerConfigurationException)
            {
                // One listener could not start: close the ones that did, so the process does not run half configured.
                StopListeners(TimeSpan.Zero);
                throw;
            }

            WebserverSettings livenessListener = _ManagementWebserverSettings ?? (_Listeners.Count > 0 ? _Listeners[0].Settings : null);
            WriteHealthcheckFile(Environment.GetEnvironmentVariable(Constants.HealthcheckFileVariable), livenessListener, _Logging);

            if (_AcmeService != null)
            {
                StartAcmeChallengeListener();
                _AcmeService.Start();
            }
            _Certificates?.Start();

            #endregion

            // Gauges (F3): sampled from existing state every Analytics.SampleIntervalSeconds.
            // Storage utilization (AN-70): measured in the background, logged once after start, sampled as DatabaseBytes.
            Switchboard.Core.Analytics.AnalyticsRecorder storageRecorder = _AnalyticsRecorder;
            Switchboard.Core.Analytics.AnalyticsStorageService storage = new Switchboard.Core.Analytics.AnalyticsStorageService(_DatabaseDriver, _Settings, _Logging);
            storage.ActiveSeries = () => storageRecorder?.SeriesCount ?? 0;
            _AnalyticsStorage = storage;

            Switchboard.Core.Analytics.AnalyticsGaugeCollector collector = new Switchboard.Core.Analytics.AnalyticsGaugeCollector(_AnalyticsRecorder, _Settings, _StartedUtc);
            collector.Readiness = _Readiness;
            collector.DatabaseBytes = () => storage.DatabaseBytes;
            collector.HttpListeners = () => _Listeners.ToList();
            Switchboard.Core.SharedState.ISharedStateStore sharedState = _SharedState;
            if (sharedState != null) collector.SharedStoreUp = () => sharedState.IsAvailable;
            RequestHistoryCaptureService historyService = _RequestHistoryService;
            TcpSessionCaptureService tcpSessionService = _TcpSessionService;
            ManagementHistoryCaptureService managementHistoryService = _ManagementHistoryService;
            if (historyService != null || tcpSessionService != null || managementHistoryService != null)
            {
                // Rows queued for all three history writers: request history, TCP session history, management history.
                collector.HistoryQueueDepth = () =>
                    (historyService?.Pending ?? 0) + (tcpSessionService?.Pending ?? 0) + (managementHistoryService?.Pending ?? 0);
            }
            Switchboard.Core.SharedState.LearnedAffinityService learned = _GatewayService?.LearnedAffinity;
            if (learned != null) collector.AffinitySessions = () => AffinitySessionsByOrigin(learned.CountSessionsByOrigin(), _Settings.Origins);
            _AnalyticsSampler = new Switchboard.Core.Analytics.AnalyticsGaugeSampler(
                _Settings, _DatabaseDriver, _AnalyticsFlush.InstanceId, collector.Collect, _Logging);
            Switchboard.Core.Analytics.AnalyticsGaugeSampler storageSampler = _AnalyticsSampler;
            storage.MeasureInBackground = () => storageSampler.IsSharedSampler;
            if (_ManagementService != null) _ManagementService.SettingsApplied = OnSettingsApplied;
            StartLoopsInUse();
            if (_AnalyticsQuery != null)
            {
                _AnalyticsQuery.GaugeSamples = _AnalyticsReader.ReadGaugeSamplesAsync;
                _AnalyticsQuery.Sampler = _AnalyticsSampler;
                _AnalyticsQuery.Storage = storage;
            }

            // Every listener is up: readiness answers 200 from now on (unless drained).
            Volatile.Write(ref _Started, 1);
            _Readiness.MarkStarted();
        }

        // Whether the effective stores of shared rate limits and of learned affinity are shared with other instances: a
        // host store's IsShared (7.2.0), otherwise SharedState.Store other than Memory. Read from the options, so it is
        // right before StartAsync too.
        private (bool StoreShared, bool AffinityStoreShared) EffectiveSharedStateSharing()
        {
            bool storeShared = _Options.SharedStateStore != null
                ? IsSharedQuietly(_Options.SharedStateStore)
                : _Settings.SharedState.Store != SharedStateStoreEnum.Memory;
            bool affinityShared = _Options.LearnedAffinityStore != null ? IsSharedQuietly(_Options.LearnedAffinityStore) : storeShared;
            return (storeShared, affinityShared);
        }

        private static bool IsSharedQuietly(Switchboard.Core.SharedState.ISharedStateStore store)
        {
            try
            {
                return store.IsShared;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void CheckPortsNotInUse()
        {
            for (int i = 0; i < _Settings.Listeners.Http.Count; i++)
            {
                HttpListenerSettings l = _Settings.Listeners.Http[i];
                if (l == null) continue;
                CheckPortNotInUse(l.Id, "Listeners.Http[" + i + "]", (l.Ssl.Enable ? "https://" : "http://") + l.Hostname + ":" + l.Port, l.Hostname, l.Port);
            }
            for (int i = 0; i < _Settings.Listeners.Tcp.Count; i++)
            {
                TcpListenerSettings l = _Settings.Listeners.Tcp[i];
                if (l == null) continue;
                CheckPortNotInUse(l.Id, "Listeners.Tcp[" + i + "]", "tcp://" + l.IpAddress + ":" + l.Port, l.IpAddress, l.Port);
            }
            if (_Settings.Management.Enable)
            {
                ManagementSettings m = _Settings.Management;
                CheckPortNotInUse(ListenerValidator.ManagementListenerId, "Management", (m.Ssl.Enable ? "https://" : "http://") + m.Hostname + ":" + m.Port, m.Hostname, m.Port);
            }
        }

        private static void CheckPortNotInUse(string listenerId, string path, string url, string hostname, int port)
        {
            string other = ListenerPortProbe.FindListener(hostname, port);
            if (other == null) return;
            throw new ListenerConfigurationException(
                listenerId,
                "listener '" + listenerId + "' could not start on " + url + ": " + ListenerValidator.CodePortInUse + ": port " + port
                    + " is already in use by another process, which accepts connections on " + other
                    + ". Stop that process or change " + path + ".Port.",
                null);
        }

        private void StartListener(string listenerId, string url, Action start)
        {
            try
            {
                start();
            }
            catch (Exception e) when (e is SocketException
                || e is WebserverConfigurationException
                || e is InvalidOperationException
                || e is IOException
                || e is ArgumentException
                || e is NotSupportedException
                || e is UnauthorizedAccessException
                || e is System.Security.Cryptography.CryptographicException)
            {
                throw new ListenerConfigurationException(
                    listenerId,
                    "listener '" + listenerId + "' could not start on " + url + ": " + e.Message,
                    e);
            }
        }

        private void StartManagementListener()
        {
            WebserverSettings web = _Settings.BuildManagementWebserverSettings();
            _ManagementWebserverSettings = web;

            // Management responses get permissive CORS from the pre-routing hook below, so the web server's stock CORS
            // defaults are not needed; see RemoveRequestHeaderDefaults for the request-only defaults.
            RemoveDefaultCorsHeaders(web);
            RemoveRequestHeaderDefaults(web);
            web.Protocols.StreamRequestBodies = true;

            string serverUrl = (web.Ssl.Enable ? "https://" : "http://") + web.Hostname + ":" + web.Port;
            Webserver server = new Webserver(web, ManagementNotFoundAsync);
            server.Routes.Preflight = _GatewayService.PermissivePreflightRoute;
            server.Routes.PreRouting = ManagementPreRoutingAsync;
            // Each finished management request is recorded in management history, after its response is sent.
            server.Routes.PostRouting = _ManagementService.RecordManagementRequestAsync;

            // Liveness first, so it wins over a management API based at /_sb (the web server keeps the first route
            // added for a path); never authenticated.
            server.Routes.PreAuthentication.Static.Add(HttpMethod.GET, Constants.LivenessPath, LivenessRouteAsync);
            server.Routes.PreAuthentication.Static.Add(HttpMethod.HEAD, Constants.LivenessPath, LivenessRouteAsync);
            server.Routes.PreAuthentication.Static.Add(HttpMethod.GET, Constants.ReadinessPath, _Readiness.RouteAsync);
            server.Routes.PreAuthentication.Static.Add(HttpMethod.HEAD, Constants.ReadinessPath, _Readiness.RouteAsync);

            // The gateway OpenAPI document and Swagger UI are served here only. They keep their configured paths; the
            // management API then serves its own only under its base path, so the two never collide.
            _OpenApiService.InitializeRoutes(server, _GatewayService.PermissivePreflightRoute);
            bool gatewayOpenApi = _Settings.OpenApi != null && _Settings.OpenApi.Enable;
            bool gatewayOwnsDocument = gatewayOpenApi
                && String.Equals(_Settings.OpenApi!.DocumentPath ?? "/openapi.json", "/openapi.json", StringComparison.OrdinalIgnoreCase);
            bool gatewayOwnsSwagger = gatewayOpenApi
                && _Settings.OpenApi!.EnableSwaggerUi
                && String.Equals(_Settings.OpenApi.SwaggerUiPath ?? "/swagger", "/swagger", StringComparison.OrdinalIgnoreCase);
            ConfigurePrometheusRoute();
            _ManagementService.InitializeRoutes(
                server,
                serverUrl,
                _GatewayService.PermissivePreflightRoute,
                registerRootOpenApi: !gatewayOwnsDocument,
                registerRootSwagger: !gatewayOwnsSwagger);

            _ManagementWebserver = server;
            // Connections run on this token so idle keep-alive connections can be closed at shutdown.
            StartListener(ListenerValidator.ManagementListenerId, serverUrl, () => server.Start(_ManagementConnections.Token));
            _Logging.Info(_Header + "management listener started on " + serverUrl);
        }

        private void StartAcmeChallengeListener()
        {
            // A gateway listener (or the management listener) without TLS on the challenge port already answers
            // challenges; a second socket there would fail to bind.
            int challengePort = _Settings.Acme.HttpChallengePort;
            // With DNS-01 (7.4.0) the listener answers no challenges; it is started only for its redirect to HTTPS.
            if (_Settings.Acme.ChallengeType == AcmeChallengeTypeEnum.Dns01 && !_Settings.Acme.RedirectHttpToHttps)
            {
                _Logging.Info(_Header + "ACME uses DNS-01 and RedirectHttpToHttps is off; no HTTP-01 listener started");
                return;
            }
            bool covered = _Listeners.Any(l => !l.Settings.Ssl.Enable && l.Settings.Port == challengePort)
                || (_ManagementWebserverSettings != null && !_ManagementWebserverSettings.Ssl.Enable && _ManagementWebserverSettings.Port == challengePort);
            if (covered)
            {
                _Logging.Info(_Header + "ACME HTTP-01 challenges are answered by the listener on port " + challengePort);
                return;
            }

            GatewayListener tls = _Listeners.FirstOrDefault(l => l.Settings.Ssl.Enable);
            int httpsPort = tls != null ? tls.Settings.Port : (_ManagementWebserverSettings?.Port ?? 443);
            try
            {
                _AcmeListener = new AcmeChallengeListener(
                    _Settings.Acme,
                    _AcmeService.ChallengeProvider,
                    httpsPort,
                    _Logging);
                _Logging.Info(_Header + "ACME HTTP-01 listener started on http://" + _Settings.Acme.HttpChallengeHostname + ":" + _Settings.Acme.HttpChallengePort);
            }
            catch (Exception e)
            {
                if (_Settings.Acme.ChallengeType == AcmeChallengeTypeEnum.Dns01)
                    _Logging.Warn(_Header + "could not start the ACME HTTP listener on port " + _Settings.Acme.HttpChallengePort + " (" + e.Message + "); certificates are validated with DNS-01, but plain HTTP is not redirected to HTTPS");
                else
                    _Logging.Warn(_Header + "could not start the ACME HTTP-01 listener on port " + _Settings.Acme.HttpChallengePort + " (" + e.Message + "); certificates cannot be validated until it can bind");
            }
        }

        // Stop accepting on every listener, then wait for requests and connections in flight, up to the drain timeout.
        private void StopListeners()
        {
            StopListeners(TimeSpan.FromMilliseconds(_Settings?.Shutdown?.DrainTimeoutMs ?? 0));
        }

        private void StopListeners(TimeSpan timeout)
        {
            StopListenersAsync(timeout, CancellationToken.None).GetAwaiter().GetResult();
        }

        // Runs once: later calls (Dispose after StopAsync) return at once.
        private async Task StopListenersAsync(TimeSpan timeout, CancellationToken token)
        {
            if (Interlocked.Exchange(ref _ListenersStopped, 1) == 1) return;

            List<IDrainable> drainables = new List<IDrainable>(_Listeners);
            foreach (IDrainable extra in _Drainables.All)
            {
                if (!drainables.Contains(extra)) drainables.Add(extra);
            }

            foreach (IDrainable drainable in drainables)
            {
                try
                {
                    drainable.StopAccepting();
                }
                catch (Exception e) when (e is InvalidOperationException || e is ObjectDisposedException || e is IOException || e is SocketException)
                {
                    _Logging?.Warn(_Header + drainable.Name + " did not stop accepting cleanly: " + e.Message);
                }
            }

            // Intercepted WebSocket connections are told the server is going away (1001), so their clients reconnect
            // elsewhere instead of holding the drain open; their requests then end and the listeners go idle.
            int closing = _GatewayService?.CloseInterceptedWebSockets(1001, "Server shutting down") ?? 0;
            if (closing > 0) _Logging?.Info(_Header + "closing " + closing + " intercepted WebSocket connection(s) with 1001");

            if (_ManagementWebserver != null)
            {
                try
                {
                    if (_ManagementWebserver.IsListening) _ManagementWebserver.Stop();
                }
                catch (InvalidOperationException)
                {
                }
            }

            if (timeout < TimeSpan.Zero) timeout = TimeSpan.Zero;
            List<Task<bool>> waits = new List<Task<bool>>();
            foreach (IDrainable drainable in drainables) waits.Add(WaitForIdleAsync(drainable, timeout, token));
            bool[] idle = await Task.WhenAll(waits).ConfigureAwait(false);

            // 7.2.0 (SB-7): with Shutdown.CloseWebSocketsAtDrainTimeout, WebSockets still open when the drain timeout ends
            // are closed (intercepted ones with 1001, tunnels on both sides) instead of being dropped when the listeners
            // close; their requests then end, which the listeners get a short grace to observe.
            GatewayService gateway = _GatewayService;
            if (_Settings?.Shutdown?.CloseWebSocketsAtDrainTimeout == true && gateway != null && gateway.WebSocketTunnelsOpen > 0)
            {
                int closed = gateway.CloseAllWebSockets(1001, "Server shutting down");
                if (closed > 0)
                {
                    _Logging?.Info(_Header + "drain timeout ended; closing " + closed + " WebSocket connection(s) with 1001");
                    TimeSpan grace = TimeSpan.FromMilliseconds(ShutdownSettings.WebSocketCloseGraceMs);
                    List<Task<bool>> after = new List<Task<bool>>();
                    foreach (IDrainable drainable in drainables) after.Add(WaitForIdleAsync(drainable, grace, token));
                    idle = await Task.WhenAll(after).ConfigureAwait(false);
                }
            }

            for (int i = 0; i < drainables.Count; i++)
            {
                if (!idle[i])
                    _Logging?.Warn(_Header + drainables[i].Name + " still had " + drainables[i].ActiveCount + " request(s) or connection(s) in flight at shutdown");
            }

            // Completion summaries (E6) of the requests and connections that just finished get their own drain budget.
            if (!await _Completion.DrainAsync(timeout, token).ConfigureAwait(false))
                _Logging?.Warn(_Header + _Completion.Pending + " completion summaries were still queued at shutdown");

            // Gateway listeners close their idle keep-alive connections once idle; the management listener's are closed
            // here, after the drain wait.
            CloseManagementConnections();
        }

        private void CloseManagementConnections()
        {
            try
            {
                if (!_ManagementConnections.IsCancellationRequested) _ManagementConnections.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private static async Task<bool> WaitForIdleAsync(IDrainable drainable, TimeSpan timeout, CancellationToken token)
        {
            try
            {
                return await drainable.WaitForIdleAsync(timeout, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return drainable.ActiveCount == 0;
            }
        }

        private async Task ManagementNotFoundAsync(HttpContextBase ctx)
        {
            ctx.Response.StatusCode = 404;
            ctx.Response.ContentType = Constants.JsonContentType;
            await ctx.Response.Send(_Serializer.SerializeJson(
                new ApiErrorResponse(ApiErrorEnum.NotFound, null, "No management route for " + ctx.Request.Method + " " + ctx.Request.Url.RawWithoutQuery + "; proxied traffic is served on the Listeners.Http ports"),
                false)).ConfigureAwait(false);
        }

        // The Prometheus scrape route (v7.4.0): served by the management service when enabled at start, its path valid, and
        // the reader running. Errors are logged and leave the route off; startup continues.
        private void ConfigurePrometheusRoute()
        {
            PrometheusSettings prometheus = _Settings.Telemetry.Metrics.Prometheus;
            _ManagementService.PrometheusPath = null;
            _ManagementService.PrometheusScrape = null;
            if (!prometheus.Enable) return;

            List<ListenerValidationIssue> issues = PrometheusSettingsValidator.Validate(_Settings.Telemetry, _Settings.Management, _Settings.OpenApi);
            foreach (ListenerValidationIssue issue in issues)
                _Logging.Warn(_Header + "settings: " + issue.Code + ": " + issue.Message);
            if (issues.Exists(i => !i.IsWarning))
            {
                _Logging.Warn(_Header + "the Prometheus scrape endpoint is not served");
                return;
            }

            TelemetryService telemetry = _TelemetryService;
            if (telemetry == null || !telemetry.PrometheusEnabled) return;
            _ManagementService.PrometheusPath = prometheus.Path;
            _ManagementService.PrometheusScrape = () => _TelemetryService?.ScrapePrometheus();
            _Logging.Info(_Header + "Prometheus metrics served at " + prometheus.Path + " on the management listener"
                + (prometheus.RequireAuthentication ? " (bearer token required)" : " (no authentication)"));
        }

        private async Task ManagementPreRoutingAsync(HttpContextBase ctx)
        {
            // ACME HTTP-01 challenges, when this listener has no TLS (D18 applies to every HTTP listener).
            if (_AcmeService != null && _ManagementWebserverSettings != null && !_ManagementWebserverSettings.Ssl.Enable
                && await AcmeChallengeListener.TryAnswerChallengeAsync(ctx, _AcmeService.ChallengeProvider, _Logging).ConfigureAwait(false))
                return;

            // A shutting-down instance closes management keep-alive connections after their next response.
            if (_Readiness.State == InstanceStateEnum.ShuttingDown) ctx.Request.Keepalive = false;

            // The management API reads its bodies itself, so HTTP/2 and HTTP/3 bodies are read in full whatever their size.
            await GatewayService.BufferRequestBodyAsync(ctx, false).ConfigureAwait(false);
            ctx.Response.Headers.Set("Access-Control-Allow-Origin", "*");
            ctx.Response.Headers.Set("Access-Control-Allow-Methods", "OPTIONS, HEAD, GET, PUT, POST, DELETE, PATCH");
            ctx.Response.Headers.Set("Access-Control-Allow-Headers", "*");
            // Management responses carry state that changes.
            if (ctx.Response.Headers.Get("Cache-Control") == null) ctx.Response.Headers.Set("Cache-Control", "no-cache");
        }

        /// <summary>
        /// The liveness URL for a listener: http or https, a loopback address when it listens on every address, the
        /// port, and <see cref="Constants.LivenessPath"/>.
        /// </summary>
        /// <param name="webserver">Web server settings.</param>
        /// <returns>URL.</returns>
        public static string LivenessUrl(WebserverSettings webserver)
        {
            ArgumentNullException.ThrowIfNull(webserver);
            string host = webserver.Hostname;
            if (String.IsNullOrWhiteSpace(host) || host == "*" || host == "+" || host == "0.0.0.0" || host == "::" || host == "[::]")
                host = "127.0.0.1";
            else if (host.Contains(':') && !host.StartsWith("[", StringComparison.Ordinal))
                host = "[" + host + "]";
            return (webserver.Ssl != null && webserver.Ssl.Enable ? "https://" : "http://") + host + ":" + webserver.Port + Constants.LivenessPath;
        }

        /// <summary>
        /// Write <see cref="LivenessUrl"/> to a file, for a container health check that cannot read the settings.
        /// Nothing is written when the path is empty; a failure is logged, never thrown.
        /// </summary>
        /// <param name="path">File path; may be null.</param>
        /// <param name="webserver">Web server settings.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <returns>True when the file was written.</returns>
        public static bool WriteHealthcheckFile(string path, WebserverSettings webserver, LoggingModule logging)
        {
            if (String.IsNullOrWhiteSpace(path) || webserver == null) return false;
            try
            {
                File.WriteAllText(path, LivenessUrl(webserver));
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                logging?.Warn(_Header + "could not write the health check URL to " + path + ": " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// Liveness handler (<c>GET</c> and <c>HEAD</c> on <see cref="Constants.LivenessPath"/>): 200 <c>OK</c>, never
        /// cached. Registered on every HTTP listener and on the management listener.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <returns>Task.</returns>
        public static async Task LivenessRouteAsync(HttpContextBase ctx)
        {
            ArgumentNullException.ThrowIfNull(ctx);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = Constants.TextContentType;
            ctx.Response.Headers.Set("Cache-Control", "no-store");
            if (ctx.Request.Method == HttpMethod.HEAD) await ctx.Response.Send().ConfigureAwait(false);
            else await ctx.Response.Send("OK").ConfigureAwait(false);
        }

        /// <summary>
        /// Remove the web server's built-in CORS default headers when they still have their stock values.
        /// </summary>
        /// <param name="settings">Web server settings; may be null.</param>
        public static void RemoveDefaultCorsHeaders(WebserverSettings settings)
        {
            if (settings?.Headers?.DefaultHeaders == null) return;
            Dictionary<string, string> stock = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "Access-Control-Allow-Origin", "*" },
                { "Access-Control-Allow-Methods", "OPTIONS, HEAD, GET, PUT, POST, DELETE, PATCH" },
                { "Access-Control-Allow-Headers", "*" },
                { "Access-Control-Expose-Headers", "" }
            };

            foreach (KeyValuePair<string, string> kvp in stock)
            {
                if (settings.Headers.DefaultHeaders.TryGetValue(kvp.Key, out string current)
                    && String.Equals((current ?? "").Trim(), kvp.Value, StringComparison.Ordinal))
                {
                    settings.Headers.DefaultHeaders.Remove(kvp.Key);
                }
            }
        }

        /// <summary>
        /// Remove default response headers that a proxy must not add. Watson 8 no longer ships them, but settings files
        /// written with earlier versions list them under <c>Webserver.Headers.DefaultHeaders</c>, and the web server adds
        /// its defaults to every response that lacks them. <c>Accept</c>, <c>Accept-Language</c>, <c>Accept-Charset</c>,
        /// and <c>Host</c> are request headers that mean nothing on a response and leak the container host name; they
        /// are removed whatever their value. The old stock <c>Cache-Control: no-cache</c> would change the cacheability
        /// of every proxied response that has no <c>Cache-Control</c> of its own; it is removed only when it still has
        /// that value, so another one configured on purpose stays. Management API, OpenAPI, and Swagger responses
        /// still get <c>no-cache</c> through the pre-routing hook.
        /// </summary>
        /// <param name="settings">Web server settings; may be null.</param>
        public static void RemoveRequestHeaderDefaults(WebserverSettings settings)
        {
            if (settings?.Headers?.DefaultHeaders == null) return;
            foreach (string name in RequestOnlyDefaultHeaders) settings.Headers.DefaultHeaders.Remove(name);
            if (settings.Headers.DefaultHeaders.TryGetValue("Cache-Control", out string cacheControl)
                && String.Equals(cacheControl?.Trim(), "no-cache", StringComparison.OrdinalIgnoreCase))
                settings.Headers.DefaultHeaders.Remove("Cache-Control");
        }

        /// <summary>
        /// Request headers that earlier web server versions shipped as response defaults; see <see cref="RemoveRequestHeaderDefaults"/>.
        /// </summary>
        public static readonly IReadOnlyList<string> RequestOnlyDefaultHeaders = new[] { "Accept", "Accept-Language", "Accept-Charset", "Host" };

        #endregion
    }
}
