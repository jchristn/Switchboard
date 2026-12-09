#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// One socket for one <c>Listeners.Tcp</c> entry: binds with the configured backlog, accepts connections, applies
    /// keepalive and <c>NoDelay</c>, enforces <c>MaxConnections</c> (a connection over the limit is closed at once and
    /// counted as <c>rejected_limit</c>), and hands the rest to <see cref="TcpProxyService"/> with the settings it was
    /// started with, so a saved change to the listener (for example its <c>AcceptProxyProtocol</c>) waits for a restart. Registered in
    /// <c>SwitchboardDaemon.Drainables</c> as an <see cref="IListenerHost"/>, so graceful shutdown stops and waits for it
    /// and the listener API reports it. Start, stop, and dispose are thread-safe.
    /// </summary>
    public sealed class TcpListenerHost : IListenerHost, IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Listener identifier.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// The listener's settings. Never null.
        /// </summary>
        public TcpListenerSettings Settings { get; }

        /// <summary>
        /// The bound address and port, or null before <see cref="Start"/>.
        /// </summary>
        public IPEndPoint? LocalEndPoint { get; private set; }

        /// <summary>
        /// Display form of the bind address (<c>tcp://address:port</c>).
        /// </summary>
        public string Url => "tcp://" + Settings.IpAddress + ":" + Settings.Port;

        /// <summary>
        /// Whether the listener is accepting connections.
        /// </summary>
        public bool IsListening => Volatile.Read(ref _Listening) == 1;

        /// <summary>
        /// Connections open on this listener (accepted and not yet closed). Thread-safe.
        /// </summary>
        public int OpenConnections => Volatile.Read(ref _Open);

        /// <summary>
        /// Connections closed at accept because the listener was at <c>MaxConnections</c>. Thread-safe.
        /// </summary>
        public long RejectedConnections => Interlocked.Read(ref _Rejected);

        /// <summary>
        /// Display name for shutdown logs (<c>TCP listener 'id'</c>).
        /// </summary>
        public string Name => "TCP listener '" + Id + "'";

        /// <summary>
        /// Listener identifier (same as <see cref="Id"/>).
        /// </summary>
        public string ListenerId => Id;

        /// <summary>
        /// True while the socket is bound and accepting.
        /// </summary>
        public bool IsBound => IsListening;

        /// <summary>
        /// TCP endpoints that serve this listener now: 1 or 0 (a TCP listener has at most one TCP endpoint).
        /// </summary>
        public int EndpointCount => _Proxy.FindEndpoint(Id) != null ? 1 : 0;

        /// <summary>
        /// Open connections (same as <see cref="OpenConnections"/>).
        /// </summary>
        public int ActiveCount => OpenConnections;

        #endregion

        #region Private-Members

        private readonly string _Header;
        private readonly TcpProxyService _Proxy;
        private readonly LoggingModule? _Logging;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private Socket? _Socket = null;
        private Task? _AcceptTask = null;
        private int _Open = 0;
        private long _Rejected = 0;
        private int _Listening = 0;
        private int _Disposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Nothing is bound until <see cref="Start"/>.
        /// </summary>
        /// <param name="settings">Listener settings. Cannot be null; its <c>Id</c> cannot be empty.</param>
        /// <param name="proxy">Proxy service that relays accepted connections. Cannot be null.</param>
        /// <param name="logging">Logging; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> or <paramref name="proxy"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the listener has no <c>Id</c>.</exception>
        public TcpListenerHost(TcpListenerSettings settings, TcpProxyService proxy, LoggingModule? logging)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Proxy = proxy ?? throw new ArgumentNullException(nameof(proxy));
            if (String.IsNullOrEmpty(settings.Id)) throw new ArgumentException("A TCP listener needs an Id.", nameof(settings));
            Id = settings.Id;
            _Logging = logging;
            _Header = "[TcpListenerHost " + Id + "] ";
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Bind, listen with the configured backlog, and start accepting.
        /// </summary>
        /// <exception cref="ArgumentException">Thrown when <c>IpAddress</c> is not an IP address.</exception>
        /// <exception cref="SocketException">Thrown when the address cannot be bound (for example, in use).</exception>
        /// <exception cref="ObjectDisposedException">Thrown after disposal.</exception>
        /// <exception cref="InvalidOperationException">Thrown when already started.</exception>
        public void Start()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _Disposed) == 1, this);
            if (_Socket != null) throw new InvalidOperationException("Listener '" + Id + "' is already started.");

            IPAddress address = ParseAddress(Settings.IpAddress);
            Socket socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.Bind(new IPEndPoint(address, Settings.Port));
                socket.Listen(Settings.Backlog);
            }
            catch (Exception)
            {
                socket.Dispose();
                throw;
            }

            _Socket = socket;
            LocalEndPoint = socket.LocalEndPoint as IPEndPoint;
            Volatile.Write(ref _Listening, 1);
            _AcceptTask = Task.Run(() => AcceptLoopAsync(socket, _Cts.Token));
            _Logging?.Info(_Header + "listening on " + Url + " (backlog " + Settings.Backlog
                + ", max connections " + (Settings.MaxConnections == 0 ? "unlimited" : Settings.MaxConnections.ToString())
                + (Settings.AcceptProxyProtocol != TcpAcceptProxyProtocolEnum.None
                    ? ", accepts PROXY protocol " + Settings.AcceptProxyProtocol + " from " + Settings.TrustedProxies.Count + " trusted proxy entries"
                    : "") + ")");
        }

        /// <summary>
        /// Stop accepting new connections and start draining the open ones: each closes when it ends by itself, or at
        /// its endpoint's <c>DrainTimeoutMs</c> capped at <c>Shutdown.DrainTimeoutMs</c>. Thread-safe and idempotent.
        /// </summary>
        public void StopAccepting()
        {
            if (Interlocked.Exchange(ref _Listening, 0) == 0) return;
            _Proxy.DrainListener(Id);
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _Socket?.Close(); } catch (SocketException) { } catch (ObjectDisposedException) { }
            try { _AcceptTask?.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
            _Logging?.Info(_Header + "stopped accepting");
        }

        /// <summary>
        /// Wait until no connection is open on this listener, or the timeout passes. Thread-safe.
        /// </summary>
        /// <param name="timeout">Longest wait; negative is treated as zero.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when every connection closed in time.</returns>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public async Task<bool> WaitForIdleAsync(TimeSpan timeout, CancellationToken token = default)
        {
            DateTime deadline = DateTime.UtcNow + (timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout);
            while (OpenConnections > 0)
            {
                if (DateTime.UtcNow >= deadline) return false;
                await Task.Delay(25, token).ConfigureAwait(false);
            }
            return true;
        }

        /// <summary>
        /// Stop accepting and release the socket. Thread-safe and idempotent.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;
            StopAccepting();
            _Socket?.Dispose();
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private static IPAddress ParseAddress(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || value == "*" || value == "0.0.0.0") return IPAddress.Any;
            if (value == "::") return IPAddress.IPv6Any;
            if (IPAddress.TryParse(IpAddressMatcher.StripZoneAndBrackets(value), out IPAddress? parsed)) return parsed;
            throw new ArgumentException("IpAddress '" + value + "' is not an IPv4 or IPv6 address.");
        }

        private async Task AcceptLoopAsync(Socket listener, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = await listener.AcceptAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException e)
                {
                    if (token.IsCancellationRequested) break;
                    // Transient accept failures (for example, a client that reset before it was accepted) do not stop
                    // the listener.
                    _Logging?.Debug(_Header + "accept failed: " + e.SocketErrorCode);
                    continue;
                }

                int open = Interlocked.Increment(ref _Open);
                if (Settings.MaxConnections > 0 && open > Settings.MaxConnections)
                {
                    Interlocked.Decrement(ref _Open);
                    Interlocked.Increment(ref _Rejected);
                    _Proxy.RecordRejectedLimit(Id, client);
                    TcpProxyConnection.CloseSocket(client, true);
                    TcpTelemetry.RecordConnection(Id, _Proxy.EndpointIdentifierFor(Id), null, TcpTelemetry.Outcome.RejectedLimit);
                    continue;
                }

                ApplySocketOptions(client);
                _Proxy.Accept(Id, client, Release, Settings);
            }
        }

        private void Release()
        {
            Interlocked.Decrement(ref _Open);
        }

        private void ApplySocketOptions(Socket client)
        {
            try
            {
                client.NoDelay = Settings.NoDelay;
                client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, Settings.KeepAlive);
                if (Settings.KeepAlive)
                {
                    client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, Settings.KeepAliveTimeSeconds);
                    client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, Settings.KeepAliveIntervalSeconds);
                    client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, Settings.KeepAliveRetryCount);
                }
            }
            catch (SocketException e)
            {
                // Options the platform does not support leave the defaults in place.
                _Logging?.Debug(_Header + "socket options not fully applied: " + e.SocketErrorCode);
            }
            catch (PlatformNotSupportedException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        #endregion
    }
}
