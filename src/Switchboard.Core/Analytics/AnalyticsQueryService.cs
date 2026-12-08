#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Answers the analytics API (ANALYTICS.md, REST API; F4 and F5): series, breakdowns, histograms, gauges, the catalog,
    /// the reset, and the live route. Windowed answers read every instance's stored buckets plus this instance's unwritten
    /// records through <see cref="AnalyticsReader"/>, so a p99 is the p99 of every request on every instance. The live
    /// route reads this instance's memory and makes no call to other instances.
    /// </summary>
    public sealed partial class AnalyticsQueryService
    {
        #region Public-Members

        /// <summary>
        /// Most instances listed in a windowed response.
        /// </summary>
        public const int MaxInstances = 100;

        /// <summary>
        /// Most values in each catalog list.
        /// </summary>
        public const int MaxCatalogValues = 100;

        /// <summary>
        /// Most bins in a histogram.
        /// </summary>
        public const int MaxBins = 120;

        /// <summary>
        /// Group name of the merged groups past <c>top</c>.
        /// </summary>
        public const string OtherName = AnalyticsSeriesKey.Other;

        /// <summary>
        /// Group name of a dimension that does not apply to a record.
        /// </summary>
        public const string NoneName = AnalyticsSeriesKey.None;

        /// <summary>
        /// This instance's identifier.
        /// </summary>
        public string InstanceId { get; }

        /// <summary>
        /// Reads the stored gauge samples (F3) of a tier and window for the named gauges, filtered by the query's
        /// instances; null until the gauge sampler is wired, in which case gauges answer gaps with <c>Partial: true</c>.
        /// </summary>
        public Func<AnalyticsBucketQuery, IReadOnlyList<string>, CancellationToken, Task<List<AnalyticsGaugeSample>>>? GaugeSamples { get; set; } = null;

        /// <summary>
        /// This instance's gauge sampler; <see cref="ResetAsync"/> makes it forget its open buckets. May be null.
        /// </summary>
        public AnalyticsGaugeSampler? Sampler { get; set; } = null;

        /// <summary>
        /// Answers <c>GET /analytics/storage</c>; <see cref="ResetAsync"/> marks its measurement stale. Null when no
        /// storage measurement is wired, in which case the route answers 404.
        /// </summary>
        public AnalyticsStorageService? Storage { get; set; } = null;

        #endregion

        #region Private-Members

        private static readonly AnalyticsProtocolEnum[] _AllProtocols = (AnalyticsProtocolEnum[])Enum.GetValues(typeof(AnalyticsProtocolEnum));

        // gRPC status names by number (ANALYTICS.md, groupBy=grpcStatus).
        private static readonly string[] _GrpcStatusNames = new string[]
        {
            "OK", "CANCELLED", "UNKNOWN", "INVALID_ARGUMENT", "DEADLINE_EXCEEDED", "NOT_FOUND", "ALREADY_EXISTS", "PERMISSION_DENIED",
            "RESOURCE_EXHAUSTED", "FAILED_PRECONDITION", "ABORTED", "OUT_OF_RANGE", "UNIMPLEMENTED", "INTERNAL", "UNAVAILABLE", "DATA_LOSS",
            "UNAUTHENTICATED"
        };

        private readonly IDatabaseDriver _Driver;
        private readonly AnalyticsReader _Reader;
        private readonly AnalyticsFlushService? _Flush;
        private readonly SwitchboardSettings _Settings;
        private readonly string? _Version;
        private readonly Func<DateTime> _Clock;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="driver">Open database driver.</param>
        /// <param name="reader">Analytics reader over the same driver.</param>
        /// <param name="flush">This instance's flush service (its recorder and unwritten records); may be null.</param>
        /// <param name="settings">Live settings (the <c>Analytics</c> block and the listeners).</param>
        /// <param name="instanceId">This instance's identifier.</param>
        /// <param name="version">This instance's Switchboard version; may be null.</param>
        /// <param name="clock">UTC clock; null for <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when a required argument is null.</exception>
        public AnalyticsQueryService(
            IDatabaseDriver driver,
            AnalyticsReader reader,
            AnalyticsFlushService? flush,
            SwitchboardSettings settings,
            string instanceId,
            string? version,
            Func<DateTime>? clock = null)
        {
            _Driver = driver ?? throw new ArgumentNullException(nameof(driver));
            _Reader = reader ?? throw new ArgumentNullException(nameof(reader));
            _Flush = flush;
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            InstanceId = instanceId;
            _Version = version;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Apply the live <c>Analytics</c> settings to the recorder now (<c>PUT /settings</c>), rather than on the flush
        /// loop's next pass.
        /// </summary>
        public void ApplySettings()
        {
            _Flush?.Recorder.ApplySettings(_Settings.Analytics);
        }

        /// <summary>
        /// <c>DELETE /analytics?confirm=true</c>: clear every rollup, counter, dimension count, gauge sample, and slow
        /// request of every instance, and discard this instance's unwritten records and open gauge buckets.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        public async Task<AnalyticsResetResponse> ResetAsync(CancellationToken token = default)
        {
            long deleted;
            if (_Flush != null) deleted = await _Flush.ResetAsync(token).ConfigureAwait(false);
            else deleted = await _Driver.DeleteAllAnalyticsAsync(token).ConfigureAwait(false);
            Sampler?.ResetOpenBuckets();
            Storage?.Invalidate();
            return new AnalyticsResetResponse { DeletedRows = deleted };
        }

        #endregion

        #region Private-Methods

        // The window of a query: tier, aligned bounds, and point count (ANALYTICS.md, Tiers, retention, and resolution).
        private Window ResolveWindow(AnalyticsQuery q, DateTime now)
        {
            AnalyticsSettings a = _Settings.Analytics;
            int tier;
            DateTime from;
            DateTime to;
            if (q.Range.HasValue)
            {
                int points;
                switch (q.Range.Value)
                {
                    case AnalyticsRangeEnum.Hour: tier = 1; points = 60; break;
                    case AnalyticsRangeEnum.Week: tier = 60; points = 168; break;
                    case AnalyticsRangeEnum.Month: tier = 360; points = 120; break;
                    default: tier = 15; points = 96; break;
                }
                to = AnalyticsTiers.Floor(now, tier).AddMinutes(tier);
                from = to.AddMinutes(-(double)tier * points);
                if (q.BucketMinutes.HasValue)
                {
                    tier = q.BucketMinutes.Value;
                    to = AnalyticsTiers.Ceiling(to, tier);
                    from = AnalyticsTiers.Floor(from, tier);
                    CheckRetention(tier, from, now, a);
                }
            }
            else
            {
                DateTime f = q.FromUtc!.Value;
                DateTime t = q.ToUtc!.Value;
                if (q.BucketMinutes.HasValue)
                {
                    tier = q.BucketMinutes.Value;
                    CheckRetention(tier, f, now, a);
                }
                else
                {
                    tier = 360;
                    foreach (int candidate in AnalyticsTiers.Minutes)
                    {
                        long count = (AnalyticsTiers.Ceiling(t, candidate) - AnalyticsTiers.Floor(f, candidate)).Ticks / (candidate * TimeSpan.TicksPerMinute);
                        if (count <= AnalyticsReader.TargetPoints)
                        {
                            tier = candidate;
                            break;
                        }
                    }
                    while (tier < 360 && f < now - AnalyticsTiers.Retention(a, tier)) tier = NextTier(tier);
                }
                if (t > now.AddMinutes(tier))
                    throw new AnalyticsQueryException("toUtc", "Invalid 'toUtc': it is more than one " + tier + "-minute bucket past now.");
                from = AnalyticsTiers.Floor(f, tier);
                to = AnalyticsTiers.Ceiling(t, tier);
                if (to <= from) to = from.AddMinutes(tier);
            }

            long n = (to - from).Ticks / (tier * TimeSpan.TicksPerMinute);
            if (n > AnalyticsReader.MaxPoints)
            {
                throw new AnalyticsQueryException(q.BucketMinutes.HasValue ? "bucketMinutes" : "fromUtc", "Invalid '" + (q.BucketMinutes.HasValue ? "bucketMinutes" : "fromUtc")
                    + "': the window holds " + n + " buckets of " + tier + " minutes; at most " + AnalyticsReader.MaxPoints + " are allowed (use a wider bucket or a shorter window).");
            }
            return new Window(tier, from, to, (int)n)
            {
                RetentionPartial = from < now - AnalyticsTiers.Retention(a, tier)
            };
        }

        private static void CheckRetention(int tier, DateTime from, DateTime now, AnalyticsSettings settings)
        {
            if (tier == 360) return;
            TimeSpan retention = AnalyticsTiers.Retention(settings, tier);
            if (from < now - retention)
            {
                throw new AnalyticsQueryException("bucketMinutes", "Invalid 'bucketMinutes': " + tier + "-minute buckets are kept for "
                    + retention.TotalHours.ToString("0.##", CultureInfo.InvariantCulture) + " hours, so they cannot serve a window that starts "
                    + (now - from).TotalHours.ToString("0.##", CultureInfo.InvariantCulture) + " hours ago; use a wider bucket.");
            }
        }

        private static int NextTier(int tier)
        {
            switch (tier)
            {
                case 1: return 15;
                case 15: return 60;
                default: return 360;
            }
        }

        // The bucket query of a window and the filters that can be pushed down to the database.
        private AnalyticsBucketQuery BucketQuery(AnalyticsQuery q, Window w, bool series, bool setup, bool counters, bool dimensions)
        {
            AnalyticsBucketQuery b = new AnalyticsBucketQuery
            {
                BucketMinutes = w.Tier,
                FromUtc = w.From,
                ToUtc = w.To,
                IncludeSeries = series,
                IncludeSetup = setup,
                IncludeCounters = counters,
                IncludeDimensions = dimensions
            };
            if (q.Instances.Count > 0) b.Instances = new List<string>(q.Instances);
            if (q.Listeners.Count > 0) b.Listeners = NormalizeListeners(q.Listeners);
            // A list with (none) also matches records where the dimension does not apply (null), so it is filtered here.
            if (q.Endpoints.Count > 0 && !q.Endpoints.Contains(NoneName)) b.Endpoints = new List<string>(q.Endpoints);
            if (q.TcpEndpoints.Count > 0 && !q.TcpEndpoints.Contains(NoneName)) b.TcpEndpoints = new List<string>(q.TcpEndpoints);
            if (q.Origins.Count > 0 && !q.Origins.Contains(NoneName)) b.Origins = new List<string>(q.Origins);
            if (series && !setup && q.Protocols.Count > 0) b.Protocols = q.Protocols.Select(p => p.ToString()).ToList();
            return b;
        }

        // Listener filters match case-insensitively: each is spelled as the configured listener, so the database filter
        // (exact) finds it. With a listener that is no longer configured the filter is not pushed down (null) and is
        // applied in memory, case-insensitively, instead.
        private List<string>? NormalizeListeners(List<string> requested)
        {
            List<string> configured = new List<string>();
            if (_Settings.Listeners != null)
            {
                foreach (HttpListenerSettings h in _Settings.Listeners.Http.ToList()) if (h?.Id != null) configured.Add(h.Id);
                foreach (TcpListenerSettings t in _Settings.Listeners.Tcp.ToList()) if (t?.Id != null) configured.Add(t.Id);
            }
            List<string> result = new List<string>();
            foreach (string value in requested)
            {
                string? match = configured.FirstOrDefault(c => String.Equals(c, value, StringComparison.OrdinalIgnoreCase));
                if (match == null) return null;
                result.Add(match);
            }
            return result;
        }

        private bool MatchesSeries(AnalyticsQuery q, AnalyticsSeriesKey k)
        {
            if (q.Listeners.Count > 0 && !q.Listeners.Any(l => String.Equals(l, k.Listener, StringComparison.OrdinalIgnoreCase))) return false;
            if (q.Protocols.Count > 0 && !q.Protocols.Contains(k.Protocol)) return false;
            if (q.ClientHttpVersions.Count > 0 && (!k.ClientHttpVersion.HasValue || !q.ClientHttpVersions.Contains(k.ClientHttpVersion.Value))) return false;
            if (!MatchesValue(q.Endpoints, k.Endpoint)) return false;
            if (!MatchesValue(q.TcpEndpoints, k.TcpEndpoint)) return false;
            if (!MatchesValue(q.Origins, k.Origin)) return false;
            if (q.OriginProtocols.Count > 0 && (!k.OriginProtocol.HasValue || !q.OriginProtocols.Contains(k.OriginProtocol.Value))) return false;
            if (q.StatusClasses.Count > 0 && !q.StatusClasses.Contains(k.StatusClass)) return false;
            if (q.Sources.Count > 0 && (!k.Source.HasValue || !q.Sources.Contains(k.Source.Value))) return false;
            if (q.CloseReasons.Count > 0 && (!k.CloseReason.HasValue || !q.CloseReasons.Contains(k.CloseReason.Value))) return false;
            if (q.Outcomes.Count > 0 && (!k.CloseReason.HasValue || !q.Outcomes.Contains(TcpCloseReasons.ToOutcome(k.CloseReason.Value)))) return false;
            if (q.ExcludeStatus.Count > 0 && k.StatusCode != 0 && q.ExcludeStatus.Contains(k.StatusCode)) return false;
            return true;
        }

        private static bool MatchesSetup(AnalyticsQuery q, AnalyticsSetupKey k)
        {
            if (q.Listeners.Count > 0 && !q.Listeners.Any(l => String.Equals(l, k.Listener, StringComparison.OrdinalIgnoreCase))) return false;
            if (!MatchesValue(q.TcpEndpoints, k.TcpEndpoint)) return false;
            if (!MatchesValue(q.Origins, k.Origin)) return false;
            if (q.ClientHttpVersions.Count > 0 && !q.ClientHttpVersions.Any(v => String.Equals(v.ToString(), k.Protocol, StringComparison.Ordinal))) return false;
            if (q.OriginProtocols.Count > 0 && !q.OriginProtocols.Any(v => String.Equals(v.ToString(), k.Protocol, StringComparison.Ordinal))) return false;
            if (q.Protocols.Count > 0 && !q.Protocols.Any(v => String.Equals(v.ToString(), k.Protocol, StringComparison.Ordinal))) return false;
            return true;
        }

        private static bool MatchesCounter(AnalyticsQuery q, AnalyticsCounterKey k)
        {
            if (q.Listeners.Count > 0 && !q.Listeners.Any(l => String.Equals(l, k.Listener, StringComparison.OrdinalIgnoreCase))) return false;
            if (!MatchesValue(q.Endpoints, k.Endpoint)) return false;
            if (!MatchesValue(q.TcpEndpoints, k.TcpEndpoint)) return false;
            if (!MatchesValue(q.Origins, k.Origin)) return false;
            return true;
        }

        private static bool MatchesValue(List<string> values, string? value)
        {
            if (values.Count == 0) return true;
            return values.Contains(String.IsNullOrEmpty(value) ? NoneName : value);
        }

        private static string SetupValue(AnalyticsSetupKey key, AnalyticsDimensionEnum dimension, string instanceId)
        {
            string? value;
            switch (dimension)
            {
                case AnalyticsDimensionEnum.None: return "";
                case AnalyticsDimensionEnum.Instance: value = instanceId; break;
                case AnalyticsDimensionEnum.Listener: value = key.Listener; break;
                case AnalyticsDimensionEnum.TcpEndpoint: value = key.TcpEndpoint; break;
                case AnalyticsDimensionEnum.Origin: value = key.Origin; break;
                case AnalyticsDimensionEnum.Protocol:
                case AnalyticsDimensionEnum.ClientHttpVersion:
                case AnalyticsDimensionEnum.OriginProtocol: value = key.Protocol; break;
                case AnalyticsDimensionEnum.TlsVersion: value = key.TlsVersion; break;
                case AnalyticsDimensionEnum.CipherSuite: value = key.CipherSuite; break;
                default: value = null; break;
            }
            return String.IsNullOrEmpty(value) ? NoneName : value;
        }

        private static string CounterValue(AnalyticsCounterKey key, AnalyticsDimensionEnum dimension, string instanceId)
        {
            string? value;
            switch (dimension)
            {
                case AnalyticsDimensionEnum.None: return "";
                case AnalyticsDimensionEnum.Instance: value = instanceId; break;
                case AnalyticsDimensionEnum.Listener: value = key.Listener; break;
                case AnalyticsDimensionEnum.Endpoint: value = key.Endpoint; break;
                case AnalyticsDimensionEnum.TcpEndpoint: value = key.TcpEndpoint; break;
                case AnalyticsDimensionEnum.Origin: value = key.Origin; break;
                default: value = key.Value; break;
            }
            return String.IsNullOrEmpty(value) ? NoneName : value;
        }

        private static string GrpcStatusName(string? value)
        {
            int number;
            if (value != null && Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) && number >= 0 && number < _GrpcStatusNames.Length)
                return _GrpcStatusNames[number];
            return String.IsNullOrEmpty(value) ? NoneName : value;
        }

        // Fill the window fields: bounds, tier, the instances with rows in the window, and Partial.
        private async Task FillWindowAsync(AnalyticsWindowResponse response, Window w, IEnumerable<string> instancesWithRows, DateTime now, CancellationToken token)
        {
            response.FromUtc = w.From;
            response.ToUtc = w.To;
            response.BucketMinutes = w.Tier;
            response.BucketSeconds = w.Tier * 60;
            response.Resolution = AnalyticsTiers.Resolution(w.Tier);

            List<AnalyticsInstanceInfo> known = await _Reader.ReadInstancesAsync(token).ConfigureAwait(false);
            Dictionary<string, AnalyticsInstanceInfo> byId = new Dictionary<string, AnalyticsInstanceInfo>(StringComparer.Ordinal);
            foreach (AnalyticsInstanceInfo info in known) byId[info.InstanceId] = info;

            SortedSet<string> ids = new SortedSet<string>(instancesWithRows, StringComparer.Ordinal);
            bool partial = w.RetentionPartial;
            foreach (string id in ids)
            {
                byId.TryGetValue(id, out AnalyticsInstanceInfo? info);
                bool self = String.Equals(id, InstanceId, StringComparison.Ordinal);
                bool alive = self || (info != null && info.IsAlive(now));
                if (!alive) partial = true;
                if (response.Instances.Count >= MaxInstances) continue;
                response.Instances.Add(new AnalyticsInstanceStatus
                {
                    InstanceId = id,
                    LastFlushUtc = info != null ? info.LastFlushUtc : (self ? _Flush?.LastFlushUtc : null),
                    IsAlive = alive,
                    Version = info?.Version ?? (self ? _Version : null)
                });
            }
            response.Partial = partial;
        }

        private static LatencySummary? Summary(AnalyticsBucketHistogram? h, ICollection<PercentileEnum>? fields)
        {
            if (h == null || h.Count == 0) return null;
            LatencySummary s = new LatencySummary { Count = h.Count };
            if (fields == null || fields.Contains(PercentileEnum.P50)) s.P50 = Ms(h.GetPercentile(50));
            if (fields == null || fields.Contains(PercentileEnum.P95)) s.P95 = Ms(h.GetPercentile(95));
            if (fields == null || fields.Contains(PercentileEnum.P99)) s.P99 = Ms(h.GetPercentile(99));
            if (fields == null || fields.Contains(PercentileEnum.P999)) s.P999 = Ms(h.GetPercentile(99.9));
            if (fields == null || fields.Contains(PercentileEnum.Avg)) s.Avg = Ms(h.Average);
            if (fields == null || fields.Contains(PercentileEnum.Max)) s.Max = Ms(h.Max);
            return s;
        }

        private static AnalyticsHistogram? LatencyOf(AnalyticsSeriesRollup r, LatencyKindEnum kind)
        {
            switch (kind)
            {
                case LatencyKindEnum.Total: return r.Total;
                case LatencyKindEnum.Ttfb: return r.Ttfb;
                case LatencyKindEnum.Origin: return r.Origin;
                case LatencyKindEnum.Overhead: return r.Overhead;
                default: return null;
            }
        }

        private static double Ms(double us)
        {
            return Math.Round(us / 1000.0, 3);
        }

        private static double Round(double value)
        {
            return Math.Round(value, 4);
        }

        private static double Rate(long errors, long count)
        {
            return count == 0 ? 0 : Round((double)errors / count);
        }

        // Seconds a bucket covers for per-second rates: its length, or the seconds elapsed while it is open.
        private static double BucketSeconds(Window w, DateTime start, DateTime now)
        {
            DateTime end = start.AddMinutes(w.Tier);
            if (start <= now && now < end) return Math.Max(1.0, (now - start).TotalSeconds);
            return w.Tier * 60.0;
        }

        private static bool IsOpen(Window w, DateTime start, DateTime now)
        {
            return start <= now && now < start.AddMinutes(w.Tier);
        }

        #endregion

        #region Private-Types

        // A resolved window.
        private sealed class Window
        {
            public int Tier { get; }

            public DateTime From { get; }

            public DateTime To { get; }

            public int Points { get; }

            public bool RetentionPartial { get; set; } = false;

            public Window(int tier, DateTime from, DateTime to, int points)
            {
                Tier = tier;
                From = from;
                To = to;
                Points = points;
            }

            public int IndexOf(DateTime bucketStart)
            {
                long index = (bucketStart - From).Ticks / (Tier * TimeSpan.TicksPerMinute);
                return index < 0 || index >= Points ? -1 : (int)index;
            }

            public DateTime StartOf(int index)
            {
                return From.AddMinutes((double)Tier * index);
            }
        }

        // One record source (a series rollup, a setup rollup, or a counter value) of one bucket and instance, with the
        // group it falls in.
        private sealed class Row
        {
            public DateTime BucketStartUtc { get; set; }

            public string Group { get; set; } = "";

            public AnalyticsSeriesRollup? Series { get; set; }

            public AnalyticsSetupRollup? Setup { get; set; }

            public long Value { get; set; }
        }

        // Sums over rows: counts by status class, bytes, a counter value, histograms when asked for.
        private sealed class Agg
        {
            public long Count;
            public long Success;
            public long ClientError;
            public long ServerError;
            public long BytesIn;
            public long BytesOut;
            public long CounterValue;
            public long Unmeasured;
            public long Setups;
            public long TotalUs;
            public long PeakConcurrent;
            public long MaxLatencyUs;
            public long SumLatencyUs;
            public long LatencyCount;
            public AnalyticsHistogram? Latency;
            public AnalyticsHistogram? Total;
            public AnalyticsHistogram? Ttfb;
            public AnalyticsHistogram? Origin;
            public AnalyticsSizeHistogram? RequestSize;
            public AnalyticsSizeHistogram? ResponseSize;
            public LatencySummary? Summary;

            public long Errors
            {
                get { return ClientError + ServerError; }
            }

            public void AddSeries(AnalyticsSeriesRollup r, LatencyKindEnum? kind, bool latencyHistogram, bool full)
            {
                Count += r.Count;
                switch (r.Key.StatusClass)
                {
                    case StatusClassEnum.Success: Success += r.Count; break;
                    case StatusClassEnum.ClientError: ClientError += r.Count; break;
                    default: ServerError += r.Count; break;
                }
                BytesIn += r.BytesIn;
                BytesOut += r.BytesOut;
                TotalUs += r.Total.Sum;
                if (r.PeakConcurrent > PeakConcurrent) PeakConcurrent = r.PeakConcurrent;
                if (kind.HasValue)
                {
                    AnalyticsHistogram? h = LatencyOf(r, kind.Value);
                    if (h != null)
                    {
                        LatencyCount += h.Count;
                        SumLatencyUs += h.Sum;
                        if (h.Max > MaxLatencyUs) MaxLatencyUs = h.Max;
                        if (latencyHistogram)
                        {
                            Latency ??= new AnalyticsHistogram();
                            Latency.Merge(h);
                        }
                    }
                }
                if (full)
                {
                    Total ??= new AnalyticsHistogram();
                    Total.Merge(r.Total);
                    Ttfb ??= new AnalyticsHistogram();
                    Ttfb.Merge(r.Ttfb);
                    Origin ??= new AnalyticsHistogram();
                    Origin.Merge(r.Origin);
                    RequestSize ??= new AnalyticsSizeHistogram();
                    RequestSize.Merge(r.RequestSize);
                    ResponseSize ??= new AnalyticsSizeHistogram();
                    ResponseSize.Merge(r.ResponseSize);
                }
            }

            public void AddSetup(AnalyticsSetupRollup r, bool latencyHistogram)
            {
                Setups += r.Histogram.Count;
                Unmeasured += r.Unmeasured;
                LatencyCount += r.Histogram.Count;
                SumLatencyUs += r.Histogram.Sum;
                if (r.Histogram.Max > MaxLatencyUs) MaxLatencyUs = r.Histogram.Max;
                if (latencyHistogram)
                {
                    Latency ??= new AnalyticsHistogram();
                    Latency.Merge(r.Histogram);
                }
            }

            public void Add(Agg other)
            {
                Count += other.Count;
                Success += other.Success;
                ClientError += other.ClientError;
                ServerError += other.ServerError;
                BytesIn += other.BytesIn;
                BytesOut += other.BytesOut;
                CounterValue += other.CounterValue;
                Unmeasured += other.Unmeasured;
                Setups += other.Setups;
                TotalUs += other.TotalUs;
                if (other.PeakConcurrent > PeakConcurrent) PeakConcurrent = other.PeakConcurrent;
                LatencyCount += other.LatencyCount;
                SumLatencyUs += other.SumLatencyUs;
                if (other.MaxLatencyUs > MaxLatencyUs) MaxLatencyUs = other.MaxLatencyUs;
                Latency = MergeInto(Latency, other.Latency);
                Total = MergeInto(Total, other.Total);
                Ttfb = MergeInto(Ttfb, other.Ttfb);
                Origin = MergeInto(Origin, other.Origin);
                if (other.RequestSize != null)
                {
                    RequestSize ??= new AnalyticsSizeHistogram();
                    RequestSize.Merge(other.RequestSize);
                }
                if (other.ResponseSize != null)
                {
                    ResponseSize ??= new AnalyticsSizeHistogram();
                    ResponseSize.Merge(other.ResponseSize);
                }
            }

            private static AnalyticsHistogram? MergeInto(AnalyticsHistogram? target, AnalyticsHistogram? source)
            {
                if (source == null) return target;
                target ??= new AnalyticsHistogram();
                target.Merge(source);
                return target;
            }
        }

        #endregion
    }
}
