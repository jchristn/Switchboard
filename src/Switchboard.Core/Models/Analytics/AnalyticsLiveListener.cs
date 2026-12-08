#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Models;

    /// <summary>
    /// A listener of this instance in <c>GET /analytics/live</c>.
    /// </summary>
    public class AnalyticsLiveListener
    {
        #region Public-Members

        /// <summary>
        /// Listener identifier.
        /// </summary>
        public string ListenerId { get; set; } = "";

        /// <summary>
        /// Http or Tcp.
        /// </summary>
        public ListenerTypeEnum Type { get; set; } = ListenerTypeEnum.Http;

        /// <summary>
        /// Accepting connections now.
        /// </summary>
        public bool Bound { get; set; } = false;

        /// <summary>
        /// Requests and TCP connections ended per second over the last 10 seconds.
        /// </summary>
        public double RequestsPerSecond { get; set; } = 0;

        /// <summary>
        /// HTTP requests in flight, or open TCP connections.
        /// </summary>
        public long ActiveRequests { get; set; } = 0;

        /// <summary>
        /// Open client connections.
        /// </summary>
        public long OpenConnections { get; set; } = 0;

        /// <summary>
        /// Peak of OpenConnections over the last 60 minutes.
        /// </summary>
        public long PeakConnectionsLastHour { get; set; } = 0;

        /// <summary>
        /// TCP listener limit; null when unlimited and for HTTP.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? MaxConnections { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsLiveListener()
        {
        }

        #endregion
    }
}
