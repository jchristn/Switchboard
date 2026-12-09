namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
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
        /// Authenticate and authorize a request.  This method will pass to your application an HttpContextBase object.  Your application should return a populated AuthContext object.
        /// </summary>
        public Func<HttpContextBase, Task<AuthContext>> AuthenticateAndAuthorize { get; set; }

#nullable enable

        /// <summary>
        /// Default <see cref="HookTimeoutMs"/>, in milliseconds.
        /// </summary>
        public const int DefaultHookTimeoutMs = 5000;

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
        /// Response transform (added in 7.1.0). Called once for the origin response of a request whose decision set
        /// <see cref="GatewayDecision.ResponseMode"/> to <see cref="GatewayResponseModeEnum.HeadersOnly"/> or
        /// <see cref="GatewayResponseModeEnum.Buffered"/> (and, when assigned, for the head of a server-sent event stream
        /// under <see cref="GatewayResponseModeEnum.EventStream"/>), with the final response only: never with a response
        /// that is retried, one served from the response cache, a gRPC response, a <see cref="GatewayDecision.Respond(int, string, byte[], System.Collections.Specialized.NameValueCollection)"/>
        /// answer, or an error Switchboard generates. It changes the response through the <see cref="GatewayResponseContext"/>.
        /// The token is the request's, linked to <see cref="HookTimeoutMs"/>. An exception or an invalid result ends the
        /// request with 500 and a timeout with 504, before any byte of the response is sent. Called concurrently for
        /// concurrent requests, so it must be thread-safe. Null (the default) runs none; a decision that asks for
        /// <c>HeadersOnly</c> or <c>Buffered</c> without it fails closed with 500.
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
        /// decision that asks for <c>EventStream</c> without it fails closed with 500.
        /// </summary>
        public Func<GatewayEventStreamContext, CancellationToken, Task>? TransformEvent { get; set; } = null;

        /// <summary>
        /// Status code for denials by <see cref="AuthenticateAndAuthorize"/>. Default is
        /// <see cref="LegacyDenialStatusEnum.AlwaysUnauthorized"/>, the 7.0 behavior.
        /// </summary>
        public LegacyDenialStatusEnum LegacyDenialStatus { get; set; } = LegacyDenialStatusEnum.AlwaysUnauthorized;

        /// <summary>
        /// Time a hook may take for one request, in milliseconds, unless the endpoint's <c>Hooks.DecisionTimeoutMs</c>
        /// says otherwise (for the decision hook). Also the time <see cref="TransformResponse"/> may take for one response
        /// and <see cref="TransformEvent"/> for one event. Default is 5000. Minimum is 100. Maximum is 60,000. Values are
        /// clamped.
        /// </summary>
        public int HookTimeoutMs
        {
            get => _HookTimeoutMs;
            set => _HookTimeoutMs = Math.Clamp(value, 100, 60000);
        }

#nullable restore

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
