#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Response of <c>GET /analytics/catalog</c>.
    /// </summary>
    public class AnalyticsCatalogResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// Analytics.Enable.
        /// </summary>
        public bool Enable { get; set; } = true;

        /// <summary>
        /// Analytics.CaptureClients.
        /// </summary>
        public bool CaptureClients { get; set; } = true;

        /// <summary>
        /// The answering instance.
        /// </summary>
        public string InstanceId { get; set; } = "";

        /// <summary>
        /// <c>Telemetry.GrafanaUrl</c> when telemetry and metrics export are enabled, so the dashboard can link each chart
        /// to its Grafana panel. Null when no Grafana URL is set or metrics are not exported.
        /// </summary>
        public string? GrafanaUrl { get; set; } = null;

        /// <summary>
        /// Every protocol value, all eight, in contract order.
        /// </summary>
        public List<AnalyticsProtocolEnum> Protocols { get; set; } = new List<AnalyticsProtocolEnum>();

        /// <summary>
        /// Listeners by Count descending, then configured listeners with no records; at most 100.
        /// </summary>
        public List<AnalyticsCatalogListener> Listeners { get; set; } = new List<AnalyticsCatalogListener>();

        /// <summary>
        /// Full count.
        /// </summary>
        public int ListenerCount { get; set; } = 0;

        /// <summary>
        /// Endpoints by Count descending, at most 100.
        /// </summary>
        public List<AnalyticsCatalogValue> Endpoints { get; set; } = new List<AnalyticsCatalogValue>();

        /// <summary>
        /// Full count.
        /// </summary>
        public int EndpointCount { get; set; } = 0;

        /// <summary>
        /// TCP endpoints by Count descending, at most 100.
        /// </summary>
        public List<AnalyticsCatalogValue> TcpEndpoints { get; set; } = new List<AnalyticsCatalogValue>();

        /// <summary>
        /// Full count.
        /// </summary>
        public int TcpEndpointCount { get; set; } = 0;

        /// <summary>
        /// Origins by Count descending, at most 100.
        /// </summary>
        public List<AnalyticsCatalogValue> Origins { get; set; } = new List<AnalyticsCatalogValue>();

        /// <summary>
        /// Full count.
        /// </summary>
        public int OriginCount { get; set; } = 0;

        /// <summary>
        /// Always four, finest first.
        /// </summary>
        public List<AnalyticsTierInfo> Tiers { get; set; } = new List<AnalyticsTierInfo>();

        /// <summary>
        /// Approximate bytes of the analytics tables; null when the database cannot report it.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? StoredBytes { get; set; } = null;

        /// <summary>
        /// Distinct series keys in the window.
        /// </summary>
        public int SeriesCount { get; set; } = 0;

        /// <summary>
        /// Series folded into (other) because MaxSeries was reached.
        /// </summary>
        public long OverflowedSeries { get; set; } = 0;

        /// <summary>
        /// Every gauge definition.
        /// </summary>
        public List<AnalyticsGaugeDefinition> Gauges { get; set; } = new List<AnalyticsGaugeDefinition>();

        /// <summary>
        /// Every counter definition.
        /// </summary>
        public List<AnalyticsCounterDefinition> Counters { get; set; } = new List<AnalyticsCounterDefinition>();

        /// <summary>
        /// The whole Analytics settings block.
        /// </summary>
        public AnalyticsSettings Settings { get; set; } = new AnalyticsSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsCatalogResponse()
        {
        }

        #endregion
    }
}
