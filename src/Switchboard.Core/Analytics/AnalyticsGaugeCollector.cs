#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using Switchboard.Core.Models;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using WatsonWebserver.Core;

    /// <summary>
    /// Reads the gauges of the catalog (ANALYTICS.md, Gauges) from existing state: the recorder's open trackers, the
    /// origins, the instance state, the process, and the optional sources set on this object. Nothing here runs on a
    /// request path. A source left null is not sampled. Delta gauges (<c>ConnectionsOpened</c>, <c>ConnectionsClosed</c>,
    /// <c>GcPauseMs</c>) read the change since the previous <see cref="Collect"/>. Call <see cref="Collect"/> from one
    /// thread at a time.
    /// </summary>
    public sealed class AnalyticsGaugeCollector
    {
        #region Public-Members

        /// <summary>
        /// The instance's readiness; null leaves out <c>InstanceReady</c>, <c>InstanceDrained</c>, and
        /// <c>InstanceShuttingDown</c>.
        /// </summary>
        public InstanceReadiness? Readiness { get; set; } = null;

        /// <summary>
        /// Whether the shared state store answers; null leaves out <c>SharedStoreUp</c>.
        /// </summary>
        public Func<bool>? SharedStoreUp { get; set; } = null;

        /// <summary>
        /// History rows queued for the writers (request history, TCP session history, and management history together);
        /// null leaves out <c>HistoryQueueDepth</c>.
        /// </summary>
        public Func<long>? HistoryQueueDepth { get; set; } = null;

        /// <summary>
        /// Size of the whole database as last measured (null until measured); null leaves out <c>DatabaseBytes</c>.
        /// </summary>
        public Func<long?>? DatabaseBytes { get; set; } = null;

        /// <summary>
        /// Learned affinity sessions by origin; null leaves out <c>AffinitySessions</c>.
        /// </summary>
        public Func<IReadOnlyDictionary<string, long>>? AffinitySessions { get; set; } = null;

        /// <summary>
        /// Extra certificates Switchboard holds besides the listeners' (for example an ACME certificate not yet served);
        /// null adds none.
        /// </summary>
        public Func<IEnumerable<X509Certificate2>>? Certificates { get; set; } = null;

        /// <summary>
        /// The HTTP listeners, whose web server statistics give the open connections per protocol (HTTP/1.1 connections,
        /// HTTP/2 and HTTP/3 streams, as the live route reads them); null leaves out the HTTP <c>ConnectionsOpen</c>.
        /// </summary>
        public Func<IReadOnlyList<GatewayListener>>? HttpListeners { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly AnalyticsRecorder _Recorder;
        private readonly SwitchboardSettings _Settings;
        private readonly DateTime _StartedUtc;
        private readonly Func<DateTime> _Clock;
        private readonly Process _Process = Process.GetCurrentProcess();
        private TimeSpan _LastCpu = TimeSpan.Zero;
        private DateTime _LastCpuUtc = DateTime.MinValue;
        private TimeSpan _LastGcPause = TimeSpan.Zero;
        private long _LastGcCollections = 0;
        private bool _Primed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="recorder">Recorder whose trackers are read.</param>
        /// <param name="settings">Live settings (origins, listeners).</param>
        /// <param name="startedUtc">When the instance started, UTC.</param>
        /// <param name="clock">UTC clock; null uses <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="recorder"/> or <paramref name="settings"/> is null.</exception>
        public AnalyticsGaugeCollector(AnalyticsRecorder recorder, SwitchboardSettings settings, DateTime startedUtc, Func<DateTime>? clock = null)
        {
            _Recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _StartedUtc = startedUtc;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read every gauge.
        /// </summary>
        /// <returns>Readings.</returns>
        public List<AnalyticsGaugeReading> Collect()
        {
            DateTime now = _Clock();
            List<AnalyticsGaugeReading> readings = new List<AnalyticsGaugeReading>();

            Dictionary<string, WebserverStatistics> httpStats = new Dictionary<string, WebserverStatistics>(StringComparer.Ordinal);
            IReadOnlyList<GatewayListener>? http = HttpListeners?.Invoke();
            if (http != null)
            {
                foreach (GatewayListener l in http)
                {
                    WebserverStatistics? stats = l?.Webserver?.Statistics;
                    if (l?.Id != null && stats != null) httpStats[l.Id] = stats;
                }
            }

            foreach (AnalyticsOpenSnapshot s in _Recorder.Connections.Drain())
            {
                string listener = s.Key.Listener;
                string protocol = s.Key.Dimension;
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.ConnectionsOpened, s.Opened, listener, protocol));
                if (!s.TracksOpen)
                {
                    // HTTP: the web server counts open connections but raises no close event, so the level is read.
                    if (httpStats.TryGetValue(listener, out WebserverStatistics? stats))
                    {
                        long open = HttpOpen(stats, protocol);
                        _Recorder.Connections.Cell(listener, protocol).ObserveLevel(open);
                        readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.ConnectionsOpen, open, listener, protocol));
                    }
                    continue;
                }
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.ConnectionsOpen, s.Current, listener, protocol));
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.ConnectionsPeak, s.Peak, listener, protocol));
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.ConnectionsClosed, s.Closed, listener, protocol));
            }
            foreach (AnalyticsOpenSnapshot s in _Recorder.WebSocketTunnels.Drain())
            {
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.WebSocketTunnelsOpen, s.Current, s.Key.Listener, null, s.Key.Dimension));
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.WebSocketTunnelsOpened, s.Opened, s.Key.Listener, null, s.Key.Dimension));
            }
            foreach (AnalyticsOpenSnapshot s in _Recorder.SseStreams.Drain())
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.SseStreamsOpen, s.Current, s.Key.Listener, null, s.Key.Dimension));

            CollectOrigins(readings, now);

            InstanceReadiness? readiness = Readiness;
            if (readiness != null)
            {
                InstanceStateEnum state = readiness.State;
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.InstanceReady, state == InstanceStateEnum.Ready ? 1 : 0));
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.InstanceDrained, state == InstanceStateEnum.Drained ? 1 : 0));
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.InstanceShuttingDown, state == InstanceStateEnum.ShuttingDown ? 1 : 0));
            }
            readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.InstanceUptimeSeconds, Math.Max(0, Math.Floor((now - _StartedUtc).TotalSeconds))));

            Func<bool>? storeUp = SharedStoreUp;
            if (storeUp != null) readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.SharedStoreUp, storeUp() ? 1 : 0));

            CollectCertificates(readings, now);
            CollectProcess(readings, now);

            Func<long>? historyDepth = HistoryQueueDepth;
            if (historyDepth != null) readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.HistoryQueueDepth, historyDepth()));

            long? databaseBytes = DatabaseBytes?.Invoke();
            if (databaseBytes.HasValue) readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.DatabaseBytes, databaseBytes.Value));

            _Primed = true;
            return readings;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Open HTTP connections of one protocol from a listener's web server statistics (HTTP/2 and HTTP/3 as streams).
        /// </summary>
        /// <param name="stats">Statistics.</param>
        /// <param name="protocol">Protocol name.</param>
        /// <returns>Open count.</returns>
        internal static long HttpOpen(WebserverStatistics stats, string? protocol)
        {
            if (String.Equals(protocol, nameof(Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.Http2), StringComparison.Ordinal)) return stats.ActiveHttp2StreamCount;
            if (String.Equals(protocol, nameof(Switchboard.Core.Models.Analytics.AnalyticsProtocolEnum.Http3), StringComparison.Ordinal)) return stats.ActiveHttp3StreamCount;
            return stats.ActiveHttp1ConnectionCount;
        }

        private void CollectOrigins(List<AnalyticsGaugeReading> readings, DateTime now)
        {
            List<OriginServer>? origins = _Settings.Origins;
            if (origins == null) return;
            List<OriginServer> copy;
            try
            {
                copy = new List<OriginServer>(origins);
            }
            catch (InvalidOperationException)
            {
                return;
            }

            IReadOnlyDictionary<string, long>? affinity = null;
            Func<IReadOnlyDictionary<string, long>>? affinitySource = AffinitySessions;
            if (affinitySource != null) affinity = affinitySource();

            foreach (OriginServer origin in copy)
            {
                if (origin == null || String.IsNullOrEmpty(origin.Identifier)) continue;
                IReadOnlyList<OriginServer> instances = origin.Instances;
                List<OriginServer> members = new List<OriginServer>();
                if (instances.Count == 0) members.Add(origin);
                else members.AddRange(instances);

                bool draining = origin.IsDraining;
                bool anyHealthy = false;
                bool allEjected = members.Count > 0;
                bool anyChecked = false;
                long active = 0;
                long pending = 0;
                long tcp = 0;
                foreach (OriginServer member in members)
                {
                    OriginServer owner = member.StateOwner;
                    bool ejected;
                    bool healthy;
                    lock (owner.Lock)
                    {
                        ejected = owner.EjectedUntilUtc.HasValue && owner.EjectedUntilUtc.Value > now;
                        healthy = owner.Healthy;
                        if (owner.FirstCheckUtc.HasValue) anyChecked = true;
                    }
                    if (!ejected && healthy) anyHealthy = true;
                    if (!ejected) allEjected = false;
                    active += Volatile.Read(ref member.ActiveRequests);
                    pending += Volatile.Read(ref member.PendingRequests);
                    tcp += member.TcpConnections;
                }

                string id = origin.Identifier;
                int stateHealthy = 0;
                int stateUnhealthy = 0;
                int stateEjected = 0;
                int stateDraining = 0;
                if (draining) stateDraining = 1;
                else if (allEjected) stateEjected = 1;
                else if (anyHealthy) stateHealthy = 1;
                else stateUnhealthy = 1;

                // Before its first completed health check an origin's state is unknown, not unhealthy: no state
                // reading, so the bucket is a gap. Draining and ejection are known without a check.
                if (anyChecked || stateDraining == 1 || stateEjected == 1)
                {
                    readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.OriginHealthy, stateHealthy, origin: id));
                    readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.OriginUnhealthy, stateUnhealthy, origin: id));
                    readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.OriginEjected, stateEjected, origin: id));
                    readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.OriginDraining, stateDraining, origin: id));
                }
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.OriginActiveRequests, active, origin: id));
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.OriginPendingRequests, pending, origin: id));
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.OriginTcpConnections, tcp, origin: id));
                if (affinity != null)
                {
                    affinity.TryGetValue(id, out long sessions);
                    readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.AffinitySessions, sessions, origin: id));
                }
            }
        }

        private void CollectCertificates(List<AnalyticsGaugeReading> readings, DateTime now)
        {
            List<X509Certificate2> certificates = new List<X509Certificate2>();
            if (_Settings.Listeners?.Http != null)
            {
                foreach (HttpListenerSettings listener in _Settings.Listeners.Http)
                {
                    X509Certificate2? cert = listener?.Ssl?.SslCertificate;
                    if (cert != null) certificates.Add(cert);
                }
            }
            X509Certificate2? management = _Settings.Management?.Ssl?.SslCertificate;
            if (management != null) certificates.Add(management);
            Func<IEnumerable<X509Certificate2>>? extra = Certificates;
            if (extra != null)
            {
                foreach (X509Certificate2 cert in extra())
                {
                    if (cert != null) certificates.Add(cert);
                }
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (X509Certificate2 cert in certificates)
            {
                string name;
                DateTime notAfter;
                try
                {
                    if (!seen.Add(cert.Thumbprint)) continue;
                    name = cert.GetNameInfo(X509NameType.DnsName, false);
                    if (String.IsNullOrEmpty(name)) name = cert.GetNameInfo(X509NameType.SimpleName, false);
                    notAfter = cert.NotAfter.ToUniversalTime();
                }
                catch (System.Security.Cryptography.CryptographicException)
                {
                    continue;
                }
                if (String.IsNullOrEmpty(name)) continue;
                double days = Math.Floor((notAfter - now).TotalDays * 100) / 100;
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.CertificateDaysToExpiry, days, certificate: name));
            }
        }

        private void CollectProcess(List<AnalyticsGaugeReading> readings, DateTime now)
        {
            try
            {
                _Process.Refresh();
                TimeSpan cpu = _Process.TotalProcessorTime;
                if (_Primed && _LastCpuUtc != DateTime.MinValue && now > _LastCpuUtc)
                {
                    double percent = (cpu - _LastCpu).TotalMilliseconds / (now - _LastCpuUtc).TotalMilliseconds * 100.0;
                    readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.ProcessCpuPercent, Math.Round(Math.Max(0, percent), 2)));
                }
                _LastCpu = cpu;
                _LastCpuUtc = now;
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.ProcessWorkingSetBytes, _Process.WorkingSet64));
                readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.ProcessHandles, _Process.HandleCount));
            }
            catch (InvalidOperationException)
            {
            }
            catch (NotSupportedException)
            {
            }

            readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.GcHeapBytes, GC.GetTotalMemory(false)));
            TimeSpan pause = GC.GetTotalPauseDuration();
            if (_Primed) readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.GcPauseMs, Math.Max(0, (pause - _LastGcPause).TotalMilliseconds)));
            _LastGcPause = pause;
            // Every collection collects generation 0, so its count is the number of collections of any generation.
            long collections = GC.CollectionCount(0);
            if (_Primed) readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.GcCollections, Math.Max(0, collections - _LastGcCollections)));
            _LastGcCollections = collections;
            readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.ThreadPoolQueueLength, ThreadPool.PendingWorkItemCount));
            readings.Add(new AnalyticsGaugeReading(AnalyticsGaugeNames.ThreadPoolThreads, ThreadPool.ThreadCount));
        }

        #endregion
    }
}
