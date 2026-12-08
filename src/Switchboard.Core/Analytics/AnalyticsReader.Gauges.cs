#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Gauge series (<c>GET /analytics/gauges</c>) and slow requests (<c>/analytics/slow-requests</c>).
    /// </summary>
    public sealed partial class AnalyticsReader
    {
        #region Public-Methods

        /// <summary>
        /// Read gauge series for a window (ANALYTICS.md, <c>GET /analytics/gauges</c>): one list per gauge of
        /// <paramref name="query"/>'s <see cref="AnalyticsSampleQuery.Gauges"/>, in that order, each list holding the
        /// gauge's groups ranked by highest <c>Average</c> over the window (ties by value, ordinal). Every group is
        /// returned; the caller keeps the first <c>top</c> of each list and reports the rest as dropped. A gauge that does
        /// not have <paramref name="groupBy"/> comes back as one series with a null dimension.
        /// </summary>
        /// <param name="query">Tier, window (bucket starts), gauges (catalog names), and filters.</param>
        /// <param name="groupBy">Dimension to group by: None, Instance, Listener, Protocol, Endpoint, Origin, or Certificate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Series lists, one per gauge.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="query"/> is null.</exception>
        public async Task<List<List<AnalyticsGaugeSeries>>> ReadGaugeSeriesAsync(AnalyticsSampleQuery query, AnalyticsDimensionEnum groupBy, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            List<AnalyticsSampleRow> rows = await _Driver.ReadAnalyticsSamplesAsync(query, token).ConfigureAwait(false);
            return BuildGaugeSeries(rows, query, groupBy, _Clock());
        }

        /// <summary>
        /// Enumerate stored slow requests (<c>/analytics/slow-requests</c>). Requests captured since the last flush are
        /// not included until it runs.
        /// </summary>
        /// <param name="query">Query; null uses the defaults (newest first).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="Switchboard.Core.EnumerationQueryException">Thrown when a filter value is invalid.</exception>
        public Task<EnumerationResult<SlowRequest>> EnumerateSlowRequestsAsync(SlowRequestEnumerationQuery? query, CancellationToken token = default)
        {
            return _Driver.EnumerateSlowRequestsAsync(query, token);
        }

        /// <summary>
        /// Fold sample rows into gauge series (see <see cref="ReadGaugeSeriesAsync"/>). Rows of a <c>Shared</c> gauge with
        /// the same dimension values are merged across instances (one instance samples at a time). Within a group and
        /// bucket, an <c>Instance</c> gauge's rows are summed (last, minimum, maximum, and sum added; the sample count is
        /// the most of any one row, so <c>Average</c> is the average total per sample), except
        /// <c>ProcessCpuPercent</c> and the 0 or 1 gauges, which are averaged (sample counts added). A bucket with no row
        /// is a gap (<c>SampleCount</c> 0, values null).
        /// </summary>
        /// <param name="rows">Rows of one tier.</param>
        /// <param name="query">The query that read them (tier, window, gauges).</param>
        /// <param name="groupBy">Dimension to group by.</param>
        /// <param name="nowUtc">Current time, UTC (marks the open bucket).</param>
        /// <returns>Series lists, one per gauge of the query.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="rows"/> or <paramref name="query"/> is null.</exception>
        public static List<List<AnalyticsGaugeSeries>> BuildGaugeSeries(IEnumerable<AnalyticsSampleRow> rows, AnalyticsSampleQuery query, AnalyticsDimensionEnum groupBy, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(rows);
            ArgumentNullException.ThrowIfNull(query);
            int tier = query.BucketMinutes < 1 ? 1 : query.BucketMinutes;

            // Gauge -> group value ("" when ungrouped) -> bucket start -> rows by row key (Shared merged).
            Dictionary<string, Dictionary<string, Dictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>>> byGauge
                = new Dictionary<string, Dictionary<string, Dictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>>>(StringComparer.Ordinal);
            foreach (AnalyticsSampleRow row in rows)
            {
                AnalyticsGaugeDefinition? definition = AnalyticsGaugeNames.Definition(row.Gauge);
                if (definition == null) continue;
                string? group = GroupValue(definition, row, groupBy);
                if (!byGauge.TryGetValue(definition.Name, out Dictionary<string, Dictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>>? groups))
                {
                    groups = new Dictionary<string, Dictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>>(StringComparer.Ordinal);
                    byGauge[definition.Name] = groups;
                }
                string groupKey = group ?? "";
                if (!groups.TryGetValue(groupKey, out Dictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>? buckets))
                {
                    buckets = new Dictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>();
                    groups[groupKey] = buckets;
                }
                if (!buckets.TryGetValue(row.BucketStartUtc, out Dictionary<string, AnalyticsSampleRow>? cells))
                {
                    cells = new Dictionary<string, AnalyticsSampleRow>(StringComparer.Ordinal);
                    buckets[row.BucketStartUtc] = cells;
                }
                string cellKey = definition.Scope == GaugeScopeEnum.Shared ? row.RowKey() : row.InstanceId + "\u001e" + row.RowKey();
                if (cells.TryGetValue(cellKey, out AnalyticsSampleRow? existing)) existing.Merge(row);
                else cells[cellKey] = row.Clone();
            }

            List<DateTime> starts = new List<DateTime>();
            DateTime from = AnalyticsTiers.Floor(DateTime.SpecifyKind(query.FromUtc, DateTimeKind.Utc), tier);
            DateTime to = DateTime.SpecifyKind(query.ToUtc, DateTimeKind.Utc);
            for (DateTime t = from; t < to && starts.Count < MaxPoints; t = t.AddMinutes(tier)) starts.Add(t);

            List<List<AnalyticsGaugeSeries>> result = new List<List<AnalyticsGaugeSeries>>();
            List<string> gauges = query.Gauges ?? new List<string>(AnalyticsGaugeNames.All);
            foreach (string name in gauges)
            {
                List<AnalyticsGaugeSeries> list = new List<AnalyticsGaugeSeries>();
                result.Add(list);
                AnalyticsGaugeDefinition? definition = AnalyticsGaugeNames.Definition(name);
                if (definition == null) continue;
                bool grouped = HasGroup(definition, groupBy);
                bool average = AnalyticsGaugeNames.AveragesAcrossInstances(definition);

                byGauge.TryGetValue(definition.Name, out Dictionary<string, Dictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>>? groups);
                if (groups == null || groups.Count == 0)
                {
                    if (!grouped) list.Add(NewSeries(definition, null, null, starts, null, average, tier, nowUtc));
                    continue;
                }

                List<KeyValuePair<double, AnalyticsGaugeSeries>> ranked = new List<KeyValuePair<double, AnalyticsGaugeSeries>>();
                foreach (KeyValuePair<string, Dictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>> g in groups)
                {
                    AnalyticsGaugeSeries series = NewSeries(definition, grouped ? groupBy : null, grouped ? g.Key : null, starts, g.Value, average, tier, nowUtc);
                    double total = 0;
                    int counted = 0;
                    foreach (AnalyticsGaugePoint point in series.Points)
                    {
                        if (!point.Average.HasValue) continue;
                        total += point.Average.Value;
                        counted++;
                    }
                    ranked.Add(new KeyValuePair<double, AnalyticsGaugeSeries>(counted > 0 ? total / counted : Double.MinValue, series));
                }
                ranked.Sort((a, b) => a.Key != b.Key ? b.Key.CompareTo(a.Key) : String.CompareOrdinal(a.Value.Value, b.Value.Value));
                foreach (KeyValuePair<double, AnalyticsGaugeSeries> kvp in ranked) list.Add(kvp.Value);
            }
            return result;
        }

        #endregion

        #region Private-Methods

        private static bool HasGroup(AnalyticsGaugeDefinition definition, AnalyticsDimensionEnum groupBy)
        {
            if (groupBy == AnalyticsDimensionEnum.None) return false;
            if (groupBy == AnalyticsDimensionEnum.Instance) return definition.Scope == GaugeScopeEnum.Instance;
            return definition.Has(groupBy);
        }

        private static string? GroupValue(AnalyticsGaugeDefinition definition, AnalyticsSampleRow row, AnalyticsDimensionEnum groupBy)
        {
            if (!HasGroup(definition, groupBy)) return null;
            switch (groupBy)
            {
                case AnalyticsDimensionEnum.Instance: return row.InstanceId;
                case AnalyticsDimensionEnum.Listener: return row.Listener ?? "";
                case AnalyticsDimensionEnum.Protocol: return row.Protocol ?? "";
                case AnalyticsDimensionEnum.Endpoint: return row.Endpoint ?? "";
                case AnalyticsDimensionEnum.Origin: return row.Origin ?? "";
                case AnalyticsDimensionEnum.Certificate: return row.Certificate ?? "";
                default: return null;
            }
        }

        private static AnalyticsGaugeSeries NewSeries(
            AnalyticsGaugeDefinition definition,
            AnalyticsDimensionEnum? dimension,
            string? value,
            List<DateTime> starts,
            Dictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>? buckets,
            bool average,
            int tier,
            DateTime nowUtc)
        {
            AnalyticsGaugeSeries series = new AnalyticsGaugeSeries
            {
                Gauge = definition.Name,
                Dimension = dimension,
                Value = value,
                Scope = definition.Scope,
                Kind = definition.Kind,
                Unit = definition.Unit
            };
            foreach (DateTime start in starts)
            {
                AnalyticsGaugePoint point = new AnalyticsGaugePoint
                {
                    BucketStartUtc = start,
                    Open = start.AddMinutes(tier) > nowUtc
                };
                if (buckets != null && buckets.TryGetValue(start, out Dictionary<string, AnalyticsSampleRow>? cells) && cells.Count > 0)
                    Fold(point, cells.Values, average);
                series.Points.Add(point);
            }
            return series;
        }

        private static void Fold(AnalyticsGaugePoint point, IEnumerable<AnalyticsSampleRow> cells, bool average)
        {
            double last = 0;
            double min = 0;
            double max = 0;
            double sum = 0;
            long count = 0;
            long mostCount = 0;
            int rows = 0;
            foreach (AnalyticsSampleRow cell in cells)
            {
                if (cell.SampleCount < 1) continue;
                if (average)
                {
                    if (rows == 0 || cell.Min < min) min = cell.Min;
                    if (rows == 0 || cell.Max > max) max = cell.Max;
                }
                else
                {
                    min += cell.Min;
                    max += cell.Max;
                }
                last += cell.Last;
                sum += cell.Sum;
                count += cell.SampleCount;
                if (cell.SampleCount > mostCount) mostCount = cell.SampleCount;
                rows++;
            }
            if (rows == 0) return;

            long samples = average ? count : mostCount;
            point.Last = average ? last / rows : last;
            point.Min = min;
            point.Max = max;
            point.Sum = sum;
            point.SampleCount = samples;
            point.Average = sum / samples;
        }

        #endregion
    }
}
