#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using WatsonWebserver.Core;

    /// <summary>
    /// <c>GET /analytics/live</c> (F5): this instance read from memory now.
    /// </summary>
    public sealed partial class AnalyticsQueryService
    {
        #region Public-Members

        /// <summary>
        /// Most listeners, draining origins, and other instances in the live response.
        /// </summary>
        public const int MaxLiveItems = 100;

        /// <summary>
        /// Most connection rows in the live response.
        /// </summary>
        public const int MaxLiveConnections = 500;

        /// <summary>
        /// Minutes of gauge samples read back for the other instances' state and open connections.
        /// </summary>
        public const int OtherInstanceSampleMinutes = 3;

        /// <summary>
        /// This instance's HTTP listeners; null for none.
        /// </summary>
        public Func<IReadOnlyList<GatewayListener>>? HttpListeners { get; set; } = null;

        /// <summary>
        /// This instance's TCP listener hosts; null for none.
        /// </summary>
        public Func<IReadOnlyList<TcpListenerHost>>? TcpListeners { get; set; } = null;

        /// <summary>
        /// The TCP proxy (open sessions per listener and PROXY protocol); null for none.
        /// </summary>
        public TcpProxyService? TcpProxy { get; set; } = null;

        /// <summary>
        /// The gateway (open WebSocket tunnels and server-sent event streams); null for none.
        /// </summary>
        public GatewayService? Gateway { get; set; } = null;

        /// <summary>
        /// This instance's readiness; null reports <c>Ready</c>.
        /// </summary>
        public InstanceReadiness? Readiness { get; set; } = null;

        #endregion

        #region Private-Members

        private static readonly IReadOnlyList<string> _OtherInstanceGauges = new List<string>
        {
            AnalyticsGaugeNames.InstanceReady,
            AnalyticsGaugeNames.InstanceDrained,
            AnalyticsGaugeNames.InstanceShuttingDown,
            AnalyticsGaugeNames.ConnectionsOpen
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// The present: request rate over the last 10 seconds, requests in flight, open connections, draining origins,
        /// this instance's readiness, and the other instances from their latest stored data. Makes no call to other
        /// instances.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Live view.</returns>
        public async Task<AnalyticsLiveResponse> LiveAsync(CancellationToken token = default)
        {
            DateTime now = _Clock();
            AnalyticsRecorder? recorder = _Flush?.Recorder;
            InstanceStateEnum state = Readiness?.State ?? InstanceStateEnum.Ready;
            AnalyticsLiveResponse response = new AnalyticsLiveResponse
            {
                AsOfUtc = now,
                InstanceId = InstanceId,
                State = state,
                RequestsPerSecond = Round(recorder?.LiveRequestsPerSecond ?? 0),
                WebSocketTunnelsOpen = Gateway?.WebSocketTunnelsOpen ?? 0,
                SseStreamsOpen = Gateway?.SseStreamsOpen ?? 0
            };

            List<AnalyticsLiveListener> listeners = new List<AnalyticsLiveListener>();
            List<AnalyticsLiveConnection> connections = new List<AnalyticsLiveConnection>();
            long httpInFlight = 0;
            long tcpOpen = 0;

            IReadOnlyList<GatewayListener> http = HttpListeners?.Invoke() ?? new List<GatewayListener>();
            foreach (GatewayListener l in http)
            {
                string id = l.Id ?? "";
                long inFlight = l.InFlightRequests;
                httpInFlight += inFlight;
                long h1 = 0;
                long h2 = 0;
                long h3 = 0;
                long open = 0;
                WebserverStatistics? stats = l.Webserver?.Statistics;
                if (stats != null)
                {
                    h1 = stats.ActiveHttp1ConnectionCount;
                    h2 = stats.ActiveHttp2StreamCount;
                    h3 = stats.ActiveHttp3StreamCount;
                    open = stats.ActiveConnectionCount;
                }
                long p1 = PeakLastHour(recorder, id, AnalyticsProtocolEnum.Http11, h1, stats != null);
                long p2 = PeakLastHour(recorder, id, AnalyticsProtocolEnum.Http2, h2, stats != null);
                long p3 = PeakLastHour(recorder, id, AnalyticsProtocolEnum.Http3, h3, stats != null);
                listeners.Add(new AnalyticsLiveListener
                {
                    ListenerId = id,
                    Type = ListenerTypeEnum.Http,
                    Bound = l.IsBound,
                    RequestsPerSecond = Round(recorder?.LiveListenerRequestsPerSecond(id) ?? 0),
                    ActiveRequests = inFlight,
                    OpenConnections = open,
                    PeakConnectionsLastHour = Math.Max(open, Math.Max(p1, Math.Max(p2, p3))),
                    MaxConnections = null
                });
                AddConnection(connections, id, AnalyticsProtocolEnum.Http11, h1, p1);
                AddConnection(connections, id, AnalyticsProtocolEnum.Http2, h2, p2);
                AddConnection(connections, id, AnalyticsProtocolEnum.Http3, h3, p3);
            }

            List<TcpActiveSession> sessions = TcpProxy?.ActiveSessions() ?? new List<TcpActiveSession>();
            IReadOnlyList<TcpListenerHost> tcp = TcpListeners?.Invoke() ?? new List<TcpListenerHost>();
            foreach (TcpListenerHost t in tcp)
            {
                long open = t.OpenConnections;
                tcpOpen += open;
                TcpListenerSettings? settings = _Settings.Listeners?.Tcp.ToList().FirstOrDefault(s => String.Equals(s?.Id, t.Id, StringComparison.OrdinalIgnoreCase));
                List<TcpActiveSession> mine = sessions.Where(s => String.Equals(s.ListenerId, t.Id, StringComparison.OrdinalIgnoreCase)).ToList();
                long plain = mine.Count(s => !s.ProxyProtocol);
                long proxied = mine.Count(s => s.ProxyProtocol);
                long tcpPeak = PeakLastHour(recorder, t.Id, AnalyticsProtocolEnum.Tcp, plain, false);
                long proxyPeak = PeakLastHour(recorder, t.Id, AnalyticsProtocolEnum.TcpProxyV2, proxied, false);
                listeners.Add(new AnalyticsLiveListener
                {
                    ListenerId = t.Id,
                    Type = ListenerTypeEnum.Tcp,
                    Bound = t.IsBound,
                    RequestsPerSecond = Round(recorder?.LiveListenerRequestsPerSecond(t.Id) ?? 0),
                    ActiveRequests = open,
                    OpenConnections = open,
                    PeakConnectionsLastHour = Math.Max(open, Math.Max(tcpPeak, proxyPeak)),
                    MaxConnections = settings != null && settings.MaxConnections > 0 ? settings.MaxConnections : (int?)null
                });
                AddConnection(connections, t.Id, AnalyticsProtocolEnum.Tcp, plain, tcpPeak);
                AddConnection(connections, t.Id, AnalyticsProtocolEnum.TcpProxyV2, proxied, proxyPeak);
            }

            listeners.Sort((a, b) => String.CompareOrdinal(a.ListenerId, b.ListenerId));
            response.ListenerCount = listeners.Count;
            response.Listeners = listeners.Take(MaxLiveItems).ToList();
            response.ActiveRequests = httpInFlight + tcpOpen;
            response.OpenConnections = listeners.Sum(l => l.OpenConnections);
            connections.Sort((a, b) =>
            {
                int cmp = String.CompareOrdinal(a.ListenerId, b.ListenerId);
                return cmp != 0 ? cmp : a.Protocol.CompareTo(b.Protocol);
            });
            response.ConnectionCount = connections.Count;
            response.Connections = connections.Take(MaxLiveConnections).ToList();

            // Draining origins.
            List<OriginServer> origins = _Settings.Origins != null ? _Settings.Origins.ToList() : new List<OriginServer>();
            List<ApiEndpoint> endpoints = _Settings.Endpoints != null ? _Settings.Endpoints.ToList() : new List<ApiEndpoint>();
            List<AnalyticsLiveDrainingOrigin> draining = new List<AnalyticsLiveDrainingOrigin>();
            foreach (OriginServer origin in origins)
            {
                if (origin == null || !origin.IsDraining) continue;
                OriginDrainStatus status = OriginDrainStatus.FromOrigin(origin, origins, endpoints, now);
                draining.Add(new AnalyticsLiveDrainingOrigin
                {
                    Identifier = status.Identifier,
                    DrainStartedUtc = status.DrainStartedUtc,
                    InFlightRequests = status.InFlightRequests,
                    TcpConnections = status.TcpConnections,
                    WebSocketConnections = status.WebSocketConnections,
                    DeadlineUtc = status.DeadlineUtc,
                    AffinityPinsUntilUtc = status.AffinityPinsUntilUtc,
                    Idle = status.Idle
                });
            }
            draining.Sort((a, b) => String.CompareOrdinal(a.Identifier, b.Identifier));
            response.DrainingOriginCount = draining.Count;
            response.DrainingOrigins = draining.Take(MaxLiveItems).ToList();

            response.InstanceDrain = new AnalyticsLiveInstanceDrain
            {
                State = state,
                ChangedUtc = Readiness?.ChangedUtc ?? now,
                InFlightRequests = httpInFlight,
                TcpConnections = tcpOpen
            };

            await FillOtherInstancesAsync(response, now, token).ConfigureAwait(false);
            return response;
        }

        #endregion

        #region Private-Methods

        private static void AddConnection(List<AnalyticsLiveConnection> connections, string listenerId, AnalyticsProtocolEnum protocol, long open, long peak)
        {
            if (open <= 0 && peak <= 0) return;
            connections.Add(new AnalyticsLiveConnection { ListenerId = listenerId, Protocol = protocol, Open = open, PeakLastHour = Math.Max(open, peak) });
        }

        // The highest open count of a listener and protocol over the last hour, from the recorder's connection tracker:
        // exact for TCP (counted on accept and close); for HTTP the highest level read by the gauge sampler or here
        // (observe is true: the web server counts open connections but raises no close event).
        private static long PeakLastHour(AnalyticsRecorder? recorder, string listenerId, AnalyticsProtocolEnum protocol, long open, bool observe)
        {
            if (recorder == null) return open;
            AnalyticsOpenCell cell = recorder.Connections.Cell(listenerId, protocol.ToString());
            if (observe) cell.ObserveLevel(open);
            return Math.Max(open, cell.PeakLastHour);
        }

        // The other instances: liveness from their last flush, the request rate from their latest complete minute, and
        // state and open connections from their newest gauge samples (null when they sampled nothing lately).
        private async Task FillOtherInstancesAsync(AnalyticsLiveResponse response, DateTime now, CancellationToken token)
        {
            List<AnalyticsInstanceInfo> known = await _Reader.ReadInstancesAsync(token).ConfigureAwait(false);
            List<AnalyticsInstanceInfo> others = known
                .Where(i => !String.Equals(i.InstanceId, InstanceId, StringComparison.Ordinal))
                .OrderBy(i => i.InstanceId, StringComparer.Ordinal)
                .ToList();
            response.OtherInstanceCount = others.Count;
            if (others.Count == 0) return;
            others = others.Take(MaxLiveItems).ToList();

            DateTime minute = AnalyticsTiers.Floor(now, 1).AddMinutes(-1);
            AnalyticsBucketQuery bq = new AnalyticsBucketQuery
            {
                BucketMinutes = 1,
                FromUtc = minute,
                ToUtc = minute.AddMinutes(1),
                Instances = others.Select(i => i.InstanceId).ToList(),
                IncludeSeries = true,
                IncludeSetup = false,
                IncludeCounters = false,
                IncludeDimensions = false
            };
            List<AnalyticsStoredBucket> buckets = await _Driver.ReadAnalyticsBucketsAsync(bq, token).ConfigureAwait(false);
            Dictionary<string, long> counts = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (AnalyticsStoredBucket bucket in buckets)
            {
                long sum = bucket.Rollups.Series.Values.Sum(r => r.Count);
                counts.TryGetValue(bucket.InstanceId, out long current);
                counts[bucket.InstanceId] = current + sum;
            }

            AnalyticsBucketQuery sampleQuery = new AnalyticsBucketQuery
            {
                BucketMinutes = 1,
                FromUtc = AnalyticsTiers.Floor(now, 1).AddMinutes(-OtherInstanceSampleMinutes),
                ToUtc = AnalyticsTiers.Floor(now, 1).AddMinutes(1),
                Instances = others.Select(i => i.InstanceId).ToList()
            };
            List<AnalyticsGaugeSample> samples = await _Reader.ReadGaugeSamplesAsync(sampleQuery, _OtherInstanceGauges, token).ConfigureAwait(false);

            foreach (AnalyticsInstanceInfo info in others)
            {
                bool alive = info.IsAlive(now);
                counts.TryGetValue(info.InstanceId, out long count);
                List<AnalyticsGaugeSample> own = samples.Where(x => String.Equals(x.InstanceId, info.InstanceId, StringComparison.Ordinal)).ToList();
                response.OtherInstances.Add(new AnalyticsLiveInstance
                {
                    InstanceId = info.InstanceId,
                    IsAlive = alive,
                    LastSampleUtc = info.LastFlushUtc,
                    State = alive ? StateFromSamples(own) : null,
                    RequestsPerSecond = alive ? Round(count / 60.0) : (double?)null,
                    OpenConnections = alive ? OpenFromSamples(own) : null
                });
            }
        }

        /// <summary>
        /// An instance's state from the newest bucket of its <c>Instance*</c> gauge samples: shutting down, drained, ready,
        /// or starting (sampled, but none of the three). Null without a sample.
        /// </summary>
        /// <param name="samples">The instance's samples of the state and connection gauges.</param>
        /// <returns>State, or null.</returns>
        internal static InstanceStateEnum? StateFromSamples(IReadOnlyList<AnalyticsGaugeSample> samples)
        {
            List<AnalyticsGaugeSample> state = Newest(samples.Where(x => x.Gauge == AnalyticsGaugeNames.InstanceReady
                || x.Gauge == AnalyticsGaugeNames.InstanceDrained
                || x.Gauge == AnalyticsGaugeNames.InstanceShuttingDown));
            if (state.Count == 0) return null;
            if (state.Any(x => x.Gauge == AnalyticsGaugeNames.InstanceShuttingDown && x.Last >= 1)) return InstanceStateEnum.ShuttingDown;
            if (state.Any(x => x.Gauge == AnalyticsGaugeNames.InstanceDrained && x.Last >= 1)) return InstanceStateEnum.Drained;
            if (state.Any(x => x.Gauge == AnalyticsGaugeNames.InstanceReady && x.Last >= 1)) return InstanceStateEnum.Ready;
            return InstanceStateEnum.Starting;
        }

        /// <summary>
        /// An instance's open client connections from the newest bucket of its <c>ConnectionsOpen</c> samples, summed over
        /// its listeners and protocols. Null without a sample.
        /// </summary>
        /// <param name="samples">The instance's samples of the state and connection gauges.</param>
        /// <returns>Open connections, or null.</returns>
        internal static long? OpenFromSamples(IReadOnlyList<AnalyticsGaugeSample> samples)
        {
            List<AnalyticsGaugeSample> open = Newest(samples.Where(x => x.Gauge == AnalyticsGaugeNames.ConnectionsOpen));
            if (open.Count == 0) return null;
            return (long)Math.Round(open.Sum(x => x.Last));
        }

        private static List<AnalyticsGaugeSample> Newest(IEnumerable<AnalyticsGaugeSample> samples)
        {
            List<AnalyticsGaugeSample> list = samples.Where(x => x.Count > 0).ToList();
            if (list.Count == 0) return list;
            DateTime newest = list.Max(x => x.BucketStartUtc);
            return list.Where(x => x.BucketStartUtc == newest).ToList();
        }

        #endregion
    }
}
