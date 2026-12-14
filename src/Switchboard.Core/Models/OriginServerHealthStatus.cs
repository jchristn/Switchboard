#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core;
    using Switchboard.Core.Services;

    /// <summary>
    /// Point-in-time health status for an origin server, exposed via the management API.
    /// Combines the origin's runtime health state with computed values (current-period uptime and
    /// downtime, uptime percentage). This is a read-only snapshot; the authoritative runtime state is
    /// maintained on the <see cref="OriginServer"/> instance by the health check service.
    /// </summary>
    public class OriginServerHealthStatus
    {
        #region Public-Members

        /// <summary>
        /// Unique identifier of the origin server.
        /// </summary>
        public string Identifier { get; set; } = null!;

        /// <summary>
        /// Unique GUID of the origin server, derived deterministically from the identifier so it is
        /// stable across reads and matches the GUID used to address the origin's configuration.
        /// </summary>
        public Guid GUID { get; set; } = Guid.Empty;

        /// <summary>
        /// Display name of the origin server. May be null.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Hostname of the origin server.
        /// </summary>
        public string? Hostname { get; set; } = null;

        /// <summary>
        /// TCP port of the origin server.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// The origin's type. Default is <see cref="OriginTypeEnum.Http"/>.
        /// </summary>
        public OriginTypeEnum Type { get; set; } = OriginTypeEnum.Http;

        /// <summary>
        /// Identifier of the origin this origin takes its health, ejection, and drain state from, or null when it
        /// has its own. When set, every health field in this object (state, timestamps, counters, history) is the
        /// source origin's, read live, and this origin runs no health check of its own. A <c>HealthFrom</c> that
        /// cannot be followed (missing source, or more than one level) is null here.
        /// </summary>
        public string? HealthFrom { get; set; } = null;

        /// <summary>
        /// True when the origin takes no new requests because a drain applies to it: its own, its <c>HealthFrom</c>
        /// source's, or (for an instance) its expanded parent's. See <c>GET /origins/{id}/drain</c> for details.
        /// </summary>
        public bool Draining { get; set; } = false;

        /// <summary>
        /// When the drain that applies started (UTC); null when not draining.
        /// </summary>
        public DateTime? DrainStartedUtc { get; set; } = null;

        /// <summary>
        /// For an instance expanded from DNS, the configured origin it belongs to; null otherwise.
        /// </summary>
        public string? Parent { get; set; } = null;

        /// <summary>
        /// For an instance expanded from DNS, the address it connects to; null otherwise.
        /// </summary>
        public string? Address { get; set; } = null;

        /// <summary>
        /// For an instance discovered from a DNS SRV record (<c>Connection.Srv</c>, 7.4.0), the record's target host name;
        /// null otherwise. The instance's <c>Port</c> is the record's port.
        /// </summary>
        public string? SrvTarget { get; set; } = null;

        /// <summary>
        /// For an instance discovered from a DNS SRV record (7.4.0), the record's priority (lower is preferred); null
        /// otherwise.
        /// </summary>
        public int? SrvPriority { get; set; } = null;

        /// <summary>
        /// For an instance discovered from a DNS SRV record (7.4.0), the record's weight; null otherwise.
        /// </summary>
        public int? SrvWeight { get; set; } = null;

        /// <summary>
        /// For an origin expanded from DNS (<c>Connection.ExpandAddresses</c> or <c>Connection.Srv</c>), the health of each instance, ordered by
        /// identifier, capped at <see cref="MaxInstances"/> (100); <see cref="InstanceCount"/> is the full count (up to
        /// <c>Connection.MaxAddresses</c> plus instances still draining). The origin itself runs no health check, so its
        /// health fields then summarize its instances (see <see cref="HealthyInstanceCount"/>). Null for any other origin.
        /// </summary>
        public List<OriginServerHealthStatus>? Instances { get; set; } = null;

        /// <summary>
        /// For an origin expanded from DNS, the number of instances, including any left out of <see cref="Instances"/>;
        /// 0 for any other origin.
        /// </summary>
        public int InstanceCount { get; set; } = 0;

        /// <summary>
        /// For an origin expanded from DNS, the number of its instances that are healthy and still in DNS (an instance
        /// whose address left DNS counts in <see cref="InstanceCount"/> while it drains, never here); 0 for any other origin.
        /// </summary>
        public int HealthyInstanceCount { get; set; } = 0;

        /// <summary>
        /// Open TCP connections the TCP proxy relays to this origin on this Switchboard instance (v7). For an origin
        /// expanded from DNS, the sum over its instances. Zero for an HTTP origin.
        /// </summary>
        public long TcpConnections { get; set; } = 0;

        /// <summary>
        /// Exponentially weighted moving average of this origin's proxied response latency in milliseconds, the value
        /// <c>LatencyBased</c> load balancing compares (v7). Null until the origin has a successful proxied response on
        /// this instance. For an origin expanded from DNS, the average over its instances that have one.
        /// </summary>
        public double? LatencyEwmaMs { get; set; } = null;

        /// <summary>
        /// When passive ejection ends for this origin (its state owner: the <c>HealthFrom</c> source, or the origin
        /// itself), in UTC (v7). Null when the origin is not ejected now.
        /// </summary>
        public DateTime? EjectedUntilUtc { get; set; } = null;

        /// <summary>
        /// True if the origin server is currently considered healthy. For an origin expanded from DNS, true while any
        /// instance still in DNS is healthy.
        /// </summary>
        public bool IsHealthy { get; set; } = false;

        /// <summary>
        /// Timestamp, in UTC, of the first health check performed against this origin since startup.
        /// Null if no check has been performed yet. For an origin expanded from DNS, the earliest over its instances.
        /// </summary>
        public DateTime? FirstCheckUtc { get; set; } = null;

        /// <summary>
        /// Timestamp, in UTC, of the most recent health check. Null if no check has been performed yet. For an origin
        /// expanded from DNS, the latest over its instances.
        /// </summary>
        public DateTime? LastCheckUtc { get; set; } = null;

        /// <summary>
        /// Timestamp, in UTC, of the most recent transition to the healthy state. Null if never healthy. For an origin
        /// expanded from DNS, the latest over its instances (likewise the other transition times).
        /// </summary>
        public DateTime? LastHealthyUtc { get; set; } = null;

        /// <summary>
        /// Timestamp, in UTC, of the most recent transition to the unhealthy state. Null if never unhealthy.
        /// </summary>
        public DateTime? LastUnhealthyUtc { get; set; } = null;

        /// <summary>
        /// Timestamp, in UTC, of the most recent transition in either direction. Null if no transition
        /// has occurred.
        /// </summary>
        public DateTime? LastStateChangeUtc { get; set; } = null;

        /// <summary>
        /// Cumulative time, in milliseconds, the origin has spent healthy, including the current period. For an origin
        /// expanded from DNS, the sum over its instances (likewise <see cref="TotalDowntimeMs"/>, from which
        /// <see cref="UptimePercentage"/> is computed).
        /// </summary>
        public long TotalUptimeMs { get; set; } = 0;

        /// <summary>
        /// Cumulative time, in milliseconds, the origin has spent unhealthy, including the current period.
        /// </summary>
        public long TotalDowntimeMs { get; set; } = 0;

        /// <summary>
        /// Uptime percentage (0-100) computed from total uptime and downtime.
        /// </summary>
        public double UptimePercentage { get; set; } = 0.0;

        /// <summary>
        /// Number of consecutive successful health checks. Null for an origin expanded from DNS, which runs no check of
        /// its own: read each instance's in <see cref="Instances"/>.
        /// </summary>
        public int? ConsecutiveSuccesses { get; set; } = 0;

        /// <summary>
        /// Number of consecutive failed health checks. Null for an origin expanded from DNS (see
        /// <see cref="ConsecutiveSuccesses"/>).
        /// </summary>
        public int? ConsecutiveFailures { get; set; } = 0;

        /// <summary>
        /// Error message from the most recent failed health check. Null when the last check succeeded, and for an origin
        /// expanded from DNS (each instance reports its own).
        /// </summary>
        public string? LastError { get; set; } = null;

        /// <summary>
        /// Rolling window of individual check results, retained for up to 24 hours and at most 200 entries. For an origin
        /// expanded from DNS, its instances' checks merged in time order, the most recent 200.
        /// </summary>
        public List<HealthCheckRecord> History { get; set; } = new List<HealthCheckRecord>();

        /// <summary>
        /// The most instances listed in <see cref="Instances"/>.
        /// </summary>
        public const int MaxInstances = 100;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OriginServerHealthStatus()
        {
        }

        /// <summary>
        /// Create a health status snapshot from an origin server's runtime state.
        /// Reads the origin's state under its lock and computes the current in-progress uptime/downtime
        /// period on top of the banked totals.
        /// </summary>
        /// <param name="origin">Origin server. Cannot be null.</param>
        /// <returns>Health status snapshot.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="origin"/> is null.</exception>
        public static OriginServerHealthStatus FromOrigin(OriginServer origin)
        {
            if (origin == null) throw new ArgumentNullException(nameof(origin));

            OriginServerHealthStatus status = new OriginServerHealthStatus
            {
                Identifier = origin.Identifier,
                GUID = DeterministicGuid.FromString(origin.Identifier),
                Name = origin.Name,
                Hostname = origin.Hostname,
                Port = origin.Port,
                Type = origin.Type
            };

            OriginServer? drainSource = origin.DrainSource;
            status.Draining = drainSource != null;
            status.DrainStartedUtc = drainSource?.DrainStartedUtc;
            status.Parent = origin.Parent?.Identifier;
            status.Address = origin.Address?.ToString();
            status.SrvTarget = origin.SrvTarget;
            status.SrvPriority = origin.SrvPriority;
            status.SrvWeight = origin.SrvWeight;
            status.TcpConnections = origin.TcpConnections;

            IReadOnlyList<OriginServer> instances = origin.Instances;
            List<OriginServerHealthStatus>? snapshots = null;
            if (origin.Parent == null && (instances.Count > 0 || origin.Connection.Expands))
            {
                snapshots = new List<OriginServerHealthStatus>(instances.Count);
                foreach (OriginServer instance in instances) snapshots.Add(FromOrigin(instance));
                status.Instances = snapshots.Take(MaxInstances).ToList();
                status.InstanceCount = instances.Count;
                status.TcpConnections += instances.Sum(i => i.TcpConnections);
            }

            lock (origin.Lock)
            {
                if (origin.HasLatencySample) status.LatencyEwmaMs = origin.EwmaLatencyMs;
            }

            if (status.Instances != null && instances.Count > 0)
            {
                List<double> sampled = new List<double>();
                foreach (OriginServer instance in instances)
                {
                    lock (instance.Lock)
                    {
                        if (instance.HasLatencySample) sampled.Add(instance.EwmaLatencyMs);
                    }
                }
                status.LatencyEwmaMs = sampled.Any() ? sampled.Average() : null;
            }

            // A HealthFrom follower reports its source's state, read live.
            OriginServer owner = origin.StateOwner;
            if (!ReferenceEquals(owner, origin)) status.HealthFrom = owner.Identifier;

            lock (owner.Lock)
            {
                status.IsHealthy = owner.Healthy;
                status.FirstCheckUtc = owner.FirstCheckUtc;
                status.LastCheckUtc = owner.LastCheckUtc;
                status.LastHealthyUtc = owner.LastHealthyUtc;
                status.LastUnhealthyUtc = owner.LastUnhealthyUtc;
                status.LastStateChangeUtc = owner.LastStateChangeUtc;
                status.ConsecutiveSuccesses = owner.HealthCheckSuccess;
                status.ConsecutiveFailures = owner.HealthCheckFailure;
                status.LastError = owner.LastError;
                if (owner.EjectedUntilUtc.HasValue && owner.EjectedUntilUtc.Value > DateTime.UtcNow) status.EjectedUntilUtc = owner.EjectedUntilUtc;

                owner.ComputeUptime(DateTime.UtcNow, out long uptimeMs, out long downtimeMs);

                status.TotalUptimeMs = uptimeMs;
                status.TotalDowntimeMs = downtimeMs;

                long totalMs = uptimeMs + downtimeMs;
                status.UptimePercentage = totalMs > 0 ? (double)uptimeMs / totalMs * 100.0 : 0.0;

                status.History = new List<HealthCheckRecord>(owner.CheckHistory);
            }

            // An expanded origin is not checked itself: its own state is the one it had before expansion, so it reports
            // a summary of its instances instead.
            if (snapshots != null) SummarizeInstances(status, instances, snapshots);

            return status;
        }

        #endregion

        #region Private-Methods

        private static void SummarizeInstances(OriginServerHealthStatus status, IReadOnlyList<OriginServer> instances, List<OriginServerHealthStatus> snapshots)
        {
            int healthy = 0;
            for (int i = 0; i < snapshots.Count; i++)
            {
                if (snapshots[i].IsHealthy && !instances[i].AddressRemoved) healthy++;
            }

            status.HealthyInstanceCount = healthy;
            status.IsHealthy = healthy > 0;
            status.FirstCheckUtc = snapshots.Min(s => s.FirstCheckUtc);
            status.LastCheckUtc = snapshots.Max(s => s.LastCheckUtc);
            status.LastHealthyUtc = snapshots.Max(s => s.LastHealthyUtc);
            status.LastUnhealthyUtc = snapshots.Max(s => s.LastUnhealthyUtc);
            status.LastStateChangeUtc = snapshots.Max(s => s.LastStateChangeUtc);
            status.TotalUptimeMs = snapshots.Sum(s => s.TotalUptimeMs);
            status.TotalDowntimeMs = snapshots.Sum(s => s.TotalDowntimeMs);
            long totalMs = status.TotalUptimeMs + status.TotalDowntimeMs;
            status.UptimePercentage = totalMs > 0 ? (double)status.TotalUptimeMs / totalMs * 100.0 : 0.0;
            status.ConsecutiveSuccesses = null;
            status.ConsecutiveFailures = null;
            status.LastError = null;
            status.History = snapshots
                .SelectMany(s => s.History)
                .OrderBy(r => r.TimestampUtc)
                .TakeLast(HealthCheckService.MaxHistorySamples)
                .ToList();
        }

        #endregion
    }
}
