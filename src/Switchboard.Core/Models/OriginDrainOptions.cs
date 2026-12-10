#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Options of an origin drain (7.2.0): one deadline for the learned and cookie affinity pins, the TCP sessions, and
    /// (with <see cref="CloseWebSockets"/>) the WebSockets on the drained origin, its instances expanded from DNS, and its
    /// <c>HealthFrom</c> followers. Passed to <see cref="SwitchboardOrigins.DrainAsync(string, OriginDrainOptions, System.Threading.CancellationToken)"/>
    /// and accepted as the optional body of <c>POST /origins/{id}/drain</c>. A drain of a stored origin stores its options
    /// with the drain (the <c>drain_deadline_ms</c>, <c>drain_close_websockets</c>, and <c>drain_websocket_close_code</c>
    /// columns), so every instance sharing the database applies the same deadline. Options with every member at its
    /// default are the 7.1.0 drain. Not thread safe.
    /// </summary>
    public class OriginDrainOptions
    {
        #region Public-Members

        /// <summary>
        /// The longest deadline, in milliseconds (1 hour).
        /// </summary>
        public const int MaxDeadlineMs = 3600000;

        /// <summary>
        /// The default close code for intercepted WebSocket connections: 1001 (going away).
        /// </summary>
        public const int DefaultWebSocketCloseCode = 1001;

        /// <summary>
        /// Milliseconds from the drain start after which requests pinned by learned or cookie affinity move, and TCP
        /// sessions and (when <see cref="CloseWebSockets"/>) WebSockets on the origin are closed. Overrides each
        /// endpoint's <c>Affinity.DrainTimeoutMs</c> and each TCP endpoint's <c>DrainTimeoutMs</c> for this drain. Null
        /// uses those per-endpoint values (7.1.0 behavior). Default null. Minimum 0 (at once), maximum 3600000. Values are
        /// clamped.
        /// </summary>
        public int? DeadlineMs
        {
            get => _DeadlineMs;
            set => _DeadlineMs = value.HasValue ? Math.Clamp(value.Value, 0, MaxDeadlineMs) : null;
        }

        /// <summary>
        /// True to close the WebSockets on the origin at the deadline: intercepted connections (endpoints with a
        /// <c>Hooks.WebSocketInterceptor</c>) with a close frame carrying <see cref="WebSocketCloseCode"/>, byte-relayed
        /// tunnels by closing both sockets. With no <see cref="DeadlineMs"/>, a WebSocket closes at its endpoint's
        /// <c>Affinity.DrainTimeoutMs</c> after the drain start. Default false: WebSockets run until they end by
        /// themselves, as in 7.1.0.
        /// </summary>
        public bool CloseWebSockets { get; set; } = false;

        /// <summary>
        /// Close code sent to the client and the origin of an intercepted connection closed by the drain. Default 1001
        /// (going away). Minimum 1000, maximum 4999; values are clamped. A code a close frame cannot carry (1004 to 1006,
        /// 1012 to 2999) is rejected by the drain with <see cref="ArgumentOutOfRangeException"/> (400 from the API).
        /// </summary>
        public int WebSocketCloseCode
        {
            get => _WebSocketCloseCode;
            set => _WebSocketCloseCode = Math.Clamp(value, 1000, 4999);
        }

        /// <summary>
        /// True when every member is at its default, so the drain behaves as in 7.1.0 and nothing is stored with it.
        /// Not serialized.
        /// </summary>
        [JsonIgnore]
        public bool IsDefault
        {
            get => !_DeadlineMs.HasValue && !CloseWebSockets && _WebSocketCloseCode == DefaultWebSocketCloseCode;
        }

        #endregion

        #region Private-Members

        private int? _DeadlineMs = null;
        private int _WebSocketCloseCode = DefaultWebSocketCloseCode;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults (the 7.1.0 drain).
        /// </summary>
        public OriginDrainOptions()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A copy of these options.
        /// </summary>
        /// <returns>Copy. Never null.</returns>
        public OriginDrainOptions Clone()
        {
            return new OriginDrainOptions
            {
                DeadlineMs = DeadlineMs,
                CloseWebSockets = CloseWebSockets,
                WebSocketCloseCode = WebSocketCloseCode
            };
        }

        #endregion
    }
}
