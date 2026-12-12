#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Instruments shared by every hook the embedding application registers (<see cref="SwitchboardCallbacks"/>):
    /// <c>switchboard_hook_invocations_total</c> (<c>hook</c>, <c>outcome</c>), <c>switchboard_hook_duration_seconds</c>
    /// (<c>hook</c>), <c>switchboard_hook_errors_total</c> (<c>hook</c>, <c>reason</c>), and one child span per invocation
    /// named <c>hook {name}</c> (<c>hook decision</c>, <c>hook tcp_session</c>, <c>hook websocket</c>, <c>hook chunk</c>,
    /// <c>hook request_body</c>). Uses the process-wide
    /// <see cref="SwitchboardTelemetry.Meter"/> and <see cref="SwitchboardTelemetry.ActivitySource"/>. Labels are the hook
    /// name, outcome, and reason only; request IDs, identities, tenants, handler keys, hook state, headers, bodies, and
    /// addresses never become labels or span attributes. Completion callbacks (<see cref="SwitchboardCallbacks.RequestCompleted"/>,
    /// <see cref="SwitchboardCallbacks.TcpSessionCompleted"/>) are counted here too, without spans (they run off the request
    /// path, after its spans ended), and summaries the full completion queue dropped are counted on
    /// <c>switchboard_completion_dropped_total</c> (<c>kind</c>). Recording is best-effort and never throws. Thread-safe.
    /// </summary>
    public static class HookTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Values of the <c>hook</c> label.
        /// </summary>
        public static class HookName
        {
            /// <summary>The decision hook (<see cref="SwitchboardCallbacks.DecideRequest"/>); one invocation per decided request.</summary>
            public const string Decision = "decision";
            /// <summary>A TCP session handler (<c>TcpEndpoint.Handler</c>); one invocation per handled connection.</summary>
            public const string TcpSession = "tcp_session";
            /// <summary>A WebSocket interceptor (<see cref="SwitchboardCallbacks.WebSocketInterceptors"/>), once per message.</summary>
            public const string WebSocket = "websocket";
            /// <summary>The response transform (<see cref="SwitchboardCallbacks.TransformResponse"/>); one invocation per transformed response.</summary>
            public const string Response = "response";
            /// <summary>The event transform (<see cref="SwitchboardCallbacks.TransformEvent"/>); one invocation per server-sent event.</summary>
            public const string Event = "event";
            /// <summary>The chunk transform (<see cref="SwitchboardCallbacks.TransformChunk"/>, 7.2.0); one invocation per chunk or line.</summary>
            public const string Chunk = "chunk";
            /// <summary>A request body filter (<see cref="SwitchboardCallbacks.RequestBodyFilters"/>, 7.3.0); one invocation per filtered body.</summary>
            public const string RequestBody = "request_body";
            /// <summary>The request completion callback (<see cref="SwitchboardCallbacks.RequestCompleted"/>); one invocation per delivered summary.</summary>
            public const string RequestCompleted = "request_completed";
            /// <summary>The TCP session completion callback (<see cref="SwitchboardCallbacks.TcpSessionCompleted"/>); one invocation per delivered summary.</summary>
            public const string TcpSessionCompleted = "tcp_session_completed";
        }

        /// <summary>
        /// Values of the <c>kind</c> label on <c>switchboard_completion_dropped_total</c>.
        /// </summary>
        public static class CompletionKind
        {
            /// <summary>A <see cref="GatewayRequestSummary"/>.</summary>
            public const string Request = "request";
            /// <summary>A <see cref="TcpSessionSummary"/>.</summary>
            public const string TcpSession = "tcp_session";
        }

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_hook_invocations_total</c>.
        /// </summary>
        public static class Outcome
        {
            /// <summary>The decision let the request through (<c>GatewayDecision.Continue</c>).</summary>
            public const string Continue = "continue";
            /// <summary>The decision answered the request (<c>GatewayDecision.Respond</c>).</summary>
            public const string Respond = "respond";
            /// <summary>A TCP session handler or a completion callback returned normally.</summary>
            public const string Ok = "ok";
            /// <summary>A WebSocket interceptor forwarded the message unchanged, an event transform forwarded the event (changed or not), or a chunk transform forwarded the chunk unchanged.</summary>
            public const string Forward = "forward";
            /// <summary>A WebSocket interceptor forwarded a replacement payload.</summary>
            public const string Replace = "replace";
            /// <summary>A WebSocket interceptor dropped the message, or an event or chunk transform dropped the event or chunk.</summary>
            public const string Drop = "drop";
            /// <summary>A WebSocket interceptor answered the side the message came from.</summary>
            public const string Reply = "reply";
            /// <summary>A WebSocket interceptor closed the connection.</summary>
            public const string Close = "close";
            /// <summary>The hook threw, returned nothing, or returned an invalid decision.</summary>
            public const string Error = "error";
            /// <summary>The hook did not finish within its timeout (decision hook, WebSocket interceptors, response and event transforms).</summary>
            public const string Timeout = "timeout";
            /// <summary>The client went away while the decision hook ran; the request ended as a client disconnect (499),
            /// not a hook error.</summary>
            public const string Cancelled = "cancelled";
            /// <summary>Configuration names a key the process has no handler for; no hook ran.</summary>
            public const string NotRegistered = "not_registered";
            /// <summary>The response transform ran and the response was sent with its changes, or a chunk transform replaced the chunk.</summary>
            public const string Transform = "transform";
            /// <summary>The response could not be buffered for the transform and was answered with 502
            /// (<c>OnUnbufferableResponse</c> <c>Fail502</c>); no hook ran.</summary>
            public const string Unbufferable = "unbufferable";
            /// <summary>A request body filter passed the whole body (7.3.0).</summary>
            public const string Pass = "pass";
            /// <summary>A request body filter rejected the body (<see cref="GatewayRequestBodyRejectedException"/>, 7.3.0).</summary>
            public const string Reject = "reject";
        }

        /// <summary>
        /// Values of the <c>reason</c> label on <c>switchboard_hook_errors_total</c>.
        /// </summary>
        public static class Reason
        {
            /// <summary>The hook, or the factory that creates it, threw an exception or returned null.</summary>
            public const string Exception = "exception";
            /// <summary>The hook did not finish within its timeout.</summary>
            public const string Timeout = "timeout";
            /// <summary>The decision hook returned null or a decision that failed validation.</summary>
            public const string InvalidDecision = "invalid_decision";
            /// <summary>Configuration names a key the process has no handler for, so the hook could not run (D2).</summary>
            public const string NotRegistered = "not_registered";
            /// <summary>A WebSocket interceptor factory returned null, or an interceptor returned a null verdict.</summary>
            public const string InvalidVerdict = "invalid_verdict";
            /// <summary>The client went away while the hook ran.</summary>
            public const string Cancelled = "cancelled";
            /// <summary>The response transform left a status, headers, or body that failed validation, or the event
            /// transform an event that failed validation.</summary>
            public const string InvalidResponse = "invalid_response";
            /// <summary>A server-sent event was larger than <c>ResponseBufferLimitBytes</c>; the stream failed.</summary>
            public const string EventTooLarge = "event_too_large";
            /// <summary>A line of a <c>Stream</c> body (<c>Lines</c> framing), or an item a chunk transform emitted, was larger
            /// than the stream item limit; the stream failed (7.2.0).</summary>
            public const string ItemTooLarge = "item_too_large";
            /// <summary>A request body filter in <c>Inspect</c> mode returned more or fewer bytes than it read (7.3.0).</summary>
            public const string InvalidLength = "invalid_length";
        }

        #endregion

        #region Private-Members

        private static readonly Counter<long> _InvocationsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_hook_invocations_total", "{invocation}", "Hook invocations, by hook (decision, tcp_session, websocket, response, event, chunk, request_body, request_completed, tcp_session_completed) and outcome (continue, respond, ok, forward, replace, drop, reply, close, transform, unbufferable, pass, reject, error, timeout, cancelled, not_registered).");
        private static readonly Histogram<double> _DurationSeconds = SwitchboardTelemetry.Meter.CreateHistogram<double>(
            "switchboard_hook_duration_seconds", "s", "Time spent in a hook in seconds, by hook. TCP session handlers are not recorded here; their sessions are on switchboard_tcp_connection_duration_seconds.");
        private static readonly Counter<long> _ErrorsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_hook_errors_total", "{error}", "Hook failures that ended a request, a stream, or a connection (fail closed), by hook and reason (exception, timeout, invalid_decision, invalid_verdict, invalid_response, invalid_length, event_too_large, item_too_large, not_registered, cancelled). A completion callback that throws is counted here; its summary is not retried.");
        private static readonly Counter<long> _CompletionDroppedTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_completion_dropped_total", "{summary}", "Completion summaries dropped instead of being handed to the embedding application's callback, by kind (request, tcp_session): the completion queue was full, or the daemon had stopped.");

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the internal span for one hook invocation, named <c>hook {hook}</c> (for example <c>hook decision</c>),
        /// as a child of the current span.
        /// </summary>
        /// <param name="hook">Hook name; see <see cref="HookName"/>.</param>
        /// <param name="endpoint">Endpoint identifier, or null for a request that matched none.</param>
        /// <returns>The span, or null when nobody listens or tracing fails.</returns>
        public static Activity? Start(string hook, string? endpoint)
        {
            return Start(hook, endpoint, default);
        }

        /// <summary>
        /// Start the internal span for one hook invocation, named <c>hook {hook}</c> (for example <c>hook tcp_session</c>),
        /// as a child of an explicit parent context.
        /// </summary>
        /// <param name="hook">Hook name; see <see cref="HookName"/>.</param>
        /// <param name="endpoint">Endpoint identifier, or null for a request that matched none.</param>
        /// <param name="parent">Parent span context; default starts the span under <see cref="Activity.Current"/>.</param>
        /// <returns>The span, or null when nobody listens or tracing fails.</returns>
        public static Activity? Start(string hook, string? endpoint, ActivityContext parent)
        {
            try
            {
                Activity? activity = parent == default
                    ? SwitchboardTelemetry.ActivitySource.StartActivity("hook " + hook, ActivityKind.Internal)
                    : SwitchboardTelemetry.ActivitySource.StartActivity("hook " + hook, ActivityKind.Internal, parent);
                if (activity != null)
                {
                    activity.SetTag("switchboard.hook", hook);
                    activity.SetTag("switchboard.endpoint", endpoint ?? "none");
                }
                return activity;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Record the end of a hook invocation: the invocation counter, the latency histogram (unless
        /// <paramref name="seconds"/> is negative), the error counter when <paramref name="errorReason"/> is set, and the
        /// span status (Ok when <paramref name="errorReason"/> is null, Error otherwise). Disposes the span.
        /// </summary>
        /// <param name="activity">Span from <see cref="Start(string, string)"/>; may be null.</param>
        /// <param name="hook">Hook name; see <see cref="HookName"/>.</param>
        /// <param name="outcome">Outcome; see <see cref="Outcome"/>.</param>
        /// <param name="seconds">Time spent in the hook in seconds; negative when no hook ran or the hook's time is not recorded.</param>
        /// <param name="errorReason">Error reason; see <see cref="Reason"/>. Null when the hook succeeded.</param>
        public static void End(Activity? activity, string hook, string outcome, double seconds, string? errorReason)
        {
            try
            {
                KeyValuePair<string, object?> hookTag = new KeyValuePair<string, object?>("hook", hook);
                _InvocationsTotal.Add(1, hookTag, new KeyValuePair<string, object?>("outcome", outcome));
                if (seconds >= 0) _DurationSeconds.Record(seconds, hookTag);
                if (errorReason != null) _ErrorsTotal.Add(1, hookTag, new KeyValuePair<string, object?>("reason", errorReason));
                if (activity != null)
                {
                    activity.SetTag("switchboard.hook.outcome", outcome);
                    if (errorReason == null) activity.SetStatus(ActivityStatusCode.Ok);
                    else activity.SetStatus(ActivityStatusCode.Error, errorReason);
                    activity.Dispose();
                }
            }
            catch (Exception)
            {
                // Instrumentation never affects traffic.
            }
        }

        /// <summary>
        /// Count one completion summary that was dropped (queue full, or the daemon stopped) on
        /// <c>switchboard_completion_dropped_total</c>.
        /// </summary>
        /// <param name="kind">Summary kind; see <see cref="CompletionKind"/>.</param>
        public static void RecordCompletionDropped(string kind)
        {
            try
            {
                _CompletionDroppedTotal.Add(1, new KeyValuePair<string, object?>("kind", kind));
            }
            catch (Exception)
            {
                // Instrumentation never affects traffic.
            }
        }

        #endregion
    }
}
