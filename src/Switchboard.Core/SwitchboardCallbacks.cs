namespace Switchboard.Core
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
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
        /// The request is allowed only when both <c>Authentication.Result</c> and <c>Authorization.Result</c> are <c>Success</c>.
        /// </summary>
        public Func<HttpContextBase, Task<AuthContext>> AuthenticateAndAuthorize { get; set; }

        /// <summary>
        /// Status code for denials by <see cref="AuthenticateAndAuthorize"/>. Default is
        /// <see cref="LegacyDenialStatusEnum.AlwaysUnauthorized"/>.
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
        /// Null (the default) runs no decision hook; an endpoint that names a key then answers 503. Since 7.2.0 an entry
        /// in <see cref="DecisionHandlers"/> under the endpoint's key runs instead, so this delegate serves the keys that
        /// have no entry there and the requests that match no endpoint.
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
        /// Response transform (added in 7.1.0). Called once for the origin response of a request whose decision set
        /// <see cref="GatewayDecision.ResponseMode"/> to <see cref="GatewayResponseModeEnum.HeadersOnly"/> or
        /// <see cref="GatewayResponseModeEnum.Buffered"/> (and, when assigned, for the head of a server-sent event stream
        /// under <see cref="GatewayResponseModeEnum.EventStream"/>), with the final response only: never with a response
        /// that is retried, one served from the response cache, a gRPC response, a <see cref="GatewayDecision.Respond(int, string, byte[], System.Collections.Specialized.NameValueCollection)"/>
        /// answer, or an error Switchboard generates. It changes the response through the <see cref="GatewayResponseContext"/>.
        /// The token is the request's, linked to <see cref="HookTimeoutMs"/>. An exception or an invalid result ends the
        /// request with 500 and a timeout with 504, before any byte of the response is sent. Called concurrently for
        /// concurrent requests, so it must be thread-safe. Null (the default) runs none; a decision that asks for
        /// <c>HeadersOnly</c> or <c>Buffered</c> without it (and without an entry in <see cref="ResponseTransforms"/> under
        /// the endpoint's key, which since 7.2.0 runs instead) fails closed with 500.
        /// </summary>
        public Func<GatewayResponseContext, CancellationToken, Task>? TransformResponse { get; set; } = null;

        /// <summary>
        /// Event transform (added in 7.1.0). Called once per complete server-sent event of a <c>text/event-stream</c>
        /// response to a request whose decision set <see cref="GatewayDecision.ResponseMode"/> to
        /// <see cref="GatewayResponseModeEnum.EventStream"/>, in order, with the event's fields, data, ID, retry, and
        /// comments (<see cref="GatewayEventStreamContext"/>); it forwards, changes, or drops the event. Events larger than
        /// <see cref="GatewayDecision.ResponseBufferLimitBytes"/> fail the stream. The token is the request's, linked to
        /// <see cref="HookTimeoutMs"/> for each event. An exception, an invalid event, or a timeout before any byte was
        /// sent ends the request with 500 (504 for a timeout); after bytes were sent, the stream is closed. Calls for one
        /// stream never overlap, but streams run concurrently, so it must be thread-safe. Null (the default) runs none; a
        /// decision that asks for <c>EventStream</c> without it (and without an entry in <see cref="EventTransforms"/> under
        /// the endpoint's key, which since 7.2.0 runs instead) fails closed with 500.
        /// </summary>
        public Func<GatewayEventStreamContext, CancellationToken, Task>? TransformEvent { get; set; } = null;

        /// <summary>
        /// Chunk transform (added in 7.2.0). Called for each chunk or line (<see cref="GatewayDecision.ChunkFraming"/>) of
        /// the body of a response to a request whose decision set <see cref="GatewayDecision.ResponseMode"/> to
        /// <see cref="GatewayResponseModeEnum.Stream"/> (directly, through a <see cref="GatewayResponseModeEnum.ByContentType"/>
        /// rule, or through <see cref="UnbufferableResponseEnum.Stream"/>), in order, while the body is relayed; it forwards,
        /// replaces, or drops the chunk and may emit data around it (<see cref="GatewayResponseChunkContext"/>). With
        /// <see cref="GatewayDecision.NotifyStreamEnd"/> it is called once more at the end of the body. The relay is
        /// serial: the next origin read waits for this call and the client write, so a slow transform slows the stream.
        /// The token is the request's, linked to <see cref="HookTimeoutMs"/> for each call. An exception, or a timeout,
        /// before any byte was sent ends the request with 500 (504 for a timeout); after bytes were sent, the stream is
        /// closed. Calls for one stream never overlap, but streams run concurrently, so it must be thread-safe. Null (the
        /// default) runs none; a decision that asks for <c>Stream</c> without it (and without an entry in
        /// <see cref="ChunkTransforms"/> under the endpoint's key, which runs instead) fails closed with 500.
        /// </summary>
        public Func<GatewayResponseChunkContext, CancellationToken, Task>? TransformChunk { get; set; } = null;

        /// <summary>
        /// Decision hooks by the key an endpoint names in <c>Hooks.DecisionHandler</c> (added in 7.2.0; keys compare
        /// ordinally, case-sensitive). For a request on such an endpoint the entry under its key runs; with no entry (or a
        /// null one) <see cref="DecideRequest"/> runs, and with neither the request is answered with 503, as in 7.1.0. Each
        /// entry follows the contract of <see cref="DecideRequest"/> (timeout, fail-closed results, called concurrently).
        /// Requests that match no endpoint have no key and go to <see cref="DecideRequest"/> only. Each request reads its
        /// delegate once, so adding, replacing, or removing an entry applies to the next request. A key with an entry here
        /// is not reported as <c>HookHandlerNotRegistered</c>. Thread-safe (a concurrent dictionary). Empty by default;
        /// never null.
        /// </summary>
        public IDictionary<string, Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>> DecisionHandlers { get; } = new ConcurrentDictionary<string, Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>>(StringComparer.Ordinal);

        /// <summary>
        /// Response transforms by the key an endpoint names in <c>Hooks.DecisionHandler</c> (added in 7.2.0; keys compare
        /// ordinally, case-sensitive). When a decision asks for a response mode, the entry under the endpoint's key is
        /// used; with no entry (or a null one) <see cref="TransformResponse"/> is used, and with neither a decision that
        /// asks for <c>HeadersOnly</c> or <c>Buffered</c> fails closed with 500, as in 7.1.0. Each entry follows the
        /// contract of <see cref="TransformResponse"/>. The delegate is read once, when the decision is accepted, so a
        /// change applies to requests decided afterwards. Thread-safe (a concurrent dictionary). Empty by default; never
        /// null.
        /// </summary>
        public IDictionary<string, Func<GatewayResponseContext, CancellationToken, Task>> ResponseTransforms { get; } = new ConcurrentDictionary<string, Func<GatewayResponseContext, CancellationToken, Task>>(StringComparer.Ordinal);

        /// <summary>
        /// Event transforms by the key an endpoint names in <c>Hooks.DecisionHandler</c> (added in 7.2.0; keys compare
        /// ordinally, case-sensitive). When a decision asks for <c>EventStream</c>, the entry under the endpoint's key is
        /// used; with no entry (or a null one) <see cref="TransformEvent"/> is used, and with neither the decision fails
        /// closed with 500, as in 7.1.0. Each entry follows the contract of <see cref="TransformEvent"/>. The delegate is
        /// read once, when the decision is accepted, so a change applies to requests decided afterwards. Thread-safe (a
        /// concurrent dictionary). Empty by default; never null.
        /// </summary>
        public IDictionary<string, Func<GatewayEventStreamContext, CancellationToken, Task>> EventTransforms { get; } = new ConcurrentDictionary<string, Func<GatewayEventStreamContext, CancellationToken, Task>>(StringComparer.Ordinal);

        /// <summary>
        /// Chunk transforms by the key an endpoint names in <c>Hooks.DecisionHandler</c> (added in 7.2.0; keys compare
        /// ordinally, case-sensitive). When a decision asks for <c>Stream</c>, the entry under the endpoint's key is used;
        /// with no entry (or a null one) <see cref="TransformChunk"/> is used, and with neither the decision fails closed
        /// with 500. Each entry follows the contract of <see cref="TransformChunk"/>. The delegate is read once, when the
        /// decision is accepted, so a change applies to requests decided afterwards. Thread-safe (a concurrent
        /// dictionary). Empty by default; never null.
        /// </summary>
        public IDictionary<string, Func<GatewayResponseChunkContext, CancellationToken, Task>> ChunkTransforms { get; } = new ConcurrentDictionary<string, Func<GatewayResponseChunkContext, CancellationToken, Task>>(StringComparer.Ordinal);

        /// <summary>
        /// Request body filter (added in 7.3.0). Called once per request whose decision set
        /// <see cref="GatewayDecision.RequestBodyFilterMode"/>, on an endpoint with <c>Hooks.RequestBodyFilter</c>, when the
        /// body is first needed, with a <see cref="GatewayRequestBodyContext"/> and a read-only, forward-only stream over the
        /// client's body (after request decompression, counted against <c>MaxRequestBodySize</c>). It returns the stream
        /// Switchboard reads the origin's body from, usually one that wraps the given stream (see
        /// <see cref="GatewayRequestBodyFilterStream"/>). To hold bytes back, the returned stream does not return them yet; to
        /// refuse the body, a read throws <see cref="GatewayRequestBodyRejectedException"/>, and Switchboard aborts the
        /// upstream request (the origin never receives the end of the body) and answers the client with the exception's
        /// response. Any other exception from the delegate or a read is a filter error: the upstream request is aborted and
        /// the client gets 500. An exception that came from the given stream (the client went away, the idle timeout, the
        /// size limit, a body that cannot be decoded) is handled as it is without a filter, whatever the filter does with
        /// it. Reads of a streamed body have no timeout of their own: a read waits for the client, under the endpoint's idle
        /// timeout, so a filter must not block on anything but the given stream. A body already in memory is filtered before
        /// any origin is contacted, under <see cref="HookTimeoutMs"/>. Switchboard disposes the returned stream. Called
        /// concurrently for concurrent requests, so it must be thread-safe; each returned stream is used by one request.
        /// Null (the default) runs none; a decision that asks for a filter without it (and without an entry in
        /// <see cref="RequestBodyFilters"/> under the endpoint's key, which runs instead) fails closed with 500.
        /// </summary>
        public Func<GatewayRequestBodyContext, Stream, Stream>? FilterRequestBody { get; set; } = null;

        /// <summary>
        /// Request body filters by the key an endpoint names in <c>Hooks.DecisionHandler</c> (added in 7.3.0; keys compare
        /// ordinally, case-sensitive). When a decision asks for a filter, the entry under the endpoint's key is used; with no
        /// entry (or a null one) <see cref="FilterRequestBody"/> is used, and with neither the decision fails closed with 500.
        /// Each entry follows the contract of <see cref="FilterRequestBody"/>. The delegate is read once, when the decision is
        /// accepted. An endpoint with <c>Hooks.RequestBodyFilter</c> whose key resolves to neither is reported as
        /// <c>HookHandlerNotRegistered</c> (hook <c>RequestBodyFilter</c>). Thread-safe (a concurrent dictionary). Empty by
        /// default; never null.
        /// </summary>
        public IDictionary<string, Func<GatewayRequestBodyContext, Stream, Stream>> RequestBodyFilters { get; } = new ConcurrentDictionary<string, Func<GatewayRequestBodyContext, Stream, Stream>>(StringComparer.Ordinal);

        /// <summary>
        /// Time a hook may take for one request, in milliseconds, unless the endpoint's <c>Hooks.DecisionTimeoutMs</c>
        /// says otherwise (for the decision hook). Also the time a WebSocket interceptor may take for one message, a
        /// response transform (<see cref="TransformResponse"/> or a <see cref="ResponseTransforms"/> entry) for one
        /// response, an event transform (<see cref="TransformEvent"/> or an <see cref="EventTransforms"/> entry) for
        /// one event, and a chunk transform (<see cref="TransformChunk"/> or a <see cref="ChunkTransforms"/> entry) for one
        /// chunk or line. Default is 5000. Minimum is 100. Maximum is 60,000. Values are
        /// clamped.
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

        /// <summary>
        /// Default <see cref="CompletionQueueCapacity"/>.
        /// </summary>
        public const int DefaultCompletionQueueCapacity = 10000;

        /// <summary>
        /// Request completion callback. Called once per HTTP request through a gateway listener after the response
        /// finished or failed (proxied, answered by the decision hook, refused by a policy, unmatched, a CORS preflight
        /// Switchboard answered, or a WebSocket upgrade after its tunnel closed), with a <see cref="GatewayRequestSummary"/>.
        /// Never called on the request path: summaries go through a bounded queue
        /// (<see cref="CompletionQueueCapacity"/>) to one background consumer, so the callback is called from one thread at
        /// a time, in completion order. When the queue is full the summary is dropped and counted on
        /// <c>switchboard_completion_dropped_total{kind="request"}</c>. An exception is logged (with the request ID and the
        /// exception type only) and counted on <c>switchboard_hook_errors_total{hook="request_completed"}</c>, and never
        /// retried. A slow callback delays the summaries behind it and, once the queue fills, causes drops; hand long work
        /// to a queue of your own. The delegate current when the request ends is used. Null (the default) builds and
        /// queues nothing.
        /// </summary>
        public Action<GatewayRequestSummary>? RequestCompleted { get; set; } = null;

        /// <summary>
        /// TCP session completion callback. Called once per connection accepted by a TCP listener after it closed (relayed,
        /// served by a TCP session handler, or closed at accept), with a <see cref="TcpSessionSummary"/>. Shares the queue,
        /// the consumer, and the failure rules of <see cref="RequestCompleted"/>; drops are counted with
        /// <c>kind="tcp_session"</c> and exceptions with <c>hook="tcp_session_completed"</c>. Null (the default) builds and
        /// queues nothing.
        /// </summary>
        public Action<TcpSessionSummary>? TcpSessionCompleted { get; set; } = null;

        /// <summary>
        /// Most summaries waiting for <see cref="RequestCompleted"/> and <see cref="TcpSessionCompleted"/> together. Read
        /// when the first summary is queued, which creates the queue; a later change applies only to a new daemon. Default
        /// is 10,000. Minimum is 100. Maximum is 1,000,000. Values are clamped.
        /// </summary>
        public int CompletionQueueCapacity
        {
            get => _CompletionQueueCapacity;
            set => _CompletionQueueCapacity = Math.Clamp(value, 100, 1000000);
        }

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
        private int _CompletionQueueCapacity = DefaultCompletionQueueCapacity;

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

        #region Internal-Methods

#nullable enable

        /// <summary>
        /// The decision hook for a handler key: the <see cref="DecisionHandlers"/> entry, else <see cref="DecideRequest"/>.
        /// </summary>
        /// <param name="handlerKey">The endpoint's <c>Hooks.DecisionHandler</c>; null or empty (a request that matches no
        /// endpoint) uses <see cref="DecideRequest"/>.</param>
        /// <returns>The delegate, or null when neither is set.</returns>
        internal Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>? ResolveDecision(string? handlerKey)
        {
            return ResolveKeyed(DecisionHandlers, handlerKey, DecideRequest);
        }

        /// <summary>
        /// The response transform for a handler key: the <see cref="ResponseTransforms"/> entry, else
        /// <see cref="TransformResponse"/>.
        /// </summary>
        /// <param name="handlerKey">The endpoint's <c>Hooks.DecisionHandler</c>.</param>
        /// <returns>The delegate, or null when neither is set.</returns>
        internal Func<GatewayResponseContext, CancellationToken, Task>? ResolveResponseTransform(string? handlerKey)
        {
            return ResolveKeyed(ResponseTransforms, handlerKey, TransformResponse);
        }

        /// <summary>
        /// The event transform for a handler key: the <see cref="EventTransforms"/> entry, else <see cref="TransformEvent"/>.
        /// </summary>
        /// <param name="handlerKey">The endpoint's <c>Hooks.DecisionHandler</c>.</param>
        /// <returns>The delegate, or null when neither is set.</returns>
        internal Func<GatewayEventStreamContext, CancellationToken, Task>? ResolveEventTransform(string? handlerKey)
        {
            return ResolveKeyed(EventTransforms, handlerKey, TransformEvent);
        }

        /// <summary>
        /// The chunk transform for a handler key: the <see cref="ChunkTransforms"/> entry, else <see cref="TransformChunk"/>.
        /// </summary>
        /// <param name="handlerKey">The endpoint's <c>Hooks.DecisionHandler</c>.</param>
        /// <returns>The delegate, or null when neither is set.</returns>
        internal Func<GatewayResponseChunkContext, CancellationToken, Task>? ResolveChunkTransform(string? handlerKey)
        {
            return ResolveKeyed(ChunkTransforms, handlerKey, TransformChunk);
        }

        /// <summary>
        /// The request body filter for a handler key: the <see cref="RequestBodyFilters"/> entry, else
        /// <see cref="FilterRequestBody"/>.
        /// </summary>
        /// <param name="handlerKey">The endpoint's <c>Hooks.DecisionHandler</c>.</param>
        /// <returns>The delegate, or null when neither is set.</returns>
        internal Func<GatewayRequestBodyContext, Stream, Stream>? ResolveRequestBodyFilter(string? handlerKey)
        {
            return ResolveKeyed(RequestBodyFilters, handlerKey, FilterRequestBody);
        }

        /// <summary>
        /// The one resolution rule every keyed registry follows: a non-null entry under the key wins, else the single
        /// delegate (which may be null). A registry added later resolves through this method too.
        /// </summary>
        /// <typeparam name="T">Delegate type.</typeparam>
        /// <param name="registry">The registry.</param>
        /// <param name="handlerKey">The key; null or empty skips the registry.</param>
        /// <param name="single">The single delegate.</param>
        /// <returns>The delegate, or null.</returns>
        internal static T? ResolveKeyed<T>(IDictionary<string, T> registry, string? handlerKey, T? single) where T : class
        {
            if (!String.IsNullOrEmpty(handlerKey) && registry.TryGetValue(handlerKey, out T? keyed) && keyed != null) return keyed;
            return single;
        }

#nullable restore

        #endregion

        #region Private-Methods

        #endregion
    }
}
