#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One open intercepted WebSocket connection, as the embedding application sees it. Handed to the interceptor factory
    /// in <see cref="WebSocketInterceptorContext.Connection"/> and listed by
    /// <see cref="SwitchboardDaemon.GetWebSocketConnections(string)"/>, so the application can end a connection later,
    /// for example when a session is revoked. Only connections on endpoints with a <c>Hooks.WebSocketInterceptor</c> have
    /// a handle. Thread-safe.
    /// </summary>
    public interface IWebSocketConnectionHandle
    {
        /// <summary>
        /// Connection identifier: the request ID of the upgrade request (<c>x-sb-request-id</c>). Never null.
        /// </summary>
        string ConnectionId { get; }

        /// <summary>
        /// Identifier of the endpoint that matched the upgrade request. Never null.
        /// </summary>
        string EndpointId { get; }

        /// <summary>
        /// Identifier of the listener that accepted the connection. May be null.
        /// </summary>
        string? ListenerId { get; }

        /// <summary>
        /// Identifier of the origin the connection is relayed to. Never null.
        /// </summary>
        string OriginId { get; }

        /// <summary>
        /// The identity of the upgrade request (from authentication or the decision hook), or null.
        /// </summary>
        string? Identity { get; }

        /// <summary>
        /// The <c>State</c> the decision hook returned for the upgrade request, unchanged and never inspected by
        /// Switchboard. Null when the endpoint runs no decision hook or the hook set none.
        /// </summary>
        object? State { get; }

        /// <summary>
        /// When the origin accepted the upgrade, UTC.
        /// </summary>
        DateTime OpenedUtc { get; }

        /// <summary>
        /// True until the connection has closed.
        /// </summary>
        bool IsOpen { get; }

        /// <summary>
        /// Close the connection: both the client and the origin are sent a close frame with this code and reason, and
        /// messages still arriving are discarded. Returns when the connection has ended (both close handshakes finished,
        /// or a few seconds passed and the sockets were aborted). Calling it on a closed connection returns at once.
        /// </summary>
        /// <param name="code">Close code: 1000 to 1003, 1007 to 1011, or 3000 to 4999.</param>
        /// <param name="reason">Close reason, at most 123 UTF-8 bytes. Null sends none.</param>
        /// <param name="token">Cancels the wait for the connection to end; the close frames are sent regardless.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the code or reason is not valid.</exception>
        Task CloseAsync(int code, string? reason, CancellationToken token = default);
    }
}
