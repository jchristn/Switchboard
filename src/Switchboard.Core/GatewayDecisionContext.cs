#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Specialized;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What the decision hook (<see cref="SwitchboardCallbacks.DecideRequest"/>) is told about one request: read-only facts
    /// about where it arrived and what it matched, plus copies of its headers, query, and route parameters. Switchboard
    /// builds one per request that runs the hook and never reads it back: changing the copies changes nothing that is
    /// sent; a hook changes the request through the <see cref="GatewayDecision"/> it returns. The properties are
    /// init-only so a host can build a context in its own tests. Serializes to JSON (for logging in a host's own tests or
    /// an out-of-process decision service); <see cref="Body"/> is written as Base64. Not thread-safe; the hook owns the
    /// instance for the duration of the call.
    /// </summary>
    public class GatewayDecisionContext
    {
        #region Public-Members

        /// <summary>
        /// The request identifier Switchboard assigned (also sent to the client and origin as <c>x-sb-request-id</c>).
        /// Never null.
        /// </summary>
        public string RequestId { get; init; } = "";

        /// <summary>
        /// The W3C trace ID of the request's span, as 32 hexadecimal characters, or null when tracing is off.
        /// </summary>
        public string? TraceId { get; init; } = null;

        /// <summary>
        /// Identifier of the HTTP listener that received the request (<c>Listeners.Http[].Id</c>), or null for a gateway
        /// with no listener context.
        /// </summary>
        public string? ListenerId { get; init; } = null;

        /// <summary>
        /// Identifier of the matched endpoint, or null when no endpoint matched (only with
        /// <see cref="SwitchboardCallbacks.DecideUnmatchedRequests"/>).
        /// </summary>
        public string? EndpointId { get; init; } = null;

        /// <summary>
        /// The matched endpoint's <c>Hooks.DecisionHandler</c> key, so one delegate can serve several endpoints. Null when
        /// no endpoint matched.
        /// </summary>
        public string? HandlerKey { get; init; } = null;

        /// <summary>
        /// Values of the matched route's parameters (for <c>/users/{id}</c>, the name <c>id</c>). A copy. Empty when no
        /// endpoint matched or the route has none. Never null.
        /// </summary>
        [JsonConverter(typeof(NameValueCollectionJsonConverter))]
        public NameValueCollection RouteParameters { get; init; } = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);

        /// <summary>
        /// HTTP method, upper case (for example <c>GET</c>). Never null.
        /// </summary>
        public string Method { get; init; } = "GET";

        /// <summary>
        /// The request path as received, without the query and before any URL rewrite. Never null.
        /// </summary>
        public string Path { get; init; } = "/";

        /// <summary>
        /// The query string as received, without the leading <c>?</c>; empty when there is none. Never null.
        /// </summary>
        public string QueryString { get; init; } = "";

        /// <summary>
        /// Query parameters as received. A copy. Never null.
        /// </summary>
        [JsonConverter(typeof(NameValueCollectionJsonConverter))]
        public NameValueCollection Query { get; init; } = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);

        /// <summary>
        /// Request headers as received. A copy the hook may read and change freely; changes are not sent. Use
        /// <see cref="GatewayDecision.SetHeaders"/> and <see cref="GatewayDecision.RemoveHeaders"/> to change what the
        /// origin receives. Contains credentials such as <c>Authorization</c>; never log it. Never null.
        /// </summary>
        [JsonConverter(typeof(NameValueCollectionJsonConverter))]
        public NameValueCollection Headers { get; init; } = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);

        /// <summary>
        /// The client's address, resolved from <c>X-Forwarded-For</c> or <c>Forwarded</c> when the connecting peer is in
        /// <c>Forwarding.TrustedProxies</c>, else the peer's address. Null when unknown.
        /// </summary>
        public string? ClientIp { get; init; } = null;

        /// <summary>
        /// The address of the connecting peer (the client, or the proxy in front of Switchboard). Null when unknown.
        /// </summary>
        public string? PeerIp { get; init; } = null;

        /// <summary>
        /// True when the connecting peer is in <c>Forwarding.TrustedProxies</c>, so <see cref="ClientIp"/> came from its
        /// forwarding headers.
        /// </summary>
        public bool PeerTrusted { get; init; } = false;

        /// <summary>
        /// The client-facing scheme, <c>http</c> or <c>https</c> (from <c>X-Forwarded-Proto</c> behind a trusted proxy).
        /// Never null.
        /// </summary>
        public string Scheme { get; init; } = "http";

        /// <summary>
        /// The client-facing host name, without the port (from <c>X-Forwarded-Host</c> behind a trusted proxy). Null
        /// when the request named none.
        /// </summary>
        public string? Host { get; init; } = null;

        /// <summary>
        /// The client's HTTP version as Watson reports it (for example <c>HTTP/1.1</c>, <c>HTTP/2</c>). Never null.
        /// </summary>
        public string HttpVersion { get; init; } = "HTTP/1.1";

        /// <summary>
        /// The request's declared <c>Content-Length</c>, or -1 when it declares none (chunked, or no body).
        /// </summary>
        public long ContentLength { get; init; } = -1;

        /// <summary>
        /// True when the request asks for a WebSocket upgrade. A <see cref="GatewayDecision.Respond(int, string, byte[], NameValueCollection)"/>
        /// answer refuses the upgrade; <see cref="GatewayDecision.Continue"/> lets it be tunneled.
        /// </summary>
        public bool IsWebSocketUpgrade { get; init; } = false;

        /// <summary>
        /// True for a gRPC request (HTTP/2 or HTTP/3 with an <c>application/grpc</c> content type). gRPC bodies are never
        /// buffered for the hook.
        /// </summary>
        public bool IsGrpc { get; init; } = false;

        /// <summary>
        /// True when the matched endpoint sets <see cref="ApiEndpoint.PreservePathDotSegments"/>: the path is sent to the
        /// origin as received (dot segments and percent-encoding kept), and a <see cref="GatewayDecision.RewritePath"/> may
        /// contain <c>.</c> and <c>..</c> segments. False (the default, and when no endpoint matched) applies the 7.1.0
        /// rules: such a RewritePath fails the request with 500. 7.2.0.
        /// </summary>
        public bool PreservePathDotSegments { get; init; } = false;

        /// <summary>
        /// What the hook can see of the request body: <see cref="GatewayBodyStateEnum.Buffered"/> only on an endpoint with
        /// <c>Hooks.DecisionBodyLimitBytes</c> above 0, on a route its <c>Hooks.DecisionBodyRoutes</c> covers, for a body
        /// within the limits. See <see cref="GatewayBodyStateEnum"/>.
        /// </summary>
        public GatewayBodyStateEnum BodyState { get; init; } = GatewayBodyStateEnum.None;

        /// <summary>
        /// The request body when <see cref="BodyState"/> is <see cref="GatewayBodyStateEnum.Buffered"/>; empty otherwise.
        /// With the endpoint's <c>Compression.DecompressRequests</c> and a <c>Content-Encoding</c> Switchboard decodes, it
        /// is the decoded body; otherwise the bytes as sent. It shares memory with the body sent to the origin: do not
        /// modify it (use <see cref="GatewayDecision.ReplaceBody"/>). Never log it.
        /// </summary>
        public ReadOnlyMemory<byte> Body { get; init; } = ReadOnlyMemory<byte>.Empty;

        /// <summary>
        /// The result of built-in authentication or of the <see cref="SwitchboardCallbacks.AuthenticateAndAuthorize"/>
        /// callback when the route is in the endpoint's <c>Authenticated</c> group and it allowed the request (a denial
        /// ends the request before the hook runs). Null otherwise. Read it; set <see cref="GatewayDecision.Identity"/> and
        /// <see cref="GatewayDecision.Claims"/> to change the identity.
        /// </summary>
        public AuthContext? LegacyAuth { get; init; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty context. Switchboard fills every property; hosts use this in their own tests.
        /// </summary>
        public GatewayDecisionContext()
        {
        }

        #endregion
    }
}
