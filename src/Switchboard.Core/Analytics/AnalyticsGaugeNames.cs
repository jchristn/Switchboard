#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Names of the gauges the sampler records (ANALYTICS.md, Gauges), one constant per gauge, and their definitions as the
    /// catalog returns them. Names match case-insensitively in a query and come back as written here.
    /// </summary>
    public static class AnalyticsGaugeNames
    {
        #region Public-Members

        /// <summary>
        /// Open client connections. Dimensions: listener, protocol.
        /// </summary>
        public const string ConnectionsOpen = "ConnectionsOpen";

        /// <summary>
        /// Exact peak of open client connections since the last sample, counted on connect and disconnect. Dimensions: listener, protocol.
        /// </summary>
        public const string ConnectionsPeak = "ConnectionsPeak";

        /// <summary>
        /// Client connections opened since the last sample. Dimensions: listener, protocol.
        /// </summary>
        public const string ConnectionsOpened = "ConnectionsOpened";

        /// <summary>
        /// Client connections closed since the last sample. Dimensions: listener, protocol.
        /// </summary>
        public const string ConnectionsClosed = "ConnectionsClosed";

        /// <summary>
        /// Open WebSocket tunnels. Dimensions: listener, endpoint.
        /// </summary>
        public const string WebSocketTunnelsOpen = "WebSocketTunnelsOpen";

        /// <summary>
        /// WebSocket tunnels opened since the last sample. Dimensions: listener, endpoint.
        /// </summary>
        public const string WebSocketTunnelsOpened = "WebSocketTunnelsOpened";

        /// <summary>
        /// Open server-sent event streams. Dimensions: listener, endpoint.
        /// </summary>
        public const string SseStreamsOpen = "SseStreamsOpen";

        /// <summary>
        /// 1 when the origin is healthy and neither ejected nor draining. Dimensions: origin.
        /// </summary>
        public const string OriginHealthy = "OriginHealthy";

        /// <summary>
        /// 1 when the origin is unhealthy. Dimensions: origin.
        /// </summary>
        public const string OriginUnhealthy = "OriginUnhealthy";

        /// <summary>
        /// 1 when the origin is ejected. Dimensions: origin.
        /// </summary>
        public const string OriginEjected = "OriginEjected";

        /// <summary>
        /// 1 when the origin is draining. Dimensions: origin.
        /// </summary>
        public const string OriginDraining = "OriginDraining";

        /// <summary>
        /// Requests in flight to the origin. Dimensions: origin.
        /// </summary>
        public const string OriginActiveRequests = "OriginActiveRequests";

        /// <summary>
        /// Requests waiting for the origin. Dimensions: origin.
        /// </summary>
        public const string OriginPendingRequests = "OriginPendingRequests";

        /// <summary>
        /// TCP connections open to the origin. Dimensions: origin.
        /// </summary>
        public const string OriginTcpConnections = "OriginTcpConnections";

        /// <summary>
        /// Learned affinity sessions pinned to the origin that this instance recorded or refreshed and whose time-to-live
        /// has not ended (the shared store cannot count its entries). Dimensions: origin.
        /// </summary>
        public const string AffinitySessions = "AffinitySessions";

        /// <summary>
        /// 1 when the instance is ready. Dimensions: none.
        /// </summary>
        public const string InstanceReady = "InstanceReady";

        /// <summary>
        /// 1 when the instance is drained. Dimensions: none.
        /// </summary>
        public const string InstanceDrained = "InstanceDrained";

        /// <summary>
        /// 1 when the instance is shutting down. Dimensions: none.
        /// </summary>
        public const string InstanceShuttingDown = "InstanceShuttingDown";

        /// <summary>
        /// Seconds since the instance started. Dimensions: none.
        /// </summary>
        public const string InstanceUptimeSeconds = "InstanceUptimeSeconds";

        /// <summary>
        /// Days until a certificate Switchboard holds expires. Dimensions: certificate.
        /// </summary>
        public const string CertificateDaysToExpiry = "CertificateDaysToExpiry";

        /// <summary>
        /// 1 when the shared state store answers. Dimensions: none.
        /// </summary>
        public const string SharedStoreUp = "SharedStoreUp";

        /// <summary>
        /// Process CPU use. Dimensions: none.
        /// </summary>
        public const string ProcessCpuPercent = "ProcessCpuPercent";

        /// <summary>
        /// Process working set. Dimensions: none.
        /// </summary>
        public const string ProcessWorkingSetBytes = "ProcessWorkingSetBytes";

        /// <summary>
        /// Managed heap size. Dimensions: none.
        /// </summary>
        public const string GcHeapBytes = "GcHeapBytes";

        /// <summary>
        /// Garbage collection pause time since the last sample. Dimensions: none.
        /// </summary>
        public const string GcPauseMs = "GcPauseMs";

        /// <summary>
        /// Work items queued to the thread pool. Dimensions: none.
        /// </summary>
        public const string ThreadPoolQueueLength = "ThreadPoolQueueLength";

        /// <summary>
        /// Thread pool threads. Dimensions: none.
        /// </summary>
        public const string ThreadPoolThreads = "ThreadPoolThreads";

        /// <summary>
        /// Garbage collections since the last sample, of any generation. Dimensions: none.
        /// </summary>
        public const string GcCollections = "GcCollections";

        /// <summary>
        /// Process handles. Dimensions: none.
        /// </summary>
        public const string ProcessHandles = "ProcessHandles";

        /// <summary>
        /// History rows waiting to be written. Dimensions: none.
        /// </summary>
        public const string HistoryQueueDepth = "HistoryQueueDepth";

        /// <summary>
        /// Size of the whole database as the storage measurement (<c>GET /analytics/storage</c>) last read it. Dimensions: none.
        /// </summary>
        public const string DatabaseBytes = "DatabaseBytes";

        /// <summary>
        /// Every gauge definition, in catalog order.
        /// </summary>
        public static IReadOnlyList<AnalyticsGaugeDefinition> Definitions { get; } = new List<AnalyticsGaugeDefinition>
        {
            Define(ConnectionsOpen, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Protocol),
            Define(ConnectionsPeak, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Protocol),
            Define(ConnectionsOpened, GaugeScopeEnum.Instance, GaugeKindEnum.Delta, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Protocol),
            Define(ConnectionsClosed, GaugeScopeEnum.Instance, GaugeKindEnum.Delta, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Protocol),
            Define(WebSocketTunnelsOpen, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(WebSocketTunnelsOpened, GaugeScopeEnum.Instance, GaugeKindEnum.Delta, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(SseStreamsOpen, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Listener, AnalyticsDimensionEnum.Endpoint),
            Define(OriginHealthy, GaugeScopeEnum.Shared, GaugeKindEnum.Level, AnalyticsUnitEnum.Boolean, AnalyticsDimensionEnum.Origin),
            Define(OriginUnhealthy, GaugeScopeEnum.Shared, GaugeKindEnum.Level, AnalyticsUnitEnum.Boolean, AnalyticsDimensionEnum.Origin),
            Define(OriginEjected, GaugeScopeEnum.Shared, GaugeKindEnum.Level, AnalyticsUnitEnum.Boolean, AnalyticsDimensionEnum.Origin),
            Define(OriginDraining, GaugeScopeEnum.Shared, GaugeKindEnum.Level, AnalyticsUnitEnum.Boolean, AnalyticsDimensionEnum.Origin),
            Define(OriginActiveRequests, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Origin),
            Define(OriginPendingRequests, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Origin),
            Define(OriginTcpConnections, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Origin),
            Define(AffinitySessions, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count, AnalyticsDimensionEnum.Origin),
            Define(InstanceReady, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Boolean),
            Define(InstanceDrained, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Boolean),
            Define(InstanceShuttingDown, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Boolean),
            Define(InstanceUptimeSeconds, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Seconds),
            Define(CertificateDaysToExpiry, GaugeScopeEnum.Shared, GaugeKindEnum.Level, AnalyticsUnitEnum.Days, AnalyticsDimensionEnum.Certificate),
            Define(SharedStoreUp, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Boolean),
            Define(ProcessCpuPercent, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Percent),
            Define(ProcessWorkingSetBytes, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Bytes),
            Define(GcHeapBytes, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Bytes),
            Define(GcPauseMs, GaugeScopeEnum.Instance, GaugeKindEnum.Delta, AnalyticsUnitEnum.Ms),
            Define(GcCollections, GaugeScopeEnum.Instance, GaugeKindEnum.Delta, AnalyticsUnitEnum.Count),
            Define(ThreadPoolQueueLength, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count),
            Define(ThreadPoolThreads, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count),
            Define(ProcessHandles, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count),
            Define(HistoryQueueDepth, GaugeScopeEnum.Instance, GaugeKindEnum.Level, AnalyticsUnitEnum.Count),
            Define(DatabaseBytes, GaugeScopeEnum.Shared, GaugeKindEnum.Level, AnalyticsUnitEnum.Bytes)
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// The definition of a gauge, matched case-insensitively.
        /// </summary>
        /// <param name="name">Name to look up.</param>
        /// <returns>Definition, or null when unknown.</returns>
        public static AnalyticsGaugeDefinition? Find(string? name)
        {
            if (String.IsNullOrEmpty(name)) return null;
            foreach (AnalyticsGaugeDefinition definition in Definitions)
            {
                if (String.Equals(definition.Name, name, StringComparison.OrdinalIgnoreCase)) return definition;
            }
            return null;
        }

        #endregion

        #region Private-Methods

        private static AnalyticsGaugeDefinition Define(string name, GaugeScopeEnum scope, GaugeKindEnum kind, AnalyticsUnitEnum unit, params AnalyticsDimensionEnum[] dimensions)
        {
            return new AnalyticsGaugeDefinition
            {
                Name = name,
                Dimensions = new List<AnalyticsDimensionEnum>(dimensions),
                Scope = scope,
                Kind = kind,
                Unit = unit
            };
        }

        #endregion
    }
}
