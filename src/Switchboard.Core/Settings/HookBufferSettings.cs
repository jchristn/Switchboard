#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// The hook buffer budget (plan item SB-5, 7.2.0): the most bytes one Switchboard instance holds in memory at once for
    /// its hooks, across decision bodies (<c>Hooks.DecisionBodyLimitBytes</c>), response bodies buffered for a transform
    /// (<c>GatewayDecision.ResponseBufferLimitBytes</c>, <c>BufferUnknownLength</c> included), single server-sent events
    /// and lines held for a stream transform (<c>StreamItemLimitBytes</c>), and intercepted WebSocket messages
    /// (<c>Hooks.WebSocketMaxMessageBytes</c>). The per-endpoint and per-decision limits bound one request; this bounds
    /// their sum. Bytes are reserved before they are read and released when the request, response, item, or message is
    /// done; what does not fit is refused (<c>OverBudget</c> for a decision body, the decision's
    /// <c>OnUnbufferableResponse</c> for a response, a failed stream for an event or line, close code 1013 for a
    /// WebSocket message). The budget belongs to one daemon (one <c>SwitchboardDaemon</c>, or one <c>GatewayService</c>):
    /// two daemons in one process each have their own. Read when the daemon starts; a change needs a restart.
    /// </summary>
    /// <remarks>Not thread safe for writes; treat as read-only once the daemon starts.</remarks>
    public class HookBufferSettings
    {
        #region Public-Members

        /// <summary>
        /// Largest <see cref="MaxTotalBytes"/>: 64 GiB.
        /// </summary>
        public const long MaxMaxTotalBytes = 64L * 1024 * 1024 * 1024;

        /// <summary>
        /// Most bytes held at once by this instance for decision bodies, buffered responses, single events or lines, and
        /// intercepted WebSocket messages. 0 (the default) means no limit (7.1.0 behavior); the bytes held are still
        /// reported by the <c>switchboard_hook_buffer_bytes</c> metric. Minimum is 0. Maximum is 64 GiB
        /// (<see cref="MaxMaxTotalBytes"/>). Values are clamped. Read at start; a change needs a restart.
        /// </summary>
        public long MaxTotalBytes
        {
            get => _MaxTotalBytes;
            set => _MaxTotalBytes = Math.Clamp(value, 0, MaxMaxTotalBytes);
        }

        #endregion

        #region Private-Members

        private long _MaxTotalBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults: no limit.
        /// </summary>
        public HookBufferSettings()
        {
        }

        #endregion
    }
}
