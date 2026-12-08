#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Open connections of one listener and protocol in <c>GET /analytics/live</c>.
    /// </summary>
    public class AnalyticsLiveConnection
    {
        #region Public-Members

        /// <summary>
        /// Listener identifier.
        /// </summary>
        public string ListenerId { get; set; } = "";

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; set; } = AnalyticsProtocolEnum.Http11;

        /// <summary>
        /// Open now.
        /// </summary>
        public long Open { get; set; } = 0;

        /// <summary>
        /// Peak over the last 60 minutes.
        /// </summary>
        public long PeakLastHour { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsLiveConnection()
        {
        }

        #endregion
    }
}
