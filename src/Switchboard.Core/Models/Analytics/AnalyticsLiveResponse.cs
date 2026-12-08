#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Services;

    /// <summary>
    /// Response of <c>GET /analytics/live</c>: this instance read from memory now, and the other instances' latest samples.
    /// </summary>
    public class AnalyticsLiveResponse
    {
        #region Public-Members

        /// <summary>
        /// When the values were read.
        /// </summary>
        public DateTime AsOfUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// This instance.
        /// </summary>
        public string InstanceId { get; set; } = "";

        /// <summary>
        /// Starting, Ready, Drained, or ShuttingDown.
        /// </summary>
        public InstanceStateEnum State { get; set; } = InstanceStateEnum.Starting;

        /// <summary>
        /// HTTP requests and TCP connections ended per second over the last 10 seconds, all listeners.
        /// </summary>
        public double RequestsPerSecond { get; set; } = 0;

        /// <summary>
        /// HTTP requests in flight plus open TCP connections.
        /// </summary>
        public long ActiveRequests { get; set; } = 0;

        /// <summary>
        /// Open client connections, all listeners.
        /// </summary>
        public long OpenConnections { get; set; } = 0;

        /// <summary>
        /// Open WebSocket tunnels.
        /// </summary>
        public long WebSocketTunnelsOpen { get; set; } = 0;

        /// <summary>
        /// Open server-sent event streams.
        /// </summary>
        public long SseStreamsOpen { get; set; } = 0;

        /// <summary>
        /// Every listener of this instance, by identifier, at most 100.
        /// </summary>
        public List<AnalyticsLiveListener> Listeners { get; set; } = new List<AnalyticsLiveListener>();

        /// <summary>
        /// Full count.
        /// </summary>
        public int ListenerCount { get; set; } = 0;

        /// <summary>
        /// One per listener and protocol, at most 500.
        /// </summary>
        public List<AnalyticsLiveConnection> Connections { get; set; } = new List<AnalyticsLiveConnection>();

        /// <summary>
        /// Full count.
        /// </summary>
        public int ConnectionCount { get; set; } = 0;

        /// <summary>
        /// Origins draining on this instance, by identifier, at most 100.
        /// </summary>
        public List<AnalyticsLiveDrainingOrigin> DrainingOrigins { get; set; } = new List<AnalyticsLiveDrainingOrigin>();

        /// <summary>
        /// Full count.
        /// </summary>
        public int DrainingOriginCount { get; set; } = 0;

        /// <summary>
        /// This instance's readiness and what it still has in flight.
        /// </summary>
        public AnalyticsLiveInstanceDrain InstanceDrain { get; set; } = new AnalyticsLiveInstanceDrain();

        /// <summary>
        /// Other instances, at most 100.
        /// </summary>
        public List<AnalyticsLiveInstance> OtherInstances { get; set; } = new List<AnalyticsLiveInstance>();

        /// <summary>
        /// Full count.
        /// </summary>
        public int OtherInstanceCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsLiveResponse()
        {
        }

        #endregion
    }
}
