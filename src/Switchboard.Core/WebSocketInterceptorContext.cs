#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Specialized;

    /// <summary>
    /// What an <see cref="IWebSocketInterceptorFactory"/> is told about one intercepted WebSocket connection: where the
    /// upgrade arrived, what it matched, the origin that accepted it, the negotiated subprotocol, the decision hook's
    /// <see cref="State"/>, and a <see cref="Connection"/> handle to close it later. Switchboard builds one per connection
    /// and never reads it back. The properties are init-only so a host can build a context in its own tests. Not
    /// thread-safe.
    /// </summary>
    public class WebSocketInterceptorContext
    {
        #region Public-Members

        /// <summary>
        /// The upgrade request's identifier (<c>x-sb-request-id</c>), which is also the connection identifier. Never null.
        /// </summary>
        public string RequestId { get; init; } = "";

        /// <summary>
        /// Identifier of the HTTP listener that accepted the connection, or null.
        /// </summary>
        public string? ListenerId { get; init; } = null;

        /// <summary>
        /// Identifier of the matched endpoint. Never null.
        /// </summary>
        public string EndpointId { get; init; } = "";

        /// <summary>
        /// The endpoint's <c>Hooks.WebSocketInterceptor</c> key, so one factory can serve several endpoints. Never null.
        /// </summary>
        public string HandlerKey { get; init; } = "";

        /// <summary>
        /// Identifier of the origin that accepted the upgrade. Never null.
        /// </summary>
        public string OriginId { get; init; } = "";

        /// <summary>
        /// The request path as received, without the query and before any rewrite. Never null.
        /// </summary>
        public string Path { get; init; } = "/";

        /// <summary>
        /// Headers of the upgrade request as received. A copy; changing it changes nothing. Never null.
        /// </summary>
        public NameValueCollection Headers { get; init; } = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);

        /// <summary>
        /// The subprotocol the origin chose (<c>Sec-WebSocket-Protocol</c> of its 101 response), or null for none.
        /// </summary>
        public string? SubProtocol { get; init; } = null;

        /// <summary>
        /// The client's address (after <c>Forwarding.TrustedProxies</c>), or null.
        /// </summary>
        public string? ClientIp { get; init; } = null;

        /// <summary>
        /// The upgrade request's identity (from authentication or the decision hook), or null.
        /// </summary>
        public string? Identity { get; init; } = null;

        /// <summary>
        /// The <c>State</c> the decision hook returned for the upgrade request, unchanged. Null when the endpoint runs no
        /// decision hook or the hook set none.
        /// </summary>
        public object? State { get; init; } = null;

        /// <summary>
        /// Largest message the interceptor is handed, in bytes (the endpoint's <c>Hooks.WebSocketMaxMessageBytes</c>).
        /// </summary>
        public int MaxMessageBytes { get; init; } = Switchboard.Core.Policies.EndpointHooksPolicy.DefaultWebSocketMaxMessageBytes;

        /// <summary>
        /// The connection, for closing it later. Null only in a context a host built itself.
        /// </summary>
        public IWebSocketConnectionHandle? Connection { get; init; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WebSocketInterceptorContext()
        {
        }

        #endregion
    }
}
