namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using Switchboard.Core.Models;

    /// <summary>
    /// WebSockets and origin drain (7.2.0, plan item SB-7): every upgraded WebSocket (byte-relayed tunnel or intercepted
    /// connection) is tracked with the origin it is relayed to, so a drain started with
    /// <see cref="OriginDrainOptions.CloseWebSockets"/> closes the WebSockets on the drained origin, its DNS instances, and
    /// its <c>HealthFrom</c> followers at the drain's deadline, and a shutdown with
    /// <c>Shutdown.CloseWebSocketsAtDrainTimeout</c> closes the ones still open when the drain timeout ends.
    /// </summary>
    public partial class GatewayService
    {
        #region Public-Members

        /// <summary>
        /// How often open WebSockets are checked against origin drain deadlines, in milliseconds.
        /// </summary>
        public const int WebSocketDrainSweepIntervalMs = 200;

        /// <summary>
        /// The close reason sent with the close frame of an intercepted connection closed by an origin drain.
        /// </summary>
        public const string OriginDrainCloseReason = "Origin draining";

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, OpenWebSocket> _OpenWebSockets = new ConcurrentDictionary<string, OpenWebSocket>(StringComparer.Ordinal);
        private Timer _WebSocketDrainTimer = null;
        private readonly object _WebSocketDrainTimerLock = new object();
        private int _WebSocketDrainSweeping = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Close every open WebSocket: intercepted connections are sent a close frame with this code and reason (without
        /// waiting for the handshakes), byte-relayed tunnels are closed on both sides. Used by shutdown when
        /// <c>Shutdown.CloseWebSocketsAtDrainTimeout</c> is set. Thread-safe.
        /// </summary>
        /// <param name="code">Close code for intercepted connections: 1000 to 1003, 1007 to 1011, or 3000 to 4999.</param>
        /// <param name="reason">Close reason, at most 123 UTF-8 bytes; may be null.</param>
        /// <returns>The number of WebSockets told to close.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the code or reason is not valid.</exception>
        public int CloseAllWebSockets(int code, string reason)
        {
            WebSocketVerdict.CheckClose(code, reason);
            int count = 0;
            foreach (OpenWebSocket ws in _OpenWebSockets.Values)
            {
                if (Close(ws, code, reason, true)) count++;
            }
            return count;
        }

        #endregion

        #region Private-Methods

        // Track a WebSocket the origin upgraded (101). Counted on the origin until UntrackWebSocket.
        private OpenWebSocket TrackWebSocket(string connectionId, OriginServer origin, ApiEndpoint endpoint, CancellationTokenSource tunnelCts, bool intercepted)
        {
            OpenWebSocket ws = new OpenWebSocket(connectionId, origin, endpoint.Affinity.DrainTimeoutMs, tunnelCts, intercepted);
            origin.WebSocketOpened();
            _OpenWebSockets[connectionId] = ws;
            EnsureWebSocketDrainTimer();
            return ws;
        }

        private void UntrackWebSocket(OpenWebSocket ws)
        {
            if (ws == null) return;
            if (_OpenWebSockets.TryRemove(new System.Collections.Generic.KeyValuePair<string, OpenWebSocket>(ws.ConnectionId, ws))) ws.Origin.WebSocketClosed();
        }

        private void EnsureWebSocketDrainTimer()
        {
            if (Volatile.Read(ref _WebSocketDrainTimer) != null) return;
            lock (_WebSocketDrainTimerLock)
            {
                if (_WebSocketDrainTimer != null || _IsDisposed) return;
                _WebSocketDrainTimer = new Timer(_ => SweepWebSockets(), null, WebSocketDrainSweepIntervalMs, WebSocketDrainSweepIntervalMs);
            }
        }

        private void StopWebSocketDrainTimer()
        {
            lock (_WebSocketDrainTimerLock)
            {
                _WebSocketDrainTimer?.Dispose();
                _WebSocketDrainTimer = null;
            }
        }

        // Close the WebSockets whose origin is draining with CloseWebSockets once the drain's deadline has passed: the
        // drain's DeadlineMs, or the endpoint's Affinity.DrainTimeoutMs when it gave none. The drain is read again on every
        // pass, so an undrain before the deadline cancels the close.
        private void SweepWebSockets()
        {
            if (_OpenWebSockets.IsEmpty) return;
            if (Interlocked.Exchange(ref _WebSocketDrainSweeping, 1) == 1) return;
            try
            {
                DateTime now = DateTime.UtcNow;
                foreach (OpenWebSocket ws in _OpenWebSockets.Values)
                {
                    if (ws.Closing) continue;
                    OriginServer source = ws.Origin.DrainSource;
                    if (source == null) continue;
                    OriginDrainOptions options = source.DrainOptions;
                    if (options == null || !options.CloseWebSockets) continue;
                    DateTime? started = source.DrainStartedUtc;
                    if (!started.HasValue) continue;
                    int deadlineMs = options.DeadlineMs ?? ws.AffinityDrainTimeoutMs;
                    if (now < started.Value.AddMilliseconds(deadlineMs)) continue;
                    if (Close(ws, options.WebSocketCloseCode, OriginDrainCloseReason, false))
                        _Logging?.Debug(_Header + "closing WebSocket " + ws.ConnectionId + " to origin " + ws.Origin.Identifier + ": origin " + source.Identifier + " is draining and its deadline passed");
                }
            }
            catch (Exception e)
            {
                _Logging?.Warn(_Header + "WebSocket drain sweep failed: " + e.Message);
            }
            finally
            {
                Volatile.Write(ref _WebSocketDrainSweeping, 0);
            }
        }

        // An intercepted connection gets a close frame with the code; a tunnel's pumps are cancelled, which closes both
        // sockets. An intercepted connection whose relay is not listed yet (the 101 was just relayed) is tried again on
        // the next pass unless force is set.
        private bool Close(OpenWebSocket ws, int code, string reason, bool force)
        {
            if (ws.Intercepted)
            {
                if (_InterceptedWebSockets.TryGetValue(ws.ConnectionId, out WebSocketMessageRelay relay))
                {
                    if (!ws.MarkClosing()) return false;
                    if (relay.IsOpen) relay.BeginClose(code, reason);
                    return true;
                }
                if (!force) return false;
            }

            if (!ws.MarkClosing()) return false;
            try
            {
                ws.TunnelCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (AggregateException)
            {
            }
            return true;
        }

        #endregion

        #region Private-Classes

        private sealed class OpenWebSocket
        {
            internal OpenWebSocket(string connectionId, OriginServer origin, int affinityDrainTimeoutMs, CancellationTokenSource tunnelCts, bool intercepted)
            {
                ConnectionId = connectionId;
                Origin = origin;
                AffinityDrainTimeoutMs = affinityDrainTimeoutMs;
                TunnelCts = tunnelCts;
                Intercepted = intercepted;
            }

            internal string ConnectionId { get; }

            internal OriginServer Origin { get; }

            internal int AffinityDrainTimeoutMs { get; }

            internal CancellationTokenSource TunnelCts { get; }

            internal bool Intercepted { get; }

            internal bool Closing => Volatile.Read(ref _Closing) == 1;

            private int _Closing = 0;

            internal bool MarkClosing()
            {
                return Interlocked.Exchange(ref _Closing, 1) == 0;
            }
        }

        #endregion
    }
}
