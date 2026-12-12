#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// How one HTTP request through a gateway listener ended, handed to <see cref="SwitchboardCallbacks.RequestCompleted"/>
    /// once per request after the response finished or failed: proxied requests, requests answered by the decision hook,
    /// requests refused by a policy (IP filter, maintenance, authentication, rate limit, body size, and the rest),
    /// requests that matched no endpoint, CORS preflights Switchboard answered itself, and WebSocket upgrades (after the
    /// tunnel closed). Carries no headers, no bodies, and no query strings (plan D8). <see cref="ClientIp"/> is included for
    /// the application's own records; Switchboard never logs it from here. The properties are init-only so a host can build
    /// a summary in its own tests. Serializes to JSON; <see cref="State"/> is never serialized. Not thread-safe; the
    /// callback owns the instance.
    /// </summary>
    public class GatewayRequestSummary
    {
        #region Public-Members

        /// <summary>
        /// <see cref="ErrorCategory"/> of a request whose client went away before the response was complete.
        /// </summary>
        public const string ClientDisconnectedCategory = "client_disconnected";

        /// <summary>
        /// The request identifier Switchboard assigned (sent to the client and origin as <c>x-sb-request-id</c>). Never null.
        /// </summary>
        public string RequestId { get; init; } = "";

        /// <summary>
        /// The W3C trace ID of the request's spans, as 32 hexadecimal characters, or null when tracing is off or no span
        /// was started for the request.
        /// </summary>
        public string? TraceId { get; init; } = null;

        /// <summary>
        /// Identifier of the HTTP listener that received the request (<c>Listeners.Http[].Id</c>), or null for a gateway with
        /// no listener context.
        /// </summary>
        public string? ListenerId { get; init; } = null;

        /// <summary>
        /// Identifier of the matched endpoint, or null when no endpoint matched.
        /// </summary>
        public string? EndpointId { get; init; } = null;

        /// <summary>
        /// Identifier of the origin that answered (an origin expanded from DNS reports its own identifier, not the
        /// instance's), or of the last origin tried when none answered. Null when no origin was tried.
        /// </summary>
        public string? OriginId { get; init; } = null;

        /// <summary>
        /// HTTP method, upper case (for example <c>GET</c>). Never null.
        /// </summary>
        public string Method { get; init; } = "GET";

        /// <summary>
        /// Path as received, without the query string. Never null.
        /// </summary>
        public string Path { get; init; } = "/";

        /// <summary>
        /// Path as sent to the origin on the last attempt (after <c>RewriteUrls</c>, the decision's <c>RewritePath</c>, and
        /// the origin's URL prefix), without the query string. Null when no request was sent to an origin.
        /// </summary>
        public string? OriginPath { get; init; } = null;

        /// <summary>
        /// Status code sent to the client. 499 when the client went away before a response was started (as in request
        /// history). For gRPC errors Switchboard produced, 200 (the gRPC status is in the trailers). For a WebSocket
        /// upgrade, 101 when the tunnel opened.
        /// </summary>
        public int StatusCode { get; init; } = 0;

        /// <summary>
        /// When the request arrived, UTC.
        /// </summary>
        public DateTime StartedUtc { get; init; } = DateTime.MinValue;

        /// <summary>
        /// Time from arrival to the end of the response, in milliseconds. For a WebSocket upgrade this includes the
        /// tunnel's lifetime (see <see cref="TunnelDurationMs"/>).
        /// </summary>
        public double DurationMs { get; init; } = 0;

        /// <summary>
        /// Time from arrival to the first response byte handed to the client, in milliseconds; equal to
        /// <see cref="DurationMs"/> when the first byte was not noted (for example a response Switchboard produced itself).
        /// </summary>
        public double TimeToFirstByteMs { get; init; } = 0;

        /// <summary>
        /// Request body bytes received from the client (for a WebSocket tunnel, the bytes the client sent through it).
        /// Zero or more.
        /// </summary>
        public long BytesIn { get; init; } = 0;

        /// <summary>
        /// Response body bytes sent to the client (for a WebSocket tunnel, the bytes the origin sent through it). Zero or
        /// more.
        /// </summary>
        public long BytesOut { get; init; } = 0;

        /// <summary>
        /// The resolved client address (after <c>Forwarding.TrustedProxies</c>), or null when unknown. Switchboard never
        /// logs it from here.
        /// </summary>
        public string? ClientIp { get; init; } = null;

        /// <summary>
        /// The authenticated identity (built-in authentication, the legacy callback, or the decision's <c>Identity</c>),
        /// or null when the request was not authenticated.
        /// </summary>
        public string? Identity { get; init; } = null;

        /// <summary>
        /// Who produced the response, as in analytics: <see cref="ResponseSourceEnum.Origin"/>,
        /// <see cref="ResponseSourceEnum.Cache"/>, <see cref="ResponseSourceEnum.Hook"/> (a decision's <c>Respond</c>), or
        /// the policy that answered. A CORS preflight Switchboard answered itself is <see cref="ResponseSourceEnum.Cors"/>
        /// (allowed or not; <see cref="ErrorCategory"/> is set only when it was refused).
        /// </summary>
        public ResponseSourceEnum ResponseSource { get; init; } = ResponseSourceEnum.Origin;

        /// <summary>
        /// Why Switchboard answered or ended the request itself, or null when an origin, the cache, or the decision hook's
        /// <c>Respond</c> answered it. Values are the <c>policy</c> label values of
        /// <c>switchboard_gateway_rejections_total</c> (<see cref="Switchboard.Core.Telemetry.TelemetryLabels.Policy"/>:
        /// <c>no_route</c>, <c>ip_filter</c>, <c>maintenance</c>, <c>auth</c>, <c>rate_limit</c>, <c>body_too_large</c>,
        /// <c>timeout</c>, <c>no_origin</c>, <c>relay_failed</c>, <c>hook_error</c>, <c>hook_timeout</c>,
        /// <c>cors_preflight_rejected</c>, <c>exception</c>, <c>request_body_rejected</c> (7.3.0), and the rest), plus
        /// <see cref="ClientDisconnectedCategory"/>.
        /// A status an origin sent (for example its own 500) is not an error category.
        /// </summary>
        public string? ErrorCategory { get; init; } = null;

        /// <summary>
        /// True when the request asked for a WebSocket upgrade.
        /// </summary>
        public bool IsWebSocket { get; init; } = false;

        /// <summary>
        /// How long the WebSocket tunnel was open, from the origin's 101 to the close, in milliseconds. Null when no tunnel
        /// opened.
        /// </summary>
        public double? TunnelDurationMs { get; init; } = null;

        /// <summary>
        /// The history tags of the decision the hook returned for this request (<c>GatewayDecision.HistoryTags</c>), whether
        /// or not request history records it. Null when no decision hook ran or the decision set none.
        /// </summary>
        public IReadOnlyDictionary<string, string>? HistoryTags { get; init; } = null;

        /// <summary>
        /// For a request whose decision asked for a request body filter (<c>GatewayDecision.RequestBodyFilterMode</c>, added
        /// in 7.3.0), how many bytes of the filter's output reached the origin before the outcome, so an audit trail can tell
        /// a body refused before the origin was contacted (0) from one refused part way through. For a body already in memory
        /// it is the filtered length once the request was sent, else 0. Null when no filter ran.
        /// </summary>
        public long? RequestBodyBytesForwarded { get; init; } = null;

        /// <summary>
        /// The opaque state of the decision the hook returned for this request (<c>GatewayDecision.State</c>), handed back
        /// unchanged (plan D6). Null when no decision hook ran or the decision set none. Never serialized.
        /// </summary>
        [JsonIgnore]
        public object? State { get; init; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public GatewayRequestSummary()
        {
        }

        #endregion
    }
}
