#nullable enable

namespace Switchboard.Core.Services
{
    using System;

    /// <summary>
    /// Per-request retry bookkeeping shared between the retry loop and each proxy attempt.
    /// Not thread-safe; used by one request at a time.
    /// </summary>
    internal class ProxyAttemptState
    {
        #region Public-Members

        /// <summary>
        /// The response rule (7.4.0) whose <c>Forward</c> action matched the last attempt's response: the caller sends the
        /// request once more, to the rule's origin. Null otherwise.
        /// </summary>
        public Switchboard.Core.Policies.ResponseRule? PendingForward { get; set; } = null;

        /// <summary>
        /// Zero-based position of <see cref="PendingForward"/> in the endpoint's rules.
        /// </summary>
        public int PendingForwardIndex { get; set; } = -1;

        /// <summary>
        /// The status of the origin response that <see cref="PendingForward"/> intercepted.
        /// </summary>
        public int PendingForwardOriginStatus { get; set; } = 0;

        /// <summary>
        /// True while the request is sent to a response rule's forward origin (7.4.0): no response rule is applied, nothing
        /// is learned for affinity, and the response is not stored in the cache.
        /// </summary>
        public bool Forwarded { get; set; } = false;

        /// <summary>
        /// The path and query a forward sends instead of the endpoint's own (the rule's <c>Forward.Path</c>); null keeps
        /// the path and query of the first attempt.
        /// </summary>
        public string? ForwardPathAndQuery { get; set; } = null;

        /// <summary>
        /// Reserves a retry against the retry budget; returns false when the budget is exhausted.
        /// </summary>
        public Func<bool> TryReserveRetry { get; set; } = () => true;

        /// <summary>
        /// True when the previous attempt already reserved the next retry.
        /// </summary>
        public bool RetryReserved { get; set; } = false;

        /// <summary>
        /// Delay requested by an upstream Retry-After header, in milliseconds.
        /// </summary>
        public int RetryAfterMs { get; set; } = 0;

        /// <summary>
        /// Phase that timed out on the last attempt (connect, response_headers, idle), or null.
        /// </summary>
        public string? TimeoutPhase { get; set; } = null;

        /// <summary>
        /// True when the last failed attempt never delivered the request to the origin: the connection, DNS
        /// lookup, or TLS handshake failed (or timed out) before any of the request was written. Such an attempt
        /// is safe to retry on another origin for every method, including POST. Reset before each attempt.
        /// </summary>
        public bool RequestNotSent { get; set; } = false;

        /// <summary>
        /// The last attempt's streamed request body, or null when the body was buffered (or absent). Tells whether
        /// the attempt failed because the body passed the endpoint's size limit.
        /// </summary>
        public Switchboard.Core.Policies.ClientBodyContent? RequestBody { get; set; } = null;

        /// <summary>
        /// Reads and discards the rest of the client's body while the response is sent and shortly after (7.6.1: the response
        /// came before the body ended); null otherwise.
        /// </summary>
        public RequestBodyLinger? Linger { get; set; } = null;

        /// <summary>
        /// The origin's error status (500, 502, 503, 504) on an attempt that was not relayed because a stale entry
        /// will be served instead (stale-if-error); 0 otherwise.
        /// </summary>
        public int StaleOnErrorStatus { get; set; } = 0;

        /// <summary>
        /// The client's Content-Encoding codings, in the order applied, when the body is decoded before forwarding
        /// (<c>Compression.DecompressRequests</c>); null otherwise.
        /// </summary>
        public System.Collections.Generic.List<Switchboard.Core.Policies.CompressionEncodingEnum>? RequestCodings { get; set; } = null;

        /// <summary>
        /// The decoded body of a buffered compressed request, sent in place of the client's bytes; null otherwise.
        /// </summary>
        public byte[]? DecodedRequestBody { get; set; } = null;

        /// <summary>
        /// A request body without a length that was read in full for the decision hook
        /// (<c>Hooks.DecisionBodyBufferUnknownLength</c>, 7.2.0): sent from memory in place of the client's chunked body,
        /// on every attempt. Null otherwise.
        /// </summary>
        public byte[]? HookRequestBody { get; set; } = null;

        /// <summary>
        /// The bytes already read of a request body without a length that was not read in full for the decision hook
        /// (over the limit or the hook buffer budget, 7.2.0): sent first, byte for byte, before the rest of the client's
        /// body. Null otherwise.
        /// </summary>
        public byte[]? HookRequestPrefix { get; set; } = null;

        /// <summary>
        /// The hook buffer reservation of the request body read for the decision hook (7.2.0), released when the request
        /// ends; null when nothing was reserved.
        /// </summary>
        public HookBufferLease? DecisionBodyLease { get; set; } = null;

        /// <summary>
        /// The output of the request body filter over a body already in memory (plan item SB-12, 7.3.0): sent in place of
        /// the client's body on every attempt. Null otherwise.
        /// </summary>
        public byte[]? FilteredRequestBody { get; set; } = null;

        /// <summary>
        /// Value of a Set-Cookie header to add for cookie affinity, or null.
        /// </summary>
        public string? AffinityCookie { get; set; } = null;

        /// <summary>
        /// Rate-limit decision whose headers are added to the response, or null.
        /// </summary>
        public Switchboard.Core.Policies.RateLimitDecision? RateLimit { get; set; } = null;

        /// <summary>
        /// The request's response cache state; null when the endpoint does not cache or the method is not GET or HEAD.
        /// </summary>
        public CacheRequestState? Cache { get; set; } = null;

        /// <summary>
        /// The request's learned affinity key (<c>Affinity.LearnFromResponseHeader</c>), or null when the endpoint does
        /// not learn affinity or the request carries no key. Never logged.
        /// </summary>
        public string? LearnedKey { get; set; } = null;

        /// <summary>
        /// The origin a learned affinity entry routed this request to (a hit, whose TTL was refreshed), or null.
        /// </summary>
        public string? LearnedHitOrigin { get; set; } = null;

        #endregion
    }
}
