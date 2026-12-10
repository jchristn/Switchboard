namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using WatsonWebserver.Core;

    /// <summary>
    /// WebSocket message interception (<c>Hooks.WebSocketInterceptor</c>, plan item E7): resolving the endpoint's
    /// interceptor factory before the upgrade (503 when none is registered, D2), handing the upgraded connection to a
    /// <see cref="WebSocketMessageRelay"/>, and tracking the open intercepted connections for the daemon's listing and
    /// for shutdown.
    /// </summary>
    public partial class GatewayService
    {
        #region Public-Members

        /// <summary>
        /// Intercepted WebSocket connections open now (on endpoints with a <c>Hooks.WebSocketInterceptor</c>), all
        /// listeners. They are also counted in <see cref="WebSocketTunnelsOpen"/>. Thread-safe.
        /// </summary>
        public int InterceptedWebSocketsOpen
        {
            get => _InterceptedWebSockets.Count;
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, WebSocketMessageRelay> _InterceptedWebSockets = new ConcurrentDictionary<string, WebSocketMessageRelay>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// The open intercepted WebSocket connections, oldest first. Thread-safe; the list is a snapshot.
        /// </summary>
        /// <param name="endpointIdentifier">Only this endpoint's connections; null lists every endpoint's.</param>
        /// <returns>Handles. Never null.</returns>
        public List<IWebSocketConnectionHandle> GetWebSocketConnections(string endpointIdentifier = null)
        {
            return _InterceptedWebSockets.Values
                .Where(c => c.IsOpen && (endpointIdentifier == null || String.Equals(c.EndpointId, endpointIdentifier, StringComparison.Ordinal)))
                .OrderBy(c => c.OpenedUtc)
                .ThenBy(c => c.ConnectionId, StringComparer.Ordinal)
                .Cast<IWebSocketConnectionHandle>()
                .ToList();
        }

        /// <summary>
        /// Start closing every open intercepted WebSocket connection with this code and reason, without waiting for the
        /// close handshakes (shutdown uses 1001). Byte-relayed tunnels are not affected. Thread-safe.
        /// </summary>
        /// <param name="code">Close code: 1000 to 1003, 1007 to 1011, or 3000 to 4999.</param>
        /// <param name="reason">Close reason, at most 123 UTF-8 bytes; may be null.</param>
        /// <returns>The number of connections told to close.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the code or reason is not valid.</exception>
        public int CloseInterceptedWebSockets(int code, string reason)
        {
            WebSocketVerdict.CheckClose(code, reason);
            int count = 0;
            foreach (WebSocketMessageRelay relay in _InterceptedWebSockets.Values)
            {
                if (!relay.IsOpen) continue;
                relay.BeginClose(code, reason);
                count++;
            }
            return count;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// The interceptor factory registered for the endpoint's key, read once from the current callbacks. When none is
        /// registered the upgrade is answered with 503 before anything reaches the origin (D2) and null is returned.
        /// </summary>
        private async Task<IWebSocketInterceptorFactory> ResolveWebSocketInterceptorAsync(
            HttpContextBase ctx,
            RequestFacts facts,
            ApiEndpoint endpoint,
            string key,
            RequestCaptureContext captureContext)
        {
            SwitchboardCallbacks callbacks = _Callbacks;
            IWebSocketInterceptorFactory factory = null;
            if (callbacks != null && callbacks.WebSocketInterceptors.TryGetValue(key, out IWebSocketInterceptorFactory found)) factory = found;
            if (factory != null) return factory;

            _Logging.Warn(_Header + "endpoint " + endpoint.Identifier + " names WebSocket interceptor '" + key + "' but no factory is registered under that key; answering 503 for request " + facts.RequestId);
            HookTelemetry.End(null, HookTelemetry.HookName.WebSocket, HookTelemetry.Outcome.NotRegistered, -1, HookTelemetry.Reason.NotRegistered);
            SwitchboardTelemetry.RecordWebSocketConnection(endpoint.Identifier, "none", TelemetryLabels.WebSocketResult.Error);
            await SendErrorAsync(ctx, facts, endpoint, ApiErrorEnum.ServiceUnavailable, "The WebSocket handler for this endpoint is not available", captureContext, captureMessage: "WebSocket interceptor not registered", policy: TelemetryLabels.Policy.HookNotRegistered).ConfigureAwait(false);
            return null;
        }

        /// <summary>
        /// Build the message relay the tunnel hands an upgraded connection to. The interceptor sees the decision hook's
        /// <c>State</c> and the request's identity; the connection is listed while it is open.
        /// </summary>
        private Func<Stream, Stream, byte[], string, TunnelResult, CancellationToken, Task> BuildWebSocketMessageRelay(
            HttpContextBase ctx,
            RequestFacts facts,
            ApiEndpoint endpoint,
            string key,
            IWebSocketInterceptorFactory factory,
            OriginServer origin,
            Guid requestGuid,
            Action<bool, long> onBytes)
        {
            string path = ctx.Request.Url?.RawWithoutQuery ?? "/";
            NameValueCollection headers = CopyCollection(ctx.Request.Headers);
            SwitchboardCallbacks callbacks = _Callbacks;
            int hookTimeoutMs = callbacks?.HookTimeoutMs ?? SwitchboardCallbacks.DefaultHookTimeoutMs;

            return async (client, originStream, originPrefix, responseHead, result, token) =>
            {
                string subProtocol = UpgradeTunnel.GetHeader(responseHead, "Sec-WebSocket-Protocol")?.Trim();
                if (String.IsNullOrEmpty(subProtocol)) subProtocol = null;

                WebSocketMessageRelay relay = new WebSocketMessageRelay(
                    requestGuid.ToString(),
                    endpoint.Identifier,
                    facts.ListenerId,
                    origin.Identifier,
                    facts.Identity,
                    facts.Decision?.State,
                    endpoint.Hooks.WebSocketMaxMessageBytes,
                    hookTimeoutMs,
                    endpoint.Timeouts.IdleTimeoutMs,
                    _Logging,
                    _HookBuffers);

                WebSocketInterceptorContext context = new WebSocketInterceptorContext
                {
                    RequestId = relay.ConnectionId,
                    ListenerId = facts.ListenerId,
                    EndpointId = endpoint.Identifier,
                    HandlerKey = key,
                    OriginId = origin.Identifier,
                    Path = path,
                    Headers = headers,
                    SubProtocol = subProtocol,
                    ClientIp = facts.ClientIp,
                    Identity = facts.Identity,
                    State = facts.Decision?.State,
                    MaxMessageBytes = endpoint.Hooks.WebSocketMaxMessageBytes,
                    Connection = relay
                };

                _InterceptedWebSockets[relay.ConnectionId] = relay;
                try
                {
                    await relay.RunAsync(client, originStream, originPrefix, subProtocol, factory, context, result, onBytes).ConfigureAwait(false);
                }
                finally
                {
                    _InterceptedWebSockets.TryRemove(relay.ConnectionId, out _);
                }
            };
        }

        #endregion
    }
}
