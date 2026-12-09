#nullable enable

namespace Switchboard.Core
{
    /// <summary>
    /// Creates one <see cref="IWebSocketInterceptor"/> per intercepted WebSocket connection. Register a factory under a key
    /// in <see cref="SwitchboardCallbacks.WebSocketInterceptors"/> and name the key in an endpoint's
    /// <c>Hooks.WebSocketInterceptor</c>. Called concurrently for concurrent upgrades, so implementations must be
    /// thread-safe.
    /// </summary>
    public interface IWebSocketInterceptorFactory
    {
        /// <summary>
        /// Create the interceptor for one connection. Called once, after the origin accepted the upgrade (101) and before
        /// any message is relayed. An exception or a null result closes both sides with 1011.
        /// </summary>
        /// <param name="context">The connection: endpoint, origin, subprotocol, the decision hook's <c>State</c>, and a
        /// handle the application may keep to close the connection later. Never null.</param>
        /// <returns>The interceptor. Must not be null.</returns>
        IWebSocketInterceptor Create(WebSocketInterceptorContext context);
    }
}
