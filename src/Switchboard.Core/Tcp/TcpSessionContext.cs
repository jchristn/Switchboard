#nullable enable

namespace Switchboard.Core.Tcp
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One connection served by a TCP session handler (v7.1, E8): the client's stream and addresses, the listener and
    /// endpoint, the drain signal, a slot for the handler's own state, and the way to reach an origin.
    /// </summary>
    /// <remarks>
    /// Read-only facts are thread-safe. <see cref="State"/> is a plain property. <see cref="DialOriginAsync"/> may be
    /// called again after an origin is lost, and is thread-safe: concurrent calls of one session are serialized, and each
    /// returns its own origin connection.
    /// </remarks>
    public sealed class TcpSessionContext
    {
        #region Public-Members

        /// <summary>
        /// The connection's GUID, the correlation ID of its log lines and its TCP session history record.
        /// </summary>
        public Guid ConnectionId => _Connection.ConnectionGUID;

        /// <summary>
        /// Identifier of the TCP listener the connection arrived on. Never null.
        /// </summary>
        public string ListenerId => _Connection.ListenerId;

        /// <summary>
        /// Identifier of the TCP endpoint that serves the listener. Never null.
        /// </summary>
        public string EndpointId => _Endpoint.Identifier;

        /// <summary>
        /// The endpoint's <c>Handler</c> key the factory was found under, so one factory can serve several keys. Never
        /// null.
        /// </summary>
        public string HandlerKey { get; }

        /// <summary>
        /// The client's stream. On a listener with <c>AcceptProxyProtocol</c> the load balancer's header is already
        /// removed, and bytes read while looking for an optional header come first. Reads and writes count toward the
        /// session's bytes from and to the client, reset the idle clock, and (with <c>CaptureSni</c>) feed the TLS server
        /// name capture (<see cref="Sni"/>). A read returning 0 means the client ended its stream; a reset or error
        /// surfaces as <see cref="IOException"/>. Disposing the stream does not close the connection; return from
        /// <see cref="ITcpSessionHandler.RunAsync"/> to close it. Never null.
        /// </summary>
        public Stream ClientStream { get; }

        /// <summary>
        /// The client's address and port: the source named by the load balancer's PROXY protocol header when the
        /// listener accepted one from a trusted peer, else the socket's peer. Null when it could not be read.
        /// </summary>
        public IPEndPoint? ClientEndPoint => _Connection.ClientEndPoint;

        /// <summary>
        /// The socket's peer (the load balancer when a PROXY header was honored). Null when it could not be read.
        /// </summary>
        public IPEndPoint? PeerEndPoint => _Connection.PeerEndPoint;

        /// <summary>
        /// The address and port the client connected to (the PROXY header's destination when one was honored). Null when
        /// it could not be read.
        /// </summary>
        public IPEndPoint? LocalEndPoint => _Connection.LocalEndPoint;

        /// <summary>
        /// True when a PROXY protocol header was read from the load balancer and removed from the stream.
        /// </summary>
        public bool ProxyProtocolReceived => _Connection.ProxyProtocolReceived;

        /// <summary>
        /// Cancelled when the connection starts draining: its endpoint was deleted or moved, the origin it uses is
        /// draining or left the endpoint, or its listener stopped. The connection is closed at
        /// <see cref="DrainDeadlineUtc"/> unless the handler returns first, so a handler can finish the current exchange
        /// and tell its client to reconnect. Never cancelled for a connection that does not drain. When the origin was
        /// drained with options (7.2.0, <c>OriginDrainOptions</c>) and is undrained before the deadline, the close is
        /// cancelled: <see cref="DrainDeadlineUtc"/> reads null again, but this token stays cancelled.
        /// </summary>
        public CancellationToken DrainToken { get; }

        /// <summary>
        /// When a drain closes the connection (UTC), or null while it is not draining.
        /// </summary>
        public DateTime? DrainDeadlineUtc => _Connection.DrainDeadlineUtc;

        /// <summary>
        /// The handler's own state for this connection (for example the authenticated account). Switchboard never reads,
        /// logs, serializes, or stores it. Default is null.
        /// </summary>
        public object? State { get; set; } = null;

        /// <summary>
        /// The TLS server name the client sent in its ClientHello, once the handler has read it from
        /// <see cref="ClientStream"/> and the listener's <c>CaptureSni</c> is on; null otherwise.
        /// </summary>
        public string? Sni => _Connection.Sni?.HostName;

        /// <summary>
        /// Origins dialed for this session so far, successful and failed attempts across every
        /// <see cref="DialOriginAsync"/> call.
        /// </summary>
        public int ConnectAttempts => _Connection.ConnectAttempts;

        #endregion

        #region Internal-Members

        internal TcpProxyConnection Connection => _Connection;

        internal TcpEndpoint Endpoint => _Endpoint;

        internal TcpEndpoint LiveEndpoint => _Live;

        #endregion

        #region Private-Members

        private readonly TcpProxyService _Service;
        private readonly TcpProxyConnection _Connection;
        private readonly TcpEndpoint _Endpoint;
        private readonly TcpEndpoint _Live;
        private readonly object _Lock = new object();
        private readonly List<TcpOriginConnection> _Open = new List<TcpOriginConnection>();
        private readonly SemaphoreSlim _DialGate = new SemaphoreSlim(1, 1);
        private int _Ended = 0;

        #endregion

        #region Constructors-and-Factories

        internal TcpSessionContext(TcpProxyService service, TcpProxyConnection connection, TcpEndpoint endpoint, TcpEndpoint live, string handlerKey, Stream clientStream, CancellationToken drainToken)
        {
            _Service = service;
            _Connection = connection;
            _Endpoint = endpoint;
            _Live = live;
            HandlerKey = handlerKey;
            ClientStream = clientStream;
            DrainToken = drainToken;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Connect to an origin of the endpoint, chosen the way the byte relay chooses one: the endpoint's load balancing
        /// over origins that are healthy, not ejected, not draining, and under <c>MaxParallelRequests</c> open connections;
        /// each tried within <c>ConnectTimeoutMs</c>, failing over to the next on a refused, silent, or unresolvable
        /// origin, with connect results recorded for passive ejection. The PROXY protocol v2 header carrying the client's
        /// address is sent first when the endpoint's <c>ProxyProtocol</c> is <c>V2</c>. Every attempt counts in
        /// <see cref="ConnectAttempts"/> and the session's history record; the session record names the last origin
        /// connected. Call again after losing an origin to reach another (or the same one, once it is back).
        /// </summary>
        /// <param name="token">Cancels the dial.</param>
        /// <returns>The origin connection. Dispose it when done with it.</returns>
        /// <exception cref="TcpOriginDialException">Thrown when no origin could be connected; <see cref="TcpOriginDialException.Reason"/>
        /// says why.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled or the connection
        /// is closing.</exception>
        /// <exception cref="ObjectDisposedException">Thrown after the session ended.</exception>
        /// <remarks>Calls are serialized: a call made while another is dialing waits for it (honoring
        /// <paramref name="token"/>), then dials its own origin connection. Each call returns a connection of its own.</remarks>
        public Task<TcpOriginConnection> DialOriginAsync(CancellationToken token = default)
        {
            if (Volatile.Read(ref _Ended) == 1) throw new ObjectDisposedException(nameof(TcpSessionContext), "The TCP session has ended.");
            return DialSerializedAsync(token);
        }

        #endregion

        #region Private-Methods

        // One dial at a time: the connection's dial bookkeeping (attempts, last origin, failure reason) is shared.
        private async Task<TcpOriginConnection> DialSerializedAsync(CancellationToken token)
        {
            await _DialGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _Ended) == 1) throw new ObjectDisposedException(nameof(TcpSessionContext), "The TCP session has ended.");
                return await _Service.DialForHandlerAsync(this, token).ConfigureAwait(false);
            }
            finally
            {
                _DialGate.Release();
            }
        }

        #endregion

        #region Internal-Methods

        // Track an origin connection; false when the session already ended (the caller closes it).
        internal bool Opened(TcpOriginConnection origin)
        {
            lock (_Lock)
            {
                if (Volatile.Read(ref _Ended) == 1) return false;
                _Open.Add(origin);
                _Connection.HandlerOrigin = origin.Origin;
                return true;
            }
        }

        internal void Released(TcpOriginConnection origin)
        {
            lock (_Lock)
            {
                _Open.Remove(origin);
                _Connection.HandlerOrigin = _Open.Count > 0 ? _Open[_Open.Count - 1].Origin : null;
            }
        }

        // Close every origin connection the handler left open; no dial is accepted afterwards.
        internal void End(bool reset)
        {
            List<TcpOriginConnection> open;
            lock (_Lock)
            {
                Volatile.Write(ref _Ended, 1);
                open = new List<TcpOriginConnection>(_Open);
            }
            foreach (TcpOriginConnection origin in open) origin.Close(reset);
        }

        // Reset every open origin connection without ending the session (a forced close of a handler that did not return).
        internal void AbortOrigins()
        {
            List<TcpOriginConnection> open;
            lock (_Lock)
            {
                open = new List<TcpOriginConnection>(_Open);
            }
            foreach (TcpOriginConnection origin in open) TcpProxyConnection.CloseSocket(((TcpSocketStream)origin.Stream).Socket, true);
        }

        #endregion
    }
}
