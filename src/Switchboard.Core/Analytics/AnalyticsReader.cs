#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;

    /// <summary>
    /// The read side of analytics for the API (F4): stored buckets of every instance merged with this instance's
    /// unwritten records, grouped by a dimension, and the instance list (F7). A p99 read here is the p99 of every
    /// request on every instance, because histograms are merged by adding buckets.
    /// </summary>
    public sealed partial class AnalyticsReader
    {
        #region Public-Members

        /// <summary>
        /// Most points a custom window may return.
        /// </summary>
        public const int MaxPoints = 1000;

        /// <summary>
        /// Most points the automatic tier choice aims for.
        /// </summary>
        public const int TargetPoints = 360;

        #endregion

        #region Private-Members

        private readonly IDatabaseDriver _Driver;
        private readonly AnalyticsFlushService? _Local;
        private readonly Func<DateTime> _Clock;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="driver">Database driver.</param>
        /// <param name="local">This instance's flush service, whose unwritten records are added to the open bucket; may be null.</param>
        /// <param name="clock">UTC clock; null for <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="driver"/> is null.</exception>
        public AnalyticsReader(IDatabaseDriver driver, AnalyticsFlushService? local, Func<DateTime>? clock = null)
        {
            _Driver = driver ?? throw new ArgumentNullException(nameof(driver));
            _Local = local;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read stored buckets, adding this instance's unwritten records to its row of the open bucket when the window
        /// contains it and the query includes this instance.
        /// </summary>
        /// <param name="query">Tier, window, and filters.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Buckets, one per bucket start and instance.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="query"/> is null.</exception>
        public async Task<List<AnalyticsStoredBucket>> ReadBucketsAsync(AnalyticsBucketQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            List<AnalyticsStoredBucket> buckets = await _Driver.ReadAnalyticsBucketsAsync(query, token).ConfigureAwait(false);
            if (_Local == null) return buckets;
            if (query.Instances != null && query.Instances.Count > 0 && !query.Instances.Contains(_Local.InstanceId)) return buckets;

            DateTime open = AnalyticsTiers.Floor(_Clock(), query.BucketMinutes);
            if (open < query.FromUtc || open >= query.ToUtc) return buckets;

            AnalyticsRollupSet unflushed = Filter(_Local.SnapshotUnflushed(), query);
            if (unflushed.IsEmpty) return buckets;

            AnalyticsStoredBucket? mine = null;
            foreach (AnalyticsStoredBucket b in buckets)
            {
                if (b.BucketStartUtc == open && String.Equals(b.InstanceId, _Local.InstanceId, StringComparison.Ordinal)) mine = b;
            }
            if (mine == null)
            {
                mine = new AnalyticsStoredBucket(query.BucketMinutes, open, _Local.InstanceId, null);
                buckets.Add(mine);
                buckets.Sort((a, b) => a.BucketStartUtc != b.BucketStartUtc ? a.BucketStartUtc.CompareTo(b.BucketStartUtc) : String.CompareOrdinal(a.InstanceId, b.InstanceId));
            }
            mine.Rollups.Merge(unflushed);
            return buckets;
        }

        /// <summary>
        /// Read series rollups merged per bucket and group value.
        /// </summary>
        /// <param name="query">Tier, window, and filters.</param>
        /// <param name="groupBy">Dimension to group by; <see cref="AnalyticsDimensionEnum.None"/> for one group.</param>
        /// <param name="filter">Further filter on series keys (status class, source, and so on); may be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Groups, ordered by bucket start then group value.</returns>
        public async Task<List<AnalyticsGroupedRollup>> ReadSeriesAsync(AnalyticsBucketQuery query, AnalyticsDimensionEnum groupBy, Func<AnalyticsSeriesKey, bool>? filter, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            query.IncludeSetup = false;
            query.IncludeCounters = false;
            query.IncludeDimensions = false;
            List<AnalyticsStoredBucket> buckets = await ReadBucketsAsync(query, token).ConfigureAwait(false);
            return Group(buckets, groupBy, filter);
        }

        /// <summary>
        /// Read the instances that wrote analytics.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Instances.</returns>
        public Task<List<AnalyticsInstanceInfo>> ReadInstancesAsync(CancellationToken token = default)
        {
            return _Driver.ReadAnalyticsInstancesAsync(token);
        }

        /// <summary>
        /// Merge buckets' series rollups per bucket start and group value.
        /// </summary>
        /// <param name="buckets">Buckets.</param>
        /// <param name="groupBy">Dimension to group by.</param>
        /// <param name="filter">Filter on series keys; may be null.</param>
        /// <returns>Groups, ordered by bucket start then group value.</returns>
        public static List<AnalyticsGroupedRollup> Group(IEnumerable<AnalyticsStoredBucket> buckets, AnalyticsDimensionEnum groupBy, Func<AnalyticsSeriesKey, bool>? filter)
        {
            ArgumentNullException.ThrowIfNull(buckets);
            Dictionary<string, AnalyticsGroupedRollup> groups = new Dictionary<string, AnalyticsGroupedRollup>(StringComparer.Ordinal);
            foreach (AnalyticsStoredBucket bucket in buckets)
            {
                foreach (AnalyticsSeriesRollup rollup in bucket.Rollups.Series.Values)
                {
                    if (filter != null && !filter(rollup.Key)) continue;
                    string value = DimensionValue(rollup.Key, groupBy, bucket.InstanceId);
                    string id = bucket.BucketStartUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + value;
                    if (!groups.TryGetValue(id, out AnalyticsGroupedRollup? group))
                    {
                        group = new AnalyticsGroupedRollup { BucketStartUtc = bucket.BucketStartUtc, Group = value, Rollup = new AnalyticsSeriesRollup(rollup.Key) };
                        groups[id] = group;
                    }
                    group.Rollup.Merge(rollup);
                }
            }
            List<AnalyticsGroupedRollup> result = new List<AnalyticsGroupedRollup>(groups.Values);
            result.Sort((a, b) => a.BucketStartUtc != b.BucketStartUtc ? a.BucketStartUtc.CompareTo(b.BucketStartUtc) : String.CompareOrdinal(a.Group, b.Group));
            return result;
        }

        /// <summary>
        /// The value of a series key for a dimension: <c>(none)</c> when it does not apply, empty for
        /// <see cref="AnalyticsDimensionEnum.None"/>. Dimensions that are not part of the series key are <c>(none)</c>.
        /// </summary>
        /// <param name="key">Series key.</param>
        /// <param name="dimension">Dimension.</param>
        /// <param name="instanceId">Instance that wrote the series.</param>
        /// <returns>Value.</returns>
        public static string DimensionValue(AnalyticsSeriesKey key, AnalyticsDimensionEnum dimension, string instanceId)
        {
            string? value;
            switch (dimension)
            {
                case AnalyticsDimensionEnum.None: return "";
                case AnalyticsDimensionEnum.Instance: value = instanceId; break;
                case AnalyticsDimensionEnum.Listener: value = key.Listener; break;
                case AnalyticsDimensionEnum.Protocol: value = key.Protocol.ToString(); break;
                case AnalyticsDimensionEnum.ClientHttpVersion: value = key.ClientHttpVersion?.ToString(); break;
                case AnalyticsDimensionEnum.Endpoint: value = key.Endpoint; break;
                case AnalyticsDimensionEnum.TcpEndpoint: value = key.TcpEndpoint; break;
                case AnalyticsDimensionEnum.Origin: value = key.Origin; break;
                case AnalyticsDimensionEnum.OriginProtocol: value = key.OriginProtocol?.ToString(); break;
                case AnalyticsDimensionEnum.StatusClass: value = key.StatusClass.ToString(); break;
                case AnalyticsDimensionEnum.StatusCode: value = key.StatusCode == 0 ? null : key.StatusCode.ToString(CultureInfo.InvariantCulture); break;
                case AnalyticsDimensionEnum.Source: value = key.Source?.ToString(); break;
                case AnalyticsDimensionEnum.CloseReason: value = key.CloseReason?.ToString(); break;
                case AnalyticsDimensionEnum.Outcome: value = key.CloseReason.HasValue ? TcpCloseReasons.ToOutcome(key.CloseReason.Value).ToString() : null; break;
                default: value = null; break;
            }
            return String.IsNullOrEmpty(value) ? AnalyticsSeriesKey.None : value;
        }

        /// <summary>
        /// The tier of a custom window: the smallest of 1, 15, 60, or 360 minutes that gives at most
        /// <see cref="TargetPoints"/> points, raised to the next tier while the window starts before the finer tier's
        /// retention.
        /// </summary>
        /// <param name="fromUtc">Window start, UTC.</param>
        /// <param name="toUtc">Window end, UTC.</param>
        /// <param name="settings">Analytics settings (retentions).</param>
        /// <param name="nowUtc">Current time, UTC.</param>
        /// <returns>Bucket minutes.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> is null.</exception>
        public static int ChooseBucketMinutes(DateTime fromUtc, DateTime toUtc, AnalyticsSettings settings, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(settings);
            double minutes = Math.Max(1.0, (toUtc - fromUtc).TotalMinutes);
            foreach (int tier in AnalyticsTiers.Minutes)
            {
                if (minutes / tier > TargetPoints) continue;
                if (tier != 360 && fromUtc < nowUtc - AnalyticsTiers.Retention(settings, tier)) continue;
                return tier;
            }
            return 360;
        }

        /// <summary>
        /// The instance that samples shared gauges (F7.3): the live instance with the lowest identifier (ordinal), or
        /// null when none is alive.
        /// </summary>
        /// <param name="instances">Instances.</param>
        /// <param name="nowUtc">Current time, UTC.</param>
        /// <returns>Instance identifier, or null.</returns>
        public static string? SharedSampler(IEnumerable<AnalyticsInstanceInfo> instances, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(instances);
            string? chosen = null;
            foreach (AnalyticsInstanceInfo info in instances)
            {
                if (!info.IsAlive(nowUtc)) continue;
                if (chosen == null || String.CompareOrdinal(info.InstanceId, chosen) < 0) chosen = info.InstanceId;
            }
            return chosen;
        }

        #endregion

        #region Private-Methods

        private static AnalyticsRollupSet Filter(AnalyticsRollupSet set, AnalyticsBucketQuery query)
        {
            AnalyticsRollupSet result = new AnalyticsRollupSet();
            if (query.IncludeSeries)
            {
                foreach (AnalyticsSeriesRollup r in set.Series.Values)
                {
                    AnalyticsSeriesKey k = r.Key;
                    if (!Match(query.Listeners, k.Listener) || !Match(query.Endpoints, k.Endpoint) || !Match(query.TcpEndpoints, k.TcpEndpoint)
                        || !Match(query.Origins, k.Origin) || !Match(query.Protocols, k.Protocol.ToString())) continue;
                    result.Add(r);
                }
            }
            if (query.IncludeSetup)
            {
                foreach (AnalyticsSetupRollup r in set.Setup.Values)
                {
                    AnalyticsSetupKey k = r.Key;
                    if (!Match(query.Listeners, k.Listener) || !Match(query.TcpEndpoints, k.TcpEndpoint) || !Match(query.Origins, k.Origin)) continue;
                    result.Add(r);
                }
            }
            if (query.IncludeCounters)
            {
                foreach (KeyValuePair<AnalyticsCounterKey, long> kvp in set.Counters)
                {
                    if (CounterMatches(query, kvp.Key)) result.AddCounter(kvp.Key, kvp.Value);
                }
            }
            if (query.IncludeDimensions)
            {
                foreach (KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount> kvp in set.Dimensions)
                {
                    if (CounterMatches(query, kvp.Key)) result.AddDimension(kvp.Key, kvp.Value);
                }
            }
            return result;
        }

        private static bool CounterMatches(AnalyticsBucketQuery query, AnalyticsCounterKey k)
        {
            return Match(query.Listeners, k.Listener) && Match(query.Endpoints, k.Endpoint) && Match(query.TcpEndpoints, k.TcpEndpoint) && Match(query.Origins, k.Origin);
        }

        private static bool Match(List<string>? values, string? value)
        {
            if (values == null || values.Count == 0) return true;
            return value != null && values.Contains(value);
        }

        #endregion
    }
}
