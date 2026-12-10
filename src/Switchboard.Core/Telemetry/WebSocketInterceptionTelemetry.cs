#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// The message counter for intercepted WebSocket connections (<c>Hooks.WebSocketInterceptor</c>):
    /// <c>switchboard_ws_messages_intercepted_total{direction,verdict}</c>. Hook invocations, latency, errors, and spans
    /// are recorded through <see cref="HookTelemetry"/> with hook <c>websocket</c>. Labels are the direction and the
    /// verdict only. Recording is best-effort and never throws. Thread-safe.
    /// </summary>
    public static class WebSocketInterceptionTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Values of the <c>direction</c> label.
        /// </summary>
        public static class Direction
        {
            /// <summary>A message from the client.</summary>
            public const string ClientToOrigin = "client_to_origin";
            /// <summary>A message from the origin.</summary>
            public const string OriginToClient = "origin_to_client";
        }

        /// <summary>
        /// Values of the <c>verdict</c> label.
        /// </summary>
        public static class Verdict
        {
            /// <summary>Forwarded unchanged.</summary>
            public const string Forward = "forward";
            /// <summary>Forwarded with a replacement payload.</summary>
            public const string Replace = "replace";
            /// <summary>Dropped.</summary>
            public const string Drop = "drop";
            /// <summary>Answered to the side it came from.</summary>
            public const string Reply = "reply";
            /// <summary>The interceptor closed the connection.</summary>
            public const string Close = "close";
            /// <summary>The interceptor threw, timed out, or returned no verdict; the connection closed with 1011.</summary>
            public const string Error = "error";
            /// <summary>Larger than <c>Hooks.WebSocketMaxMessageBytes</c>; the connection closed with 1009 and no interceptor ran.</summary>
            public const string TooLarge = "too_large";
            /// <summary>The hook buffer budget (<c>HookBuffers.MaxTotalBytes</c>) could not hold it; the connection closed with 1013 and no interceptor ran. 7.2.0.</summary>
            public const string OverBudget = "over_budget";
        }

        #endregion

        #region Private-Members

        private static readonly Counter<long> _MessagesTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_ws_messages_intercepted_total", "{message}", "WebSocket messages on intercepted connections, by direction (client_to_origin, origin_to_client) and verdict (forward, replace, drop, reply, close, error, too_large, over_budget).");

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count one intercepted message.
        /// </summary>
        /// <param name="direction">Direction; see <see cref="Direction"/>.</param>
        /// <param name="verdict">Verdict; see <see cref="Verdict"/>.</param>
        public static void RecordMessage(string direction, string verdict)
        {
            try
            {
                _MessagesTotal.Add(1,
                    new KeyValuePair<string, object?>("direction", direction),
                    new KeyValuePair<string, object?>("verdict", verdict));
            }
            catch (Exception)
            {
                // Instrumentation never affects traffic.
            }
        }

        #endregion
    }
}
