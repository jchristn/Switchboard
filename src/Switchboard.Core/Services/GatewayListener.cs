#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Acme;
    using Switchboard.Core.Settings;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// One HTTP listener's web server for gateway traffic. Every listener runs the same gateway pipeline; requests carry
    /// the listener's identifier (<c>RequestFacts.ListenerId</c>), so only endpoints that serve the listener match. Each
    /// listener also answers liveness (<c>/_sb/health</c>), readiness (<c>/_sb/ready</c>), and, when ACME is enabled and
    /// the listener has no TLS, HTTP-01 challenges before routing. Management routes are never served here.
    /// Keep-alive connections (<c>IO.EnableKeepAlive</c>) are closed after their next response once the instance is
    /// drained or shutting down, or the listener stopped accepting; idle ones are closed when the listener is idle after
    /// <see cref="StopAccepting"/> (see <see cref="WaitForIdleAsync"/>) and on <see cref="Dispose"/>.
    /// </summary>
    /// <remarks>Thread safe: requests are handled concurrently; <see cref="Start"/>, <see cref="StopAccepting"/>, and
    /// <see cref="Dispose"/> are meant to be called by one owner.</remarks>
    public sealed class GatewayListener : IDrainable, IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The listener's settings. Never null.
        /// </summary>
        public HttpListenerSettings Settings
        {
            get => _Settings;
        }

        /// <summary>
        /// The listener's identifier (<c>Listeners.Http[].Id</c>).
        /// </summary>
        public string? Id
        {
            get => _Settings.Id;
        }

        /// <summary>
        /// The web server; null until <see cref="Start"/> runs.
        /// </summary>
        public Webserver? Webserver
        {
            get => _Webserver;
        }

        /// <summary>
        /// Gateway requests (proxied or answered by the gateway pipeline) being handled right now.
        /// </summary>
        public int InFlightRequests
        {
            get => Volatile.Read(ref _InFlight);
        }

        /// <summary>
        /// Same as <see cref="InFlightRequests"/>.
        /// </summary>
        public int ActiveCount
        {
            get => InFlightRequests;
        }

        /// <summary>
        /// A short name for logs: <c>listener '{Id}'</c>.
        /// </summary>
        public string Name
        {
            get => "listener '" + Id + "'";
        }

        /// <summary>
        /// True while the web server is listening: after <see cref="Start"/> and before <see cref="StopAccepting"/>.
        /// </summary>
        public bool IsBound
        {
            get
            {
                Webserver? server = _Webserver;
                if (!_Accepting || server == null) return false;
                try
                {
                    return server.IsListening;
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// The listener's base URL, for example <c>http://127.0.0.1:8000</c> (a wildcard address is shown as given).
        /// </summary>
        public string Url
        {
            get => (_Settings.Ssl.Enable ? "https://" : "http://") + _Settings.Hostname + ":" + _Settings.Port;
        }

        #endregion

        #region Private-Members

        private const string _Header = "[GatewayListener] ";
        private readonly HttpListenerSettings _Settings;
        private readonly GatewayService _Gateway;
        private readonly HttpChallengeProvider? _Challenges;
        private readonly InstanceReadiness? _Readiness;
        private readonly LoggingModule? _Logging;
        private Webserver? _Webserver = null;
        private readonly CancellationTokenSource _Connections = new CancellationTokenSource();
        private readonly ConcurrentDictionary<HttpContextBase, byte> _Active = new ConcurrentDictionary<HttpContextBase, byte>();
        private int _InFlight = 0;
        private bool _Accepting = false;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Nothing is bound until <see cref="Start"/> runs.
        /// </summary>
        /// <param name="settings">Listener settings.</param>
        /// <param name="gateway">Gateway pipeline.</param>
        /// <param name="challenges">ACME HTTP-01 challenge provider, answered on this listener when it has no TLS; null
        /// when ACME is disabled.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> or <paramref name="gateway"/> is null.</exception>
        public GatewayListener(HttpListenerSettings settings, GatewayService gateway, HttpChallengeProvider? challenges, LoggingModule? logging)
            : this(settings, gateway, challenges, null, logging)
        {
        }

        /// <summary>
        /// Instantiate. Nothing is bound until <see cref="Start"/> runs.
        /// </summary>
        /// <param name="settings">Listener settings.</param>
        /// <param name="gateway">Gateway pipeline.</param>
        /// <param name="challenges">ACME HTTP-01 challenge provider, answered on this listener when it has no TLS; null
        /// when ACME is disabled.</param>
        /// <param name="readiness">Instance readiness, answered on the readiness path; null answers readiness with 200
        /// whenever the listener runs.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> or <paramref name="gateway"/> is null.</exception>
        public GatewayListener(HttpListenerSettings settings, GatewayService gateway, HttpChallengeProvider? challenges, InstanceReadiness? readiness, LoggingModule? logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
            _Challenges = challenges;
            _Readiness = readiness;
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the web server, register the gateway handlers, and bind the socket.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown after disposal.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the listener was already started.</exception>
        /// <exception cref="System.Net.Sockets.SocketException">Thrown when the socket cannot be bound.</exception>
        public void Start()
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            if (_Webserver != null) throw new InvalidOperationException("Listener '" + Id + "' is already started.");

            // CORS for gateway traffic is governed by CORS policies, so drop the web server's built-in permissive CORS
            // defaults. Values that differ from those defaults were set deliberately and are kept.
            SwitchboardDaemon.RemoveDefaultCorsHeaders(_Settings);
            SwitchboardDaemon.RemoveRequestHeaderDefaults(_Settings);

            // HTTP/2 and HTTP/3 requests are dispatched as soon as their headers arrive, so gRPC client and
            // bidirectional streaming can be relayed. Every other body is buffered by the pre-routing hook.
            _Settings.Protocols.StreamRequestBodies = true;

            Webserver server = new Webserver(_Settings, DefaultRouteAsync);
            server.Routes.Preflight = OptionsRouteAsync;
            server.Routes.PreRouting = PreRoutingAsync;
            server.Routes.AuthenticateRequest = _Gateway.AuthenticateRequest;
            server.Events.ConnectionReceived += OnConnectionReceived;

            // Liveness wins over the gateway's routes (the web server keeps the first route added for a path).
            server.Routes.PreAuthentication.Static.Add(HttpMethod.GET, Constants.LivenessPath, SwitchboardDaemon.LivenessRouteAsync);
            server.Routes.PreAuthentication.Static.Add(HttpMethod.HEAD, Constants.LivenessPath, SwitchboardDaemon.LivenessRouteAsync);
            server.Routes.PreAuthentication.Static.Add(HttpMethod.GET, Constants.ReadinessPath, ReadinessRouteAsync);
            server.Routes.PreAuthentication.Static.Add(HttpMethod.HEAD, Constants.ReadinessPath, ReadinessRouteAsync);
            _Gateway.InitializeRoutes(server, _Settings);

            // The web server's connections run on this token, so idle keep-alive connections can be closed once the listener
            // stopped accepting and is idle (stopping the web server alone leaves them open until their idle timeout).
            _Webserver = server;
            server.Start(_Connections.Token);
            _Accepting = true;
            _Logging?.Info(_Header + "listener '" + Id + "' started on " + Url);
        }

        /// <summary>
        /// Stop accepting new connections. Requests in flight keep running, and keep-alive connections are closed after
        /// their next response; see <see cref="WaitForIdleAsync"/>.
        /// </summary>
        public void StopAccepting()
        {
            if (!_Accepting || _Webserver == null) return;
            _Accepting = false;

            // Requests in flight answer with Connection: close, since their connections end after this response.
            foreach (HttpContextBase active in _Active.Keys) active.Request.Keepalive = false;

            StopWebserver(_Webserver);
        }

        /// <summary>
        /// Stop a web server, whatever its state. Its accept loop ends when the socket closes and then disposes and clears the
        /// token source that <c>Stop</c> is about to cancel, so <c>Stop</c> can find it disposed or null (7.4.1). The socket is
        /// closed by then, so nothing is left to stop.
        /// </summary>
        /// <param name="server">Web server. Cannot be null.</param>
        internal static void StopWebserver(Webserver server)
        {
            try
            {
                server.Stop();
            }
            catch (Exception e) when (e is InvalidOperationException || (e is NullReferenceException && !server.IsListening))
            {
            }
        }

        /// <summary>
        /// Wait until no gateway request is in flight, or until the timeout passes. When the listener has stopped
        /// accepting (<see cref="StopAccepting"/>) and becomes idle, its remaining connections (idle keep-alive
        /// connections) are closed, so they cannot hold up shutdown.
        /// </summary>
        /// <param name="timeout">Longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the listener became idle; false on timeout.</returns>
        public async Task<bool> WaitForIdleAsync(TimeSpan timeout, CancellationToken token = default)
        {
            DateTime deadline = DateTime.UtcNow.Add(timeout);
            while (InFlightRequests > 0)
            {
                if (DateTime.UtcNow >= deadline) return false;
                token.ThrowIfCancellationRequested();
                await Task.Delay(50, token).ConfigureAwait(false);
            }
            if (!_Accepting) CloseConnections();
            return true;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            StopAccepting();
            CloseConnections();
            _Webserver?.Dispose();
            _Webserver = null;
            _Connections.Dispose();
        }

        #endregion

        #region Private-Methods

        // Analytics gauge ConnectionsOpened (listener, protocol). The web server raises no event when a connection closes,
        // so ConnectionsOpen, ConnectionsPeak, and ConnectionsClosed are exact for TCP listeners only.
        private void OnConnectionReceived(object? sender, ConnectionEventArgs e)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder? recorder = _Gateway.Analytics;
            if (recorder == null || e == null) return;
            string protocol = e.Protocol switch
            {
                HttpProtocol.Http2 => nameof(Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.Http2),
                HttpProtocol.Http3 => nameof(Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.Http3),
                _ => nameof(Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.Http11)
            };
            recorder.Connections.Cell(_Settings.Id, protocol).CountOpened();
        }

        private void CloseConnections()
        {
            if (_Webserver == null) return;
            try
            {
                if (!_Connections.IsCancellationRequested) _Connections.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        // A drained or stopping instance answers with Connection: close, so clients holding keep-alive connections
        // reconnect (to another instance) instead of sending more requests here.
        private void CloseAfterResponseWhenDraining(HttpContextBase ctx)
        {
            if (!ctx.Request.Keepalive) return;
            bool draining = !_Accepting
                || (_Readiness != null && (_Readiness.State == InstanceStateEnum.Drained || _Readiness.State == InstanceStateEnum.ShuttingDown));
            if (draining) ctx.Request.Keepalive = false;
        }

        private Task ReadinessRouteAsync(HttpContextBase ctx)
        {
            if (_Readiness != null) return _Readiness.RouteAsync(ctx);
            return SwitchboardDaemon.LivenessRouteAsync(ctx);
        }

        private async Task DefaultRouteAsync(HttpContextBase ctx)
        {
            Interlocked.Increment(ref _InFlight);
            _Active.TryAdd(ctx, 0);
            CloseAfterResponseWhenDraining(ctx);
            try
            {
                await _Gateway.DefaultRoute(ctx, _Settings).ConfigureAwait(false);
            }
            finally
            {
                _Active.TryRemove(ctx, out _);
                Interlocked.Decrement(ref _InFlight);
            }
        }

        private async Task OptionsRouteAsync(HttpContextBase ctx)
        {
            Interlocked.Increment(ref _InFlight);
            _Active.TryAdd(ctx, 0);
            CloseAfterResponseWhenDraining(ctx);
            try
            {
                await _Gateway.OptionsRoute(ctx, _Settings).ConfigureAwait(false);
            }
            finally
            {
                _Active.TryRemove(ctx, out _);
                Interlocked.Decrement(ref _InFlight);
            }
        }

        private async Task PreRoutingAsync(HttpContextBase ctx)
        {
            CloseAfterResponseWhenDraining(ctx);

            // ACME HTTP-01 challenges are answered before routing on every listener without TLS, so a certificate can be
            // validated through whichever port the CA reaches.
            if (_Challenges != null && !_Settings.Ssl.Enable
                && await AcmeChallengeListener.TryAnswerChallengeAsync(ctx, _Challenges, _Logging).ConfigureAwait(false))
                return;

            // Gateway routes stream large bodies; every other HTTP/2 and HTTP/3 body is read in full here.
            await GatewayService.BufferRequestBodyAsync(ctx, true).ConfigureAwait(false);
        }

        #endregion
    }
}
