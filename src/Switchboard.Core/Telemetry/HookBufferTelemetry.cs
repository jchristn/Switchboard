#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Metrics of the hook buffer budget (<c>SwitchboardSettings.HookBuffers</c>, plan item SB-5):
    /// <c>switchboard_hook_buffer_bytes</c>, the bytes held at once for hooks (an up-down counter, exported as a gauge;
    /// summed over the daemons in the process), and <c>switchboard_hook_buffer_rejections_total{kind}</c>, the reservations
    /// the budget refused. Recording is best-effort and never throws. Thread-safe.
    /// </summary>
    public static class HookBufferTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Values of the <c>kind</c> label: what the refused bytes were for.
        /// </summary>
        public static class Kind
        {
            /// <summary>A request body read for the decision hook.</summary>
            public const string DecisionBody = "decision_body";
            /// <summary>A response body read for a <c>Buffered</c> response transform.</summary>
            public const string Response = "response";
            /// <summary>A server-sent event held for the event transform.</summary>
            public const string Event = "event";
            /// <summary>A line held for the chunk transform (<c>Lines</c> framing).</summary>
            public const string Line = "line";
            /// <summary>A WebSocket message held for the interceptor.</summary>
            public const string WebSocket = "websocket";
            /// <summary>Bytes a request body filter held (<c>GatewayRequestBodyContext.TryReserveBuffer</c>), or the filtered
            /// output of a body already in memory, kept for every attempt (7.3.0).</summary>
            public const string RequestFilter = "request_filter";
        }

        #endregion

        #region Private-Members

        private static readonly UpDownCounter<long> _Bytes = SwitchboardTelemetry.Meter.CreateUpDownCounter<long>(
            "switchboard_hook_buffer_bytes", "By", "Bytes held in memory for hooks (decision bodies, buffered responses, single events or lines, intercepted WebSocket messages, request body filters), summed over the daemons in the process.");
        private static readonly Counter<long> _RejectionsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_hook_buffer_rejections_total", "{reservation}", "Hook buffer reservations refused because the budget (HookBuffers.MaxTotalBytes) was exhausted, by kind (decision_body, response, event, line, websocket, request_filter).");

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add to (positive) or take from (negative) the bytes held.
        /// </summary>
        /// <param name="delta">Bytes.</param>
        public static void RecordBytes(long delta)
        {
            if (delta == 0) return;
            try
            {
                _Bytes.Add(delta);
            }
            catch (Exception)
            {
                // Instrumentation never affects traffic.
            }
        }

        /// <summary>
        /// Count one refused reservation.
        /// </summary>
        /// <param name="kind">Kind; see <see cref="Kind"/>.</param>
        public static void RecordRejection(string kind)
        {
            try
            {
                _RejectionsTotal.Add(1, new KeyValuePair<string, object?>("kind", kind));
            }
            catch (Exception)
            {
                // Instrumentation never affects traffic.
            }
        }

        #endregion
    }
}
