#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The gauges of the catalog (ANALYTICS.md, Gauges), with their dimensions, scope, kind, and unit. Names match
    /// case-insensitively in queries (<see cref="Find"/>) and are stored as written here.
    /// </summary>
    public static class AnalyticsGaugeNames
    {
        #region Public-Members

        /// <summary>
        /// Open client connections. Dimensions: listener, protocol. Instance, level, count.
        /// </summary>
        public const string ConnectionsOpen = "ConnectionsOpen";

        /// <summary>
        /// Exact peak of open connections since the previous sample, counted on connect and disconnect. Dimensions:
        /// listener, protocol. Instance, level, count.
        /// </summary>
        public const string ConnectionsPeak = "ConnectionsPeak";

        /// <summary>
        /// Connections opened since the previous sample. Dimensions: listener, protocol. Instance, delta, count.
        /// </summary>
        public const string ConnectionsOpened = "ConnectionsOpened";

        /// <summary>
        /// Connections closed since the previous sample. Dimensions: listener, protocol. Instance, delta, count.
        /// </summary>
        public const string ConnectionsClosed = "ConnectionsClosed";

        /// <summary>
        /// Open WebSocket tunnels. Dimensions: listener, endpoint. Instance, level, count.
        /// </summary>
        public const string WebSocketTunnelsOpen = "WebSocketTunnelsOpen";

        /// <summary>
        /// Open server-sent event streams. Dimensions: listener, endpoint. Instance, level, count.
        /// </summary>
        public const string SseStreamsOpen = "SseStreamsOpen";

        /// <summary>
        /// 1 when the origin is healthy and neither ejected nor draining. Dimensions: origin. Shared, level, boolean.
        /// </summary>
        public const string OriginHealthy = "OriginHealthy";

        /// <summary>
        /// 1 when the origin is unhealthy and neither ejected nor draining. Dimensions: origin. Shared, level, boolean.
        /// </summary>
        public const string OriginUnhealthy = "OriginUnhealthy";

        /// <summary>
        /// 1 when the origin is passively ejected and not draining. Dimensions: origin. Shared, level, boolean.
        /// </summary>
        public const string OriginEjected = "OriginEjected";

        /// <summary>
        /// 1 when the origin is draining. Dimensions: origin. Shared, level, boolean.
        /// </summary>
        public const string OriginDraining = "OriginDraining";

        /// <summary>
        /// Requests in flight to the origin on this instance. Dimensions: origin. Instance, level, count.
        /// </summary>
        public const string OriginActiveRequests = "OriginActiveRequests";

        /// <summary>
        /// Requests waiting for an origin slot (<c>MaxParallelRequests</c>) on this instance. Dimensions: origin.
        /// Instance, level, count.
        /// </summary>
        public const string OriginPendingRequests = "OriginPendingRequests";

        /// <summary>
        /// Open TCP proxy connections to the origin on this instance. Dimensions: origin. Instance, level, count.
        /// </summary>
        public const string OriginTcpConnections = "OriginTcpConnections";

        /// <summary>
        /// Learned affinity sessions pinned to the origin. Dimensions: origin. Shared, level, count.
        /// </summary>
        public const string AffinitySessions = "AffinitySessions";

        /// <summary>
        /// 1 while the instance is ready. Instance, level, boolean.
        /// </summary>
        public const string InstanceReady = "InstanceReady";

        /// <summary>
        /// 1 while the instance is drained. Instance, level, boolean.
        /// </summary>
        public const string InstanceDrained = "InstanceDrained";

        /// <summary>
        /// 1 while the instance is shutting down. Instance, level, boolean.
        /// </summary>
        public const string InstanceShuttingDown = "InstanceShuttingDown";

        /// <summary>
        /// Seconds since the instance started. Instance, level, seconds.
        /// </summary>
        public const string InstanceUptimeSeconds = "InstanceUptimeSeconds";

        /// <summary>
        /// Days until a certificate Switchboard holds expires. Dimensions: certificate. Shared, level, days.
        /// </summary>
        public const string CertificateDaysToExpiry = "CertificateDaysToExpiry";

        /// <summary>
        /// 1 while the shared state store answers. Instance, level, boolean.
        /// </summary>
        public const string SharedStoreUp = "SharedStoreUp";

        /// <summary>
        /// Process CPU over the sample interval, percent of one core times the core count. Instance, level, percent.
        /// </summary>
        public const string ProcessCpuPercent = "ProcessCpuPercent";

        /// <summary>
        /// Process working set. Instance, level, bytes.
        /// </summary>
        public const string ProcessWorkingSetBytes = "ProcessWorkingSetBytes";

        /// <summary>
        /// Managed heap size. Instance, level, bytes.
        /// </summary>
        public const string GcHeapBytes = "GcHeapBytes";

        /// <summary>
        /// Garbage collection pause time since the previous sample. Instance, delta, milliseconds.
        /// </summary>
        public const string GcPauseMs = "GcPauseMs";

        /// <summary>
        /// Work items queued in the thread pool. Instance, level, count.
        /// </summary>
        public const string ThreadPoolQueueLength = "ThreadPoolQueueLength";

        /// <summary>
        /// Handles the process holds. Instance, level, count.
        /// </summary>
        public const string ProcessHandles = "ProcessHandles";

        /// <summary>
        /// Request history records queued for the writer. Instance, level, count.
        /// </summary>
        public const string HistoryQueueDepth = "HistoryQueueDepth";

        /// <summary>
        /// Every gauge definition, in catalog order.
        /// </summary>
        public static IReadOnlyList<AnalyticsGaugeDefinition> Definitions { get; } = BuildDefinitions();

        /// <summary>
        /// Every gauge name, in catalog order.
        /// </summary>
        public static IReadOnlyList<string> All { get; } = BuildNames();

        #endregion

        #region Public-Methods

        /// <summary>
        /// The catalog spelling of a gauge name, matched case-insensitively.
        /// </summary>
        /// <param name="name">Name to look up.</param>
        /// <returns>Catalog name, or null when unknown.</returns>
        public static string? Find(string? name)
        {
            AnalyticsGaugeDefinition? definition = Definition(name);
            return definition?.Name;
        }

        /// <summary>
        /// The definition of a gauge, matched case-insensitively.
        /// </summary>
        /// <param name="name">Name to look up.</param>
        /// <returns>Definition, or null when unknown.</returns>
        public static AnalyticsGaugeDefinition? Definition(string? name)
        {
            if (String.IsNullOrEmpty(name)) return null;
            foreach (AnalyticsGaugeDefinition definition in Definitions)
            {
                if (String.Equals(definition.Name, name, StringComparison.OrdinalIgnoreCase)) return definition;
            }
            return null;
        }

        /// <summary>
        /// Whether readings of a gauge are averaged rather than summed when instances are merged (ANALYTICS.md,
        /// <c>GET /analytics/gauges</c>): <see cref="ProcessCpuPercent"/> and the 0 or 1 gauges.
        /// </summary>
        /// <param name="definition">Gauge definition.</param>
        /// <returns>True to average.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="definition"/> is null.</exception>
        public static bool AveragesAcrossInstances(AnalyticsGaugeDefinition definition)
        {
            ArgumentNullException.ThrowIfNull(definition);
            return definition.Unit == AnalyticsUnitEnum.Boolean || String.Equals(definition.Name, ProcessCpuPercent, StringComparison.Ordinal);
        }

        #endregion

        #region Private-Methods

        private static List<AnalyticsGaugeDefinition> BuildDefinitions()
        {
            AnalyticsDimensionEnum listener = AnalyticsDimensionEnum.Listener;
            AnalyticsDimensionEnum protocol = AnalyticsDimensionEnum.Protocol;
            AnalyticsDimensionEnum endpoint = AnalyticsDimensionEnum.Endpoint;
            AnalyticsDimensionEnum origin = AnalyticsDimensionEnum.Origin;
            GaugeScopeEnum instance = GaugeScopeEnum.Instance;
            GaugeScopeEnum shared = GaugeScopeEnum.Shared;
            GaugeKindEnum level = GaugeKindEnum.Level;
            GaugeKindEnum delta = GaugeKindEnum.Delta;

            return new List<AnalyticsGaugeDefinition>
            {
                new AnalyticsGaugeDefinition(ConnectionsOpen, instance, level, AnalyticsUnitEnum.Count, listener, protocol),
                new AnalyticsGaugeDefinition(ConnectionsPeak, instance, level, AnalyticsUnitEnum.Count, listener, protocol),
                new AnalyticsGaugeDefinition(ConnectionsOpened, instance, delta, AnalyticsUnitEnum.Count, listener, protocol),
                new AnalyticsGaugeDefinition(ConnectionsClosed, instance, delta, AnalyticsUnitEnum.Count, listener, protocol),
                new AnalyticsGaugeDefinition(WebSocketTunnelsOpen, instance, level, AnalyticsUnitEnum.Count, listener, endpoint),
                new AnalyticsGaugeDefinition(SseStreamsOpen, instance, level, AnalyticsUnitEnum.Count, listener, endpoint),
                new AnalyticsGaugeDefinition(OriginHealthy, shared, level, AnalyticsUnitEnum.Boolean, origin),
                new AnalyticsGaugeDefinition(OriginUnhealthy, shared, level, AnalyticsUnitEnum.Boolean, origin),
                new AnalyticsGaugeDefinition(OriginEjected, shared, level, AnalyticsUnitEnum.Boolean, origin),
                new AnalyticsGaugeDefinition(OriginDraining, shared, level, AnalyticsUnitEnum.Boolean, origin),
                new AnalyticsGaugeDefinition(OriginActiveRequests, instance, level, AnalyticsUnitEnum.Count, origin),
                new AnalyticsGaugeDefinition(OriginPendingRequests, instance, level, AnalyticsUnitEnum.Count, origin),
                new AnalyticsGaugeDefinition(OriginTcpConnections, instance, level, AnalyticsUnitEnum.Count, origin),
                new AnalyticsGaugeDefinition(AffinitySessions, shared, level, AnalyticsUnitEnum.Count, origin),
                new AnalyticsGaugeDefinition(InstanceReady, instance, level, AnalyticsUnitEnum.Boolean),
                new AnalyticsGaugeDefinition(InstanceDrained, instance, level, AnalyticsUnitEnum.Boolean),
                new AnalyticsGaugeDefinition(InstanceShuttingDown, instance, level, AnalyticsUnitEnum.Boolean),
                new AnalyticsGaugeDefinition(InstanceUptimeSeconds, instance, level, AnalyticsUnitEnum.Seconds),
                new AnalyticsGaugeDefinition(CertificateDaysToExpiry, shared, level, AnalyticsUnitEnum.Days, AnalyticsDimensionEnum.Certificate),
                new AnalyticsGaugeDefinition(SharedStoreUp, instance, level, AnalyticsUnitEnum.Boolean),
                new AnalyticsGaugeDefinition(ProcessCpuPercent, instance, level, AnalyticsUnitEnum.Percent),
                new AnalyticsGaugeDefinition(ProcessWorkingSetBytes, instance, level, AnalyticsUnitEnum.Bytes),
                new AnalyticsGaugeDefinition(GcHeapBytes, instance, level, AnalyticsUnitEnum.Bytes),
                new AnalyticsGaugeDefinition(GcPauseMs, instance, delta, AnalyticsUnitEnum.Ms),
                new AnalyticsGaugeDefinition(ThreadPoolQueueLength, instance, level, AnalyticsUnitEnum.Count),
                new AnalyticsGaugeDefinition(ProcessHandles, instance, level, AnalyticsUnitEnum.Count),
                new AnalyticsGaugeDefinition(HistoryQueueDepth, instance, level, AnalyticsUnitEnum.Count)
            };
        }

        private static List<string> BuildNames()
        {
            List<string> names = new List<string>();
            foreach (AnalyticsGaugeDefinition definition in BuildDefinitions()) names.Add(definition.Name);
            return names;
        }

        #endregion
    }
}
