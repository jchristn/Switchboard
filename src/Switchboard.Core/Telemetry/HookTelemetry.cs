#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Instruments shared by every gateway hook (v7.1): <c>switchboard_hook_invocations_total</c> (<c>hook</c>,
    /// <c>outcome</c>), <c>switchboard_hook_duration_seconds</c> (<c>hook</c>), <c>switchboard_hook_errors_total</c>
    /// (<c>hook</c>, <c>reason</c>), and one child span per invocation named <c>hook {name}</c>. Labels are bounded
    /// values only: the hook name, an outcome, and an error reason, never request IDs, identities, handler state, keys, or
    /// addresses. Recording is best-effort and never throws. Thread-safe.
    /// </summary>
    public static class HookTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Values of the <c>hook</c> label.
        /// </summary>
        public static class Hook
        {
            /// <summary>A TCP session handler (<c>TcpEndpoint.Handler</c>, E8); one invocation per handled connection.</summary>
            public const string TcpSession = "tcp_session";
        }

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_hook_invocations_total</c>.
        /// </summary>
        public static class Outcome
        {
            /// <summary>The hook returned normally.</summary>
            public const string Ok = "ok";
            /// <summary>The hook threw (or, for HTTP hooks, timed out).</summary>
            public const string Error = "error";
        }

        /// <summary>
        /// Values of the <c>reason</c> label on <c>switchboard_hook_errors_total</c>.
        /// </summary>
        public static class ErrorReason
        {
            /// <summary>The hook, or the factory that creates it, threw an exception or returned null.</summary>
            public const string Exception = "exception";
            /// <summary>Configuration names a hook key with no registered handler, so the hook could not run (D2).</summary>
            public const string NotRegistered = "not_registered";
        }

        #endregion

        #region Private-Members

        private static readonly Counter<long> _InvocationsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_hook_invocations_total", "invocations", "Gateway hook invocations, by hook (tcp_session, ...) and outcome (ok, error).");
        private static readonly Histogram<double> _DurationSeconds = SwitchboardTelemetry.Meter.CreateHistogram<double>(
            "switchboard_hook_duration_seconds", "s", "Time spent in gateway hooks per invocation in seconds, by hook. TCP session handlers are not recorded here; their sessions are on switchboard_tcp_connection_duration_seconds.");
        private static readonly Counter<long> _ErrorsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_hook_errors_total", "errors", "Gateway hook failures, by hook and reason (exception, not_registered, ...). Each failure closes or fails its request or connection (fail closed).");

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count one invocation on <c>switchboard_hook_invocations_total</c>.
        /// </summary>
        /// <param name="hook">Hook name; see <see cref="Hook"/>.</param>
        /// <param name="outcome">Outcome; see <see cref="Outcome"/>.</param>
        public static void RecordInvocation(string hook, string outcome)
        {
            try
            {
                TagList tags = new TagList
                {
                    { "hook", hook },
                    { "outcome", outcome }
                };
                _InvocationsTotal.Add(1, in tags);
            }
            catch (Exception)
            {
                // Instrumentation is best-effort.
            }
        }

        /// <summary>
        /// Record the time one invocation took on <c>switchboard_hook_duration_seconds</c>.
        /// </summary>
        /// <param name="hook">Hook name; see <see cref="Hook"/>.</param>
        /// <param name="seconds">Seconds; negative values record 0.</param>
        public static void RecordDuration(string hook, double seconds)
        {
            try
            {
                _DurationSeconds.Record(Math.Max(0, seconds), new System.Collections.Generic.KeyValuePair<string, object?>("hook", hook));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Count one failure on <c>switchboard_hook_errors_total</c>.
        /// </summary>
        /// <param name="hook">Hook name; see <see cref="Hook"/>.</param>
        /// <param name="reason">Reason; see <see cref="ErrorReason"/>.</param>
        public static void RecordError(string hook, string reason)
        {
            try
            {
                TagList tags = new TagList
                {
                    { "hook", hook },
                    { "reason", reason }
                };
                _ErrorsTotal.Add(1, in tags);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Start the span of one hook invocation, named <c>hook {name}</c>, as a child of a parent context.
        /// </summary>
        /// <param name="hook">Hook name; see <see cref="Hook"/>.</param>
        /// <param name="parent">Parent span context; default starts a span under <see cref="Activity.Current"/>.</param>
        /// <returns>The span, or null when nobody listens or tracing fails. Set its status before disposing it.</returns>
        public static Activity? StartSpan(string hook, ActivityContext parent)
        {
            try
            {
                if (!SwitchboardTelemetry.ActivitySource.HasListeners()) return null;
                return parent == default
                    ? SwitchboardTelemetry.ActivitySource.StartActivity("hook " + hook, ActivityKind.Internal)
                    : SwitchboardTelemetry.ActivitySource.StartActivity("hook " + hook, ActivityKind.Internal, parent);
            }
            catch (Exception)
            {
                return null;
            }
        }

        #endregion
    }
}
