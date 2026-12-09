#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Instruments for the hooks the embedding application registers (<see cref="SwitchboardCallbacks"/>): invocations by
    /// outcome, latency, and errors by reason, plus one child span per invocation named <c>hook {name}</c>. Uses the
    /// process-wide <see cref="SwitchboardTelemetry.Meter"/> and <see cref="SwitchboardTelemetry.ActivitySource"/>. Labels
    /// are the hook name, outcome, and reason only; request IDs, identities, tenants, handler keys, hook state, headers,
    /// bodies, and addresses never become labels or span attributes. Recording is best-effort and never throws.
    /// Thread-safe.
    /// </summary>
    public static class HookTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Values of the <c>hook</c> label.
        /// </summary>
        public static class HookName
        {
            /// <summary>The decision hook (<see cref="SwitchboardCallbacks.DecideRequest"/>).</summary>
            public const string Decision = "decision";
            /// <summary>The response transform (<see cref="SwitchboardCallbacks.TransformResponse"/>).</summary>
            public const string Response = "response";
            /// <summary>The event transform (<see cref="SwitchboardCallbacks.TransformEvent"/>).</summary>
            public const string Event = "event";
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
            /// <summary>The hook threw, returned nothing, or returned an invalid decision.</summary>
            public const string Error = "error";
            /// <summary>The hook did not finish within its timeout.</summary>
            public const string Timeout = "timeout";
            /// <summary>The endpoint names a key the process has no handler for; no hook ran.</summary>
            public const string NotRegistered = "not_registered";
            /// <summary>The response transform ran and the response was sent with its changes.</summary>
            public const string Transformed = "transformed";
            /// <summary>The event transform forwarded the event (changed or not).</summary>
            public const string Forwarded = "forwarded";
            /// <summary>The event transform dropped the event.</summary>
            public const string Dropped = "dropped";
            /// <summary>The response could not be buffered for the transform and was answered with 502
            /// (<c>OnUnbufferableResponse</c> <c>Fail502</c>); no hook ran.</summary>
            public const string Unbufferable = "unbufferable";
        }

        /// <summary>
        /// Values of the <c>reason</c> label on <c>switchboard_hook_errors_total</c>.
        /// </summary>
        public static class Reason
        {
            /// <summary>The hook threw an exception.</summary>
            public const string Exception = "exception";
            /// <summary>The hook did not finish within its timeout.</summary>
            public const string Timeout = "timeout";
            /// <summary>The hook returned null or a decision that failed validation.</summary>
            public const string InvalidDecision = "invalid_decision";
            /// <summary>The endpoint names a key the process has no handler for.</summary>
            public const string NotRegistered = "not_registered";
            /// <summary>The client went away while the hook ran.</summary>
            public const string Cancelled = "cancelled";
            /// <summary>The response transform left a status, headers, or body that failed validation, or the event
            /// transform an event that failed validation.</summary>
            public const string InvalidResponse = "invalid_response";
            /// <summary>A server-sent event was larger than <c>ResponseBufferLimitBytes</c>; the stream failed.</summary>
            public const string EventTooLarge = "event_too_large";
        }

        #endregion

        #region Private-Members

        private static readonly Counter<long> _InvocationsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_hook_invocations_total", "{invocation}", "Hook invocations, by hook (decision, response, event) and outcome (continue, respond, transformed, forwarded, dropped, unbufferable, error, timeout, not_registered).");
        private static readonly Histogram<double> _DurationSeconds = SwitchboardTelemetry.Meter.CreateHistogram<double>(
            "switchboard_hook_duration_seconds", "s", "Time spent in a hook in seconds, by hook.");
        private static readonly Counter<long> _ErrorsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_hook_errors_total", "{error}", "Hook failures that ended a request or a stream, by hook and reason (exception, timeout, invalid_decision, invalid_response, event_too_large, not_registered, cancelled).");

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
            try
            {
                Activity? activity = SwitchboardTelemetry.ActivitySource.StartActivity("hook " + hook, ActivityKind.Internal);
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
        /// Record the end of a hook invocation: the invocation counter, the latency histogram (unless no hook ran), the
        /// error counter when <paramref name="errorReason"/> is set, and the span status (Ok when there is no error reason,
        /// Error otherwise).
        /// </summary>
        /// <param name="activity">Span from <see cref="Start(string, string)"/>; may be null.</param>
        /// <param name="hook">Hook name; see <see cref="HookName"/>.</param>
        /// <param name="outcome">Outcome; see <see cref="Outcome"/>.</param>
        /// <param name="seconds">Time spent in the hook in seconds; negative when no hook ran.</param>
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

        #endregion
    }
}
