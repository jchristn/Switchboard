#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;

    /// <summary>
    /// <c>GET /analytics/gauges</c> (F4.5) and <c>GET /analytics/catalog</c> (F4.6).
    /// </summary>
    public sealed partial class AnalyticsQueryService
    {
        #region Public-Methods

        /// <summary>
        /// Sampled gauges over the window. Until the gauge sampler (F3) is wired through <see cref="GaugeSamples"/>,
        /// every requested gauge comes back as one series of gaps and the response is <c>Partial</c>.
        /// </summary>
        /// <param name="q">Parsed query (<see cref="AnalyticsViewEnum.Gauges"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Gauges.</returns>
        /// <exception cref="AnalyticsQueryException">Thrown when the window is invalid.</exception>
        public async Task<AnalyticsGaugesResponse> GaugesAsync(AnalyticsQuery q, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(q);
            DateTime now = _Clock();
            Window w = ResolveWindow(q, now);

            List<AnalyticsGaugeDefinition> definitions = new List<AnalyticsGaugeDefinition>();
            foreach (string name in q.Gauges)
            {
                AnalyticsGaugeDefinition? d = AnalyticsGaugeNames.Find(name);
                if (d != null) definitions.Add(d);
            }

            List<AnalyticsGaugeSample> samples = new List<AnalyticsGaugeSample>();
            if (GaugeSamples != null)
            {
                AnalyticsBucketQuery bq = BucketQuery(q, w, false, false, false, false);
                samples = await GaugeSamples(bq, definitions.Select(d => d.Name).ToList(), token).ConfigureAwait(false) ?? new List<AnalyticsGaugeSample>();
            }

            AnalyticsGaugesResponse response = new AnalyticsGaugesResponse { GroupBy = q.GroupBy, Top = q.Top };
            await FillWindowAsync(response, w, samples.Select(s => s.InstanceId), now, token).ConfigureAwait(false);
            if (GaugeSamples == null) response.Partial = true;

            int groupCount = 0;
            foreach (AnalyticsGaugeDefinition d in definitions)
            {
                bool grouped = q.GroupBy != AnalyticsDimensionEnum.None && (q.GroupBy == AnalyticsDimensionEnum.Instance || d.Dimensions.Contains(q.GroupBy));
                bool averaged = d.Unit == AnalyticsUnitEnum.Boolean || d.Unit == AnalyticsUnitEnum.Percent;

                Dictionary<string, List<AnalyticsGaugeSample>> groups = new Dictionary<string, List<AnalyticsGaugeSample>>(StringComparer.Ordinal);
                foreach (AnalyticsGaugeSample s in samples)
                {
                    if (!String.Equals(s.Gauge, d.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!MatchesGauge(q, d, s)) continue;
                    string group = grouped ? GaugeValue(s, q.GroupBy) : "";
                    if (!groups.TryGetValue(group, out List<AnalyticsGaugeSample>? list))
                    {
                        list = new List<AnalyticsGaugeSample>();
                        groups[group] = list;
                    }
                    list.Add(s);
                }

                if (groups.Count == 0)
                {
                    response.Series.Add(GaugeSeries(d, null, null, new List<AnalyticsGaugeSample>(), w, now, averaged));
                    continue;
                }

                List<AnalyticsGaugeSeries> built = new List<AnalyticsGaugeSeries>();
                foreach (KeyValuePair<string, List<AnalyticsGaugeSample>> g in groups)
                {
                    built.Add(GaugeSeries(d, grouped ? q.GroupBy : (AnalyticsDimensionEnum?)null, grouped ? g.Key : null, g.Value, w, now, averaged));
                }
                groupCount += built.Count;
                built.Sort((a, b) =>
                {
                    double av = a.Points.Max(p => p.Average ?? Double.MinValue);
                    double bv = b.Points.Max(p => p.Average ?? Double.MinValue);
                    int cmp = bv.CompareTo(av);
                    return cmp != 0 ? cmp : String.CompareOrdinal(a.Value, b.Value);
                });
                response.Series.AddRange(built.Take(q.Top));
            }
            response.GroupCount = groupCount;
            return response;
        }

        /// <summary>
        /// Filter values seen in the window, the instances, tiers, storage, and the gauge and counter definitions.
        /// </summary>
        /// <param name="q">Parsed query (<see cref="AnalyticsViewEnum.Catalog"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Catalog.</returns>
        /// <exception cref="AnalyticsQueryException">Thrown when the window is invalid.</exception>
        public async Task<AnalyticsCatalogResponse> CatalogAsync(AnalyticsQuery q, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(q);
            DateTime now = _Clock();
            Window w = ResolveWindow(q, now);
            AnalyticsSettings a = _Settings.Analytics;

            AnalyticsBucketQuery bq = BucketQuery(q, w, true, false, false, false);
            List<AnalyticsStoredBucket> buckets = await _Reader.ReadBucketsAsync(bq, token).ConfigureAwait(false);

            HashSet<string> instances = new HashSet<string>(StringComparer.Ordinal);
            HashSet<AnalyticsSeriesKey> keys = new HashSet<AnalyticsSeriesKey>();
            Dictionary<string, long> listeners = new Dictionary<string, long>(StringComparer.Ordinal);
            Dictionary<string, long> endpoints = new Dictionary<string, long>(StringComparer.Ordinal);
            Dictionary<string, long> tcpEndpoints = new Dictionary<string, long>(StringComparer.Ordinal);
            Dictionary<string, long> origins = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (AnalyticsStoredBucket bucket in buckets)
            {
                if (!bucket.Rollups.IsEmpty) instances.Add(bucket.InstanceId);
                foreach (AnalyticsSeriesRollup r in bucket.Rollups.Series.Values)
                {
                    keys.Add(r.Key);
                    AddCount(listeners, r.Key.Listener, r.Count);
                    AddCount(endpoints, r.Key.Endpoint, r.Count);
                    AddCount(tcpEndpoints, r.Key.TcpEndpoint, r.Count);
                    AddCount(origins, r.Key.Origin, r.Count);
                }
            }

            AnalyticsCatalogResponse response = new AnalyticsCatalogResponse
            {
                Enable = a.Enable,
                CaptureClients = a.CaptureClients,
                InstanceId = InstanceId,
                GrafanaUrl = (_Settings.Telemetry.Enable && _Settings.Telemetry.Metrics.Enable) || _Settings.Telemetry.Metrics.Prometheus.Enable ? _Settings.Telemetry.GrafanaUrl : null,
                Protocols = new List<AnalyticsProtocolEnum>(_AllProtocols),
                SeriesCount = keys.Count,
                OverflowedSeries = _Flush?.Recorder.OverflowedSeries ?? 0,
                Gauges = new List<AnalyticsGaugeDefinition>(AnalyticsGaugeNames.Definitions),
                Counters = new List<AnalyticsCounterDefinition>(AnalyticsCounterNames.Definitions),
                Settings = a
            };
            await FillWindowAsync(response, w, instances, now, token).ConfigureAwait(false);

            // Listeners: those with records, then the configured ones with none, while there is room.
            Dictionary<string, AnalyticsCatalogListener> configured = new Dictionary<string, AnalyticsCatalogListener>(StringComparer.OrdinalIgnoreCase);
            List<string> configuredOrder = new List<string>();
            if (_Settings.Listeners != null)
            {
                foreach (HttpListenerSettings h in _Settings.Listeners.Http.ToList())
                {
                    if (h?.Id == null || configured.ContainsKey(h.Id)) continue;
                    configured[h.Id] = new AnalyticsCatalogListener { Value = h.Id, Type = Models.ListenerTypeEnum.Http };
                    configuredOrder.Add(h.Id);
                }
                foreach (TcpListenerSettings t in _Settings.Listeners.Tcp.ToList())
                {
                    if (t?.Id == null || configured.ContainsKey(t.Id)) continue;
                    configured[t.Id] = new AnalyticsCatalogListener { Value = t.Id, Type = Models.ListenerTypeEnum.Tcp, MaxConnections = t.MaxConnections > 0 ? t.MaxConnections : (int?)null };
                    configuredOrder.Add(t.Id);
                }
            }
            List<AnalyticsCatalogListener> listenerRows = new List<AnalyticsCatalogListener>();
            foreach (KeyValuePair<string, long> kvp in Ordered(listeners))
            {
                configured.TryGetValue(kvp.Key, out AnalyticsCatalogListener? c);
                AnalyticsProtocolEnum? protocol = keys.Where(k => String.Equals(k.Listener, kvp.Key, StringComparison.Ordinal)).Select(k => (AnalyticsProtocolEnum?)k.Protocol).FirstOrDefault();
                bool tcp = c != null ? c.Type == Models.ListenerTypeEnum.Tcp : protocol == AnalyticsProtocolEnum.Tcp || protocol == AnalyticsProtocolEnum.TcpProxyV2;
                listenerRows.Add(new AnalyticsCatalogListener
                {
                    Value = kvp.Key,
                    Type = tcp ? Models.ListenerTypeEnum.Tcp : Models.ListenerTypeEnum.Http,
                    Count = kvp.Value,
                    MaxConnections = c?.MaxConnections
                });
            }
            foreach (string id in configuredOrder)
            {
                if (listenerRows.Any(l => String.Equals(l.Value, id, StringComparison.OrdinalIgnoreCase))) continue;
                listenerRows.Add(configured[id]);
            }
            response.ListenerCount = listenerRows.Count;
            response.Listeners = listenerRows.Take(MaxCatalogValues).ToList();

            response.Endpoints = CatalogValues(endpoints, out int endpointCount);
            response.EndpointCount = endpointCount;
            response.TcpEndpoints = CatalogValues(tcpEndpoints, out int tcpEndpointCount);
            response.TcpEndpointCount = tcpEndpointCount;
            response.Origins = CatalogValues(origins, out int originCount);
            response.OriginCount = originCount;

            foreach (int tier in AnalyticsTiers.Minutes)
            {
                response.Tiers.Add(new AnalyticsTierInfo
                {
                    Resolution = AnalyticsTiers.Resolution(tier),
                    BucketMinutes = tier,
                    BucketSeconds = tier * 60,
                    RetentionHours = (int)AnalyticsTiers.Retention(a, tier).TotalHours,
                    OldestBucketUtc = await _Driver.ReadAnalyticsOldestBucketAsync(tier, token).ConfigureAwait(false)
                });
            }
            response.StoredBytes = await _Driver.ReadAnalyticsStoredBytesAsync(token).ConfigureAwait(false);
            return response;
        }

        #endregion

        #region Private-Methods

        private static bool MatchesGauge(AnalyticsQuery q, AnalyticsGaugeDefinition d, AnalyticsGaugeSample s)
        {
            if (q.Instances.Count > 0 && !q.Instances.Contains(s.InstanceId)) return false;
            if (q.Listeners.Count > 0 && d.Dimensions.Contains(AnalyticsDimensionEnum.Listener)
                && !q.Listeners.Any(l => String.Equals(l, s.Listener, StringComparison.OrdinalIgnoreCase))) return false;
            if (q.Protocols.Count > 0 && d.Dimensions.Contains(AnalyticsDimensionEnum.Protocol)
                && !q.Protocols.Any(p => String.Equals(p.ToString(), s.Protocol, StringComparison.Ordinal))) return false;
            if (d.Dimensions.Contains(AnalyticsDimensionEnum.Endpoint) && !MatchesValue(q.Endpoints, s.Endpoint)) return false;
            if (d.Dimensions.Contains(AnalyticsDimensionEnum.Origin) && !MatchesValue(q.Origins, s.Origin)) return false;
            if (d.Dimensions.Contains(AnalyticsDimensionEnum.Certificate) && !MatchesValue(q.Certificates, s.Certificate)) return false;
            return true;
        }

        private static string GaugeValue(AnalyticsGaugeSample s, AnalyticsDimensionEnum dimension)
        {
            string? value;
            switch (dimension)
            {
                case AnalyticsDimensionEnum.Instance: value = s.InstanceId; break;
                case AnalyticsDimensionEnum.Listener: value = s.Listener; break;
                case AnalyticsDimensionEnum.Protocol: value = s.Protocol; break;
                case AnalyticsDimensionEnum.Endpoint: value = s.Endpoint; break;
                case AnalyticsDimensionEnum.Origin: value = s.Origin; break;
                case AnalyticsDimensionEnum.Certificate: value = s.Certificate; break;
                default: value = null; break;
            }
            return String.IsNullOrEmpty(value) ? NoneName : value;
        }

        // One series: per bucket, the samples of one instance and dimension combination are combined by summing
        // (Instance scope sums instances), or averaging for 0-or-1 and percent gauges.
        private static AnalyticsGaugeSeries GaugeSeries(AnalyticsGaugeDefinition d, AnalyticsDimensionEnum? dimension, string? value, List<AnalyticsGaugeSample> samples, Window w, DateTime now, bool averaged)
        {
            AnalyticsGaugeSeries series = new AnalyticsGaugeSeries
            {
                Gauge = d.Name,
                Dimension = dimension,
                Value = value,
                Scope = d.Scope,
                Kind = d.Kind,
                Unit = d.Unit
            };
            List<AnalyticsGaugeSample>[] perPoint = new List<AnalyticsGaugeSample>[w.Points];
            foreach (AnalyticsGaugeSample s in samples)
            {
                int index = w.IndexOf(s.BucketStartUtc);
                if (index < 0 || s.Count <= 0) continue;
                (perPoint[index] ??= new List<AnalyticsGaugeSample>()).Add(s);
            }
            for (int i = 0; i < w.Points; i++)
            {
                DateTime start = w.StartOf(i);
                AnalyticsGaugePoint p = new AnalyticsGaugePoint { BucketStartUtc = start, Open = IsOpen(w, start, now) };
                List<AnalyticsGaugeSample>? parts = perPoint[i];
                if (parts != null && parts.Count > 0)
                {
                    double sum = parts.Sum(s => s.Sum);
                    if (averaged)
                    {
                        long count = parts.Sum(s => s.Count);
                        p.SampleCount = count;
                        p.Last = Round(parts.Average(s => s.Last));
                        p.Min = Round(parts.Min(s => s.Min));
                        p.Max = Round(parts.Max(s => s.Max));
                        p.Sum = Round(sum);
                        p.Average = Round(sum / count);
                    }
                    else
                    {
                        long count = parts.Max(s => s.Count);
                        p.SampleCount = count;
                        p.Last = Round(parts.Sum(s => s.Last));
                        p.Min = Round(parts.Sum(s => s.Min));
                        p.Max = Round(parts.Sum(s => s.Max));
                        p.Sum = Round(sum);
                        p.Average = Round(sum / count);
                    }
                }
                series.Points.Add(p);
            }
            return series;
        }

        private static void AddCount(Dictionary<string, long> counts, string? value, long count)
        {
            if (String.IsNullOrEmpty(value) || value == NoneName) return;
            counts.TryGetValue(value, out long current);
            counts[value] = current + count;
        }

        private static IEnumerable<KeyValuePair<string, long>> Ordered(Dictionary<string, long> counts)
        {
            return counts.OrderByDescending(kvp => kvp.Value).ThenBy(kvp => kvp.Key, StringComparer.Ordinal);
        }

        private static List<AnalyticsCatalogValue> CatalogValues(Dictionary<string, long> counts, out int total)
        {
            total = counts.Count;
            return Ordered(counts).Take(MaxCatalogValues).Select(kvp => new AnalyticsCatalogValue { Value = kvp.Key, Count = kvp.Value }).ToList();
        }

        #endregion
    }
}
