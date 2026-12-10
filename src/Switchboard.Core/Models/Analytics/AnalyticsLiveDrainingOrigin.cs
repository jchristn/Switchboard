#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// An origin draining on this instance in <c>GET /analytics/live</c> (fields as OriginDrainStatus).
    /// </summary>
    public class AnalyticsLiveDrainingOrigin
    {
        #region Public-Members

        /// <summary>
        /// Origin identifier.
        /// </summary>
        public string Identifier { get; set; } = "";

        /// <summary>
        /// When the drain started.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? DrainStartedUtc { get; set; } = null;

        /// <summary>
        /// HTTP requests in flight to it.
        /// </summary>
        public long InFlightRequests { get; set; } = 0;

        /// <summary>
        /// TCP connections open to it.
        /// </summary>
        public long TcpConnections { get; set; } = 0;

        /// <summary>
        /// WebSockets open to it (also counted in <see cref="InFlightRequests"/>). 7.2.0.
        /// </summary>
        public long WebSocketConnections { get; set; } = 0;

        /// <summary>
        /// The drain's deadline (7.2.0); null when the drain gave none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? DeadlineUtc { get; set; } = null;

        /// <summary>
        /// When the last affinity pin to it expires; null when none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? AffinityPinsUntilUtc { get; set; } = null;

        /// <summary>
        /// Nothing in flight and no pin held.
        /// </summary>
        public bool Idle { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsLiveDrainingOrigin()
        {
        }

        #endregion
    }
}
