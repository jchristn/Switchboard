namespace Switchboard.Core
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Tcp;
    using WatsonWebserver.Core;

    /// <summary>
    /// Code the embedding application registers with Switchboard: the legacy authentication callback and the hooks
    /// added in 7.1.0. Every member is optional; with nothing assigned Switchboard behaves exactly as a standalone
    /// server. Assign the set before or after start through <c>SwitchboardDaemon.Callbacks</c>; the gateway reads each
    /// delegate once per use, so a reassignment applies to the next request and never half-applies. Not thread-safe for
    /// concurrent writes to one instance; build an instance and then assign it.
    /// </summary>
    public class SwitchboardCallbacks
    {
        #region Public-Members

        /// <summary>
        /// Default <see cref="HookTimeoutMs"/>, in milliseconds.
        /// </summary>
        public const int DefaultHookTimeoutMs = 5000;

        /// <summary>
        /// Authenticate and authorize a request.  This method will pass to your application an HttpContextBase object.  Your application should return a populated AuthContext object.
        /// </summary>
        public Func<HttpContextBase, Task<AuthContext>> AuthenticateAndAuthorize { get; set; }

        /// <summary>
        /// Status code for denials by <see cref="AuthenticateAndAuthorize"/>. Default is
        /// <see cref="LegacyDenialStatusEnum.AlwaysUnauthorized"/>, the 7.0 behavior.
        /// </summary>
        public LegacyDenialStatusEnum LegacyDenialStatus { get; set; } = LegacyDenialStatusEnum.AlwaysUnauthorized;

#nullable enable

        /// <summary>
        /// Decision hook. Called once per request on an endpoint whose <c>Hooks.DecisionHandler</c> names a key (and,
        /// with <see cref="DecideUnmatchedRequests"/>, for requests that match no endpoint), after the IP filter,
        /// maintenance, the HTTP/1.0 block, and authentication, and before rate limiting, body size checks, the affinity
        /// cookie, the WebSocket upgrade, the response cache, and origin selection. The returned
        /// <see cref="GatewayDecision"/> answers the request or lets it through with rewrites, an identity, and history
        /// tags. The token is the request's, linked to the hook timeout (<see cref="HookTimeoutMs"/>, or the endpoint's
        /// <c>Hooks.DecisionTimeoutMs</c>). An exception, an invalid decision, or a null result ends the request with
        /// 500; a timeout ends it with 504. Called concurrently for concurrent requests, so it must be thread-safe.
        /// Null (the default) runs no decision hook; an endpoint that names a key then answers 503.
        /// </summary>
        public Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>? DecideRequest { get; set; } = null;

        /// <summary>
        /// True to also hand requests that match no endpoint to <see cref="DecideRequest"/>, with
        /// <see cref="GatewayDecisionContext.EndpointId"/> null, so the application can answer routes of its own. A
        /// <see cref="GatewayDecision.Continue"/> decision falls through to the usual 400 (or the 404 that names the
        /// management port); rewrites have no effect there. Default is false.
        /// </summary>
        public bool DecideUnmatchedRequests { get; set; } = false;

        /// <summary>
        /// Time a hook may take for one request, in milliseconds, unless the endpoint's <c>Hooks.DecisionTimeoutMs</c>
        /// says otherwise. Default is 5000. Minimum is 100. Maximum is 60,000. Values are clamped.
        /// </summary>
        public int HookTimeoutMs
        {
            get => _HookTimeoutMs;
            set => _HookTimeoutMs = Math.Clamp(value, 100, 60000);
        }

        /// <summary>
        /// WebSocket interceptor factories, by the key an endpoint names in <c>Hooks.WebSocketInterceptor</c> (keys
        /// compare ordinally, case-sensitive). On such an endpoint every WebSocket connection is relayed message by
        /// message and its interceptor, created by the factory once per connection, decides what happens to each text and
        /// binary message; see <see cref="IWebSocketInterceptor"/>. An endpoint whose key has no factory here answers its
        /// upgrades with 503. Each upgrade reads the factory once, so adding or removing one applies to the next upgrade.
        /// Thread-safe (a concurrent dictionary). Empty by default; never null.
        /// </summary>
        public IDictionary<string, IWebSocketInterceptorFactory> WebSocketInterceptors { get; } = new ConcurrentDictionary<string, IWebSocketInterceptorFactory>(StringComparer.Ordinal);

#nullable restore

        /// <summary>
        /// TCP session handler factories by key (v7.1, E8). A TCP endpoint whose <c>Handler</c> names a key serves each
        /// connection through the factory registered under it instead of relaying bytes; a key with no factory closes
        /// the connection at accept (close reason <c>HandlerError</c>) and is reported by <c>/config/validate</c> as
        /// <c>HookHandlerNotRegistered</c>. Keys are compared ordinally (case-sensitive). Registering or removing a key
        /// takes effect for connections accepted afterwards; open sessions keep their handler. Thread-safe for concurrent
        /// reads and writes (a <see cref="ConcurrentDictionary{TKey, TValue}"/>). Never null; empty by default.
        /// </summary>
        public IDictionary<string, ITcpSessionHandlerFactory> TcpSessionHandlers { get; } = new ConcurrentDictionary<string, ITcpSessionHandlerFactory>(StringComparer.Ordinal);

        #endregion

        #region Private-Members

        private int _HookTimeoutMs = DefaultHookTimeoutMs;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Switchboard callbacks.
        /// </summary>
        public SwitchboardCallbacks()
        {

        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
