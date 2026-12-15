#nullable enable

namespace Switchboard.Core.Telemetry
{
    /// <summary>
    /// Bounded label values used by Switchboard metrics and span attributes. Every value a label can take is
    /// listed here so dashboards and alerts can rely on a fixed vocabulary; raw client data (keys, addresses,
    /// paths) never becomes a label value.
    /// </summary>
    public static class TelemetryLabels
    {
        #region Rejection-Policies

        /// <summary>
        /// Values of the <c>policy</c> label on <c>switchboard_gateway_rejections_total</c>: the gateway policy or
        /// condition that produced a response without (or instead of) a proxied origin response.
        /// </summary>
        public static class Policy
        {
            /// <summary>No endpoint route matches the request path and method.</summary>
            public const string NoRoute = "no_route";
            /// <summary>A route matches the path, but no endpoint with that route accepts the request's host.</summary>
            public const string HostMismatch = "host_mismatch";
            /// <summary>A route and host match, but the endpoint's match conditions (predicates) reject the request.</summary>
            public const string PredicateMismatch = "predicate_mismatch";
            /// <summary>The endpoint's IP filter denied the client address.</summary>
            public const string IpFilter = "ip_filter";
            /// <summary>The endpoint is in maintenance mode.</summary>
            public const string Maintenance = "maintenance";
            /// <summary>The endpoint blocks HTTP/1.0 requests.</summary>
            public const string Http10Blocked = "http10_blocked";
            /// <summary>Authentication or authorization (built-in or callback) failed.</summary>
            public const string Auth = "auth";
            /// <summary>The endpoint's per-client rate limit was exceeded.</summary>
            public const string RateLimit = "rate_limit";
            /// <summary>The request body exceeds the endpoint's maximum request body size.</summary>
            public const string BodyTooLarge = "body_too_large";
            /// <summary>A compressed request body could not be decoded (<c>Compression.DecompressRequests</c>).</summary>
            public const string BadContentEncoding = "bad_content_encoding";
            /// <summary>A pinning rule with the Reject fallback requires an origin that is unavailable.</summary>
            public const string PinnedUnavailable = "pinned_unavailable";
            /// <summary>The selected origin's active+pending request threshold was exceeded.</summary>
            public const string OriginCapacity = "origin_capacity";
            /// <summary>Every attempt timed out (connect, response headers, or idle before the response started).</summary>
            public const string Timeout = "timeout";
            /// <summary>No origin was available, or every attempt failed without a usable response.</summary>
            public const string NoOrigin = "no_origin";
            /// <summary>A streaming origin response failed before any byte reached the client.</summary>
            public const string RelayFailed = "relay_failed";
            /// <summary>A WebSocket upgrade arrived on a connection that cannot be tunneled (HTTP/2 or HTTP/3).</summary>
            public const string UpgradeUnsupported = "upgrade_unsupported";
            /// <summary>A CORS preflight was answered without permitting the requesting origin.</summary>
            public const string CorsPreflightRejected = "cors_preflight_rejected";
            /// <summary>An unexpected exception produced a 500.</summary>
            public const string Exception = "exception";
            /// <summary>A request with Cache-Control: only-if-cached found no fresh cache entry (504).</summary>
            public const string NotCached = "not_cached";
            /// <summary>The decision hook answered the request (<c>GatewayDecision.Respond</c>).</summary>
            public const string HookRespond = "hook_respond";
            /// <summary>The decision hook threw, returned no decision, or returned an invalid one, or a response or event
            /// transform threw or left an invalid result before the response started (500).</summary>
            public const string HookError = "hook_error";
            /// <summary>The decision hook, or a response or event transform before the response started, did not finish
            /// within its timeout (504).</summary>
            public const string HookTimeout = "hook_timeout";
            /// <summary>The endpoint names a hook key that this process has not registered (503).</summary>
            public const string HookNotRegistered = "hook_not_registered";
            /// <summary>A response or server-sent event that a response transform needed in memory had no length or was
            /// over <c>ResponseBufferLimitBytes</c> (502).</summary>
            public const string ResponseUnbufferable = "response_unbufferable";
            /// <summary>The learned affinity store could not be read and the endpoint's
            /// <c>Affinity.LearnedOnStoreFailure</c> is <c>Reject503</c>, for a request carrying a learned key (503, 7.2.0).</summary>
            public const string AffinityStoreUnavailable = "affinity_store_unavailable";
            /// <summary>A request body filter rejected the body (<c>GatewayRequestBodyRejectedException</c>); the client got the
            /// filter's response, or its connection was aborted when the response had already started (7.3.0).</summary>
            public const string RequestBodyRejected = "request_body_rejected";
            /// <summary>A response rule's <c>Forward</c> could not be completed: the origin it names is missing or unavailable,
            /// or it gave no response (502, 7.4.0).</summary>
            public const string ResponseRuleForwardFailed = "response_rule_forward_failed";
            /// <summary>A redirect location could not be built from its template and the request (for example a host part
            /// that does not expand to a host name); 500 (7.4.0).</summary>
            public const string RedirectInvalid = "redirect_invalid";
        }

        #endregion

        #region Auth-Failure-Reasons

        /// <summary>
        /// Values of the <c>reason</c> label on <c>switchboard_auth_failures_total</c>.
        /// </summary>
        public static class AuthReason
        {
            /// <summary>No API key or bearer token was presented.</summary>
            public const string Missing = "missing";
            /// <summary>The API key is not recognized, or the token is otherwise invalid.</summary>
            public const string Invalid = "invalid";
            /// <summary>The API key matches a deactivated key or credential.</summary>
            public const string Inactive = "inactive";
            /// <summary>The token (or the credential behind an API key) has expired.</summary>
            public const string Expired = "expired";
            /// <summary>The token's not-before time is in the future.</summary>
            public const string NotYetValid = "not_yet_valid";
            /// <summary>The token signature, signing key, or algorithm is not accepted.</summary>
            public const string Signature = "signature";
            /// <summary>The token is not a well-formed JWT.</summary>
            public const string Malformed = "malformed";
            /// <summary>The token issuer is not accepted.</summary>
            public const string Issuer = "issuer";
            /// <summary>The token audience is not accepted.</summary>
            public const string Audience = "audience";
            /// <summary>The token lacks a required claim, or the claim has the wrong value.</summary>
            public const string Claim = "claim";
            /// <summary>The credential is valid but not scoped to this endpoint.</summary>
            public const string EndpointNotAllowed = "endpoint_not_allowed";
            /// <summary>The forward authentication service answered with a status other than 2xx, which was relayed (7.4.0).</summary>
            public const string Denied = "denied";
            /// <summary>The forward authentication service could not be reached (answered 503; 7.4.0).</summary>
            public const string Unavailable = "unavailable";
            /// <summary>The forward authentication service did not answer in time (answered 504; 7.4.0).</summary>
            public const string Timeout = "timeout";
        }

        #endregion

        #region Forward-Auth-Outcomes

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_forward_auth_total</c> and
        /// <c>switchboard_forward_auth_duration_seconds</c> (7.4.0).
        /// </summary>
        public static class ForwardAuthOutcome
        {
            /// <summary>The service answered 2xx.</summary>
            public const string Allowed = "allowed";
            /// <summary>A cached 2xx was reused; no subrequest was sent (counter only).</summary>
            public const string Cached = "cached";
            /// <summary>The service answered with another status, which was relayed to the client.</summary>
            public const string Denied = "denied";
            /// <summary>The subrequest timed out.</summary>
            public const string Timeout = "timeout";
            /// <summary>The service could not be reached.</summary>
            public const string Unavailable = "unavailable";
        }

        #endregion

        #region Health-Check-Reasons

        /// <summary>
        /// Values of the <c>reason</c> label on <c>switchboard_origin_health_checks_total</c>.
        /// </summary>
        public static class HealthReason
        {
            /// <summary>The probe succeeded.</summary>
            public const string None = "none";
            /// <summary>The status code is not in the expected set (or not 2xx).</summary>
            public const string StatusMismatch = "status_mismatch";
            /// <summary>A 3xx status was returned and redirects are not followed or expected.</summary>
            public const string Redirect = "redirect";
            /// <summary>The response body does not contain the expected text.</summary>
            public const string BodyMismatch = "body_mismatch";
            /// <summary>The probe timed out.</summary>
            public const string Timeout = "timeout";
            /// <summary>The origin hostname could not be resolved.</summary>
            public const string DnsError = "dns_error";
            /// <summary>The TLS handshake failed.</summary>
            public const string TlsError = "tls_error";
            /// <summary>The connection was refused, reset, or failed mid-response.</summary>
            public const string ConnectionError = "connection_error";
            /// <summary>Any other failure.</summary>
            public const string Error = "error";
        }

        #endregion

        #region WebSocket-Results

        /// <summary>
        /// Values of the <c>result</c> label on <c>switchboard_websocket_connections_total</c>.
        /// </summary>
        public static class WebSocketResult
        {
            /// <summary>The origin accepted the upgrade (101) and the tunnel opened.</summary>
            public const string Upgraded = "upgraded";
            /// <summary>The origin answered the upgrade with a non-101 response, which was relayed.</summary>
            public const string RejectedByOrigin = "rejected_by_origin";
            /// <summary>Every attempt failed (connect, handshake, or timeout) or the connection cannot be tunneled.</summary>
            public const string Error = "error";
            /// <summary>A gateway policy (IP filter, auth, rate limit, maintenance, pinning, ...) denied the upgrade.</summary>
            public const string PolicyDenied = "policy_denied";
        }

        #endregion

        #region Affinity-Results

        /// <summary>
        /// Values of the <c>result</c> label on <c>switchboard_cache_requests_total</c>, also sent to clients in the
        /// <c>X-Cache</c> header (uppercased).
        /// </summary>
        public static class CacheResult
        {
            /// <summary>Answered from a fresh cache entry.</summary>
            public const string Hit = "hit";
            /// <summary>No usable entry; the origin answered.</summary>
            public const string Miss = "miss";
            /// <summary>A stale entry the origin confirmed with 304 Not Modified.</summary>
            public const string Revalidated = "revalidated";
            /// <summary>A stale entry was served (stale-while-revalidate or stale-if-error).</summary>
            public const string Stale = "stale";
            /// <summary>Not eligible for the cache (method, request no-store, authentication), so the origin answered.</summary>
            public const string Bypass = "bypass";
            /// <summary>only-if-cached with no fresh entry: 504 without asking the origin.</summary>
            public const string Unavailable = "unavailable";
        }

        /// <summary>
        /// Values of the <c>result</c> label on <c>switchboard_acme_renewals_total</c>.
        /// </summary>
        public static class AcmeResult
        {
            /// <summary>A certificate was obtained and is being served.</summary>
            public const string Success = "success";
            /// <summary>The attempt failed; the previous certificate is still served.</summary>
            public const string Failure = "failure";
        }

        /// <summary>
        /// Values of the <c>result</c> label on <c>switchboard_tls_certificate_selections_total</c> (7.4.0).
        /// </summary>
        public static class TlsSelection
        {
            /// <summary>A stored certificate for the exact name (a cache hit).</summary>
            public const string Exact = "exact";
            /// <summary>A stored wildcard certificate (a cache hit).</summary>
            public const string Wildcard = "wildcard";
            /// <summary>A certificate obtained on demand during the handshake.</summary>
            public const string OnDemand = "on_demand";
            /// <summary>The listener's own certificate (ACME, PFX, or default).</summary>
            public const string Default = "default";
        }

        /// <summary>
        /// Values of the <c>result</c> label on <c>switchboard_tls_on_demand_total</c> (7.4.0).
        /// </summary>
        public static class TlsOnDemand
        {
            /// <summary>A certificate was issued and stored.</summary>
            public const string Issued = "issued";
            /// <summary>A gate refused the name.</summary>
            public const string Refused = "refused";
            /// <summary>The name was refused or failed recently (negative cache).</summary>
            public const string NegativeCache = "negative_cache";
            /// <summary>This minute's issuance allowance was used up.</summary>
            public const string RateLimited = "rate_limited";
            /// <summary>Issuance failed.</summary>
            public const string Failed = "failed";
            /// <summary>The handshake stopped waiting (issuance may finish in the background).</summary>
            public const string Timeout = "timeout";
            /// <summary>Certificates.MaxCertificates is reached and nothing can be evicted.</summary>
            public const string LimitReached = "limit_reached";
        }

        /// <summary>
        /// Values of the <c>reason</c> label on <c>switchboard_compression_skipped_total</c>: why an endpoint with
        /// compression enabled relayed a response uncompressed.
        /// </summary>
        public static class CompressionSkip
        {
            /// <summary>The client's Accept-Encoding allows none of the endpoint's encodings.</summary>
            public const string NotAccepted = "not_accepted";
            /// <summary>The content type is not in the endpoint's compressible list.</summary>
            public const string ContentType = "content_type";
            /// <summary>The buffered body is smaller than MinSizeBytes.</summary>
            public const string TooSmall = "too_small";
            /// <summary>The origin already set Content-Encoding.</summary>
            public const string AlreadyEncoded = "already_encoded";
            /// <summary>The origin sent Cache-Control: no-transform.</summary>
            public const string NoTransform = "no_transform";
            /// <summary>A chunked response, and CompressStreaming is off.</summary>
            public const string Streaming = "streaming";
            /// <summary>A server-sent events response, which is never compressed.</summary>
            public const string EventStream = "event_stream";
            /// <summary>A gRPC response, which is never compressed (gRPC compresses messages itself).</summary>
            public const string Grpc = "grpc";
            /// <summary>A partial-content (206 or Content-Range) response.</summary>
            public const string Range = "range";
            /// <summary>A response without a body (HEAD, 1xx, 204, 304).</summary>
            public const string NoBody = "no_body";
        }

        /// <summary>
        /// Values of the <c>result</c> label on <c>switchboard_affinity_cookie_total</c>.
        /// </summary>
        public static class AffinityResult
        {
            /// <summary>A valid cookie routed the request to its origin.</summary>
            public const string Hit = "hit";
            /// <summary>No affinity cookie was presented.</summary>
            public const string Miss = "miss";
            /// <summary>A valid cookie named an origin that is no longer selectable; another origin was chosen.</summary>
            public const string Stale = "stale";
            /// <summary>A cookie was presented but its signature (or endpoint binding) did not verify.</summary>
            public const string InvalidSignature = "invalid_signature";
            /// <summary>A Set-Cookie binding the client to an origin was issued.</summary>
            public const string Issued = "issued";
        }

        #endregion

        #region Route-No-Match-Reasons

        /// <summary>
        /// Values of the <c>reason</c> label on <c>switchboard_route_no_match_total</c>.
        /// </summary>
        public static class NoMatchReason
        {
            /// <summary>No endpoint has a route for the path and method.</summary>
            public const string Path = "path";
            /// <summary>A route matches, but no endpoint with that route accepts the request's host.</summary>
            public const string Host = "host";
            /// <summary>A route and host match, but the match conditions reject the request.</summary>
            public const string Predicate = "predicate";
        }

        #endregion

        #region CORS-Results

        /// <summary>
        /// Values of the <c>result</c> label on <c>switchboard_cors_preflights_total</c>.
        /// </summary>
        public static class CorsResult
        {
            /// <summary>The preflight's origin is permitted.</summary>
            public const string Allowed = "allowed";
            /// <summary>The preflight's origin is not permitted.</summary>
            public const string Rejected = "rejected";
        }

        #endregion

        #region Login-Results

        /// <summary>
        /// Values of the <c>result</c> label on <c>switchboard_management_logins_total</c>.
        /// </summary>
        public static class LoginResult
        {
            /// <summary>Signed in; a session was created.</summary>
            public const string Success = "success";
            /// <summary>Unknown user, wrong password, or no password set (indistinguishable to the caller).</summary>
            public const string Failure = "failure";
            /// <summary>The password was correct but the user is inactive.</summary>
            public const string Inactive = "inactive";
            /// <summary>Rejected with 429 because too many attempts failed recently.</summary>
            public const string Throttled = "throttled";
            /// <summary>The request body was missing or incomplete.</summary>
            public const string BadRequest = "bad_request";
        }

        #endregion

        #region Origin-Wait-Outcomes

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_origin_waits_total</c> and
        /// <c>switchboard_origin_wait_duration_seconds</c> (hold-until-available, <c>RetryPolicy.WaitForOriginMs</c>, 7.4.0).
        /// </summary>
        public static class OriginWaitOutcome
        {
            /// <summary>An origin became available within the wait; the request went on to it.</summary>
            public const string Available = "available";
            /// <summary>No origin became available within the wait; the request was answered with the usual 502 or 503.</summary>
            public const string Timeout = "timeout";
            /// <summary>The client went away while the request waited.</summary>
            public const string ClientDisconnected = "client_disconnected";
        }

        #endregion

        #region History-Outcomes

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_history_records_total</c>.
        /// </summary>
        public static class HistoryOutcome
        {
            /// <summary>The record was written to the database.</summary>
            public const string Written = "written";
            /// <summary>Not recorded: the request fell outside the endpoint's History.SampleRate.</summary>
            public const string SampledOut = "sampled_out";
            /// <summary>Not recorded: History.Enabled is false for the endpoint.</summary>
            public const string Disabled = "disabled";
            /// <summary>Not recorded: the write queue was full, or the database write failed.</summary>
            public const string Dropped = "dropped";
        }

        #endregion
    }
}
