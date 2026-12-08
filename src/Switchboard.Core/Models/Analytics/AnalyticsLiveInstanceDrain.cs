#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Services;

    /// <summary>
    /// This instance's readiness and what it still has in flight.
    /// </summary>
    public class AnalyticsLiveInstanceDrain
    {
        #region Public-Members

        /// <summary>
        /// Instance state.
        /// </summary>
        public InstanceStateEnum State { get; set; } = InstanceStateEnum.Starting;

        /// <summary>
        /// When the state last changed.
        /// </summary>
        public DateTime ChangedUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// HTTP requests in flight.
        /// </summary>
        public long InFlightRequests { get; set; } = 0;

        /// <summary>
        /// Open TCP connections.
        /// </summary>
        public long TcpConnections { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsLiveInstanceDrain()
        {
        }

        #endregion
    }
}
