#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// <c>GET /analytics/series</c> (F4.2).
    /// </summary>
    public sealed partial class AnalyticsQueryService
    {
        #region Public-Methods

        /// <summary>
        /// A time series over the window, optionally split into groups: every bucket present, the open one marked, groups
        /// past <c>top</c> merged into <c>(other)</c>.
        /// </summary>
        /// <param name="q">Parsed query (<see cref="AnalyticsViewEnum.Series"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Series.</returns>
        /// <exception cref="AnalyticsQueryException">Thrown when the window is invalid.</exception>
        public async Task<AnalyticsSeriesResponse> SeriesAsync(AnalyticsQuery q, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(q);
            DateTime now = _Clock();
            Window w = ResolveWindow(q, now);

            bool counter = q.Metric == AnalyticsMetricEnum.Counter;
            bool latency = q.Metric == AnalyticsMetricEnum.Latency;
            bool setup = latency && AnalyticsQuery.IsSetupKind(q.Latency);
            bool seriesRows = !counter && !setup;

            AnalyticsBucketQuery bq = BucketQuery(q, w, seriesRows, setup, counter, false);
            List<AnalyticsStoredBucket> buckets = await _Reader.ReadBucketsAsync(bq, token).ConfigureAwait(false);
            List<Row> rows = CollectRows(q, buckets, setup, counter, q.GroupBy, out HashSet<string> instances, out HashSet<string> unmeasuredGroups, out bool unmeasuredAny);

            AnalyticsSeriesResponse response = new AnalyticsSeriesResponse
            {
                Metric = q.Metric,
                Latency = latency ? q.Latency : (LatencyKindEnum?)null,
                Percentiles = latency ? new List<PercentileEnum>(q.Percentiles) : null,
                Counter = counter ? q.Counter : null,
                GroupBy = q.GroupBy,
                Top = q.Top
            };
            await FillWindowAsync(response, w, instances, now, token).ConfigureAwait(false);

            // Pass 1: rank the groups by the metric's total (no histograms needed).
            Dictionary<string, Agg> totals = new Dictionary<string, Agg>(StringComparer.Ordinal);
            foreach (Row row in rows)
            {
                if (!totals.TryGetValue(row.Group, out Agg? agg))
                {
                    agg = new Agg();
                    totals[row.Group] = agg;
                }
                AddRow(agg, row, q, false, false);
            }
            if (q.GroupBy == AnalyticsDimensionEnum.None && !totals.ContainsKey("")) totals[""] = new Agg();

            List<string> ranked = totals.Keys.ToList();
            ranked.Sort((a, b) =>
            {
                int cmp = RankValue(totals[b], q).CompareTo(RankValue(totals[a], q));
                return cmp != 0 ? cmp : String.CompareOrdinal(a, b);
            });
            response.GroupCount = ranked.Count;

            Dictionary<string, int> seriesIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            int shown = Math.Min(ranked.Count, q.Top);
            for (int i = 0; i < shown; i++) seriesIndex[ranked[i]] = i;
            bool hasOther = ranked.Count > q.Top;
            int seriesCount = shown + (hasOther ? 1 : 0);

            // Pass 2: per bucket, per shown series (and (other)), with histograms only while the bucket is built.
            Agg[][] perPoint = new Agg[seriesCount][];
            for (int s = 0; s < seriesCount; s++) perPoint[s] = new Agg[w.Points];
            Agg all = new Agg();
            Agg[] allPerPoint = new Agg[w.Points];
            foreach (IGrouping<DateTime, Row> bucket in rows.GroupBy(r => r.BucketStartUtc))
            {
                int index = w.IndexOf(bucket.Key);
                if (index < 0) continue;
                foreach (Row row in bucket)
                {
                    int s = seriesIndex.TryGetValue(row.Group, out int found) ? found : shown;
                    Agg cell = perPoint[s][index] ??= new Agg();
                    AddRow(cell, row, q, latency, false);
                    Agg allCell = allPerPoint[index] ??= new Agg();
                    AddRow(allCell, row, q, false, false);
                    AddRow(all, row, q, latency, false);
                }
                // Percentiles of this bucket are computed now, so its histograms can be released.
                for (int s = 0; s < seriesCount; s++)
                {
                    Agg? cell = perPoint[s][index];
                    if (cell != null) cell.Summary = latency ? Summary(cell.Latency, q.Percentiles) : null;
                    if (cell != null) cell.Latency = null;
                }
            }

            for (int s = 0; s < seriesCount; s++)
            {
                bool other = s == shown;
                string group = other ? OtherName : ranked[s];
                AnalyticsSeries series = new AnalyticsSeries
                {
                    Name = q.GroupBy == AnalyticsDimensionEnum.None ? "All" : group,
                    Dimension = q.GroupBy == AnalyticsDimensionEnum.None ? (AnalyticsDimensionEnum?)null : q.GroupBy,
                    Value = q.GroupBy == AnalyticsDimensionEnum.None || other ? null : group,
                    Other = other,
                    SetupMeasured = SetupMeasured(q, setup ? q.Latency : (LatencyKindEnum?)null, other ? null : group, ranked, shown, unmeasuredGroups, unmeasuredAny)
                };
                for (int i = 0; i < w.Points; i++) series.Points.Add(BuildPoint(perPoint[s][i], w, i, now, q));
                response.Series.Add(series);
            }

            response.Totals = BuildTotals(all, allPerPoint, w, now, q, latency);
            return response;
        }

        #endregion

        #region Private-Methods

        // Turn the buckets into rows in the query's groups, applying the filters the database could not. Also collects
        // the instances with rows, and which groups left HTTP/3 origin connections out of a setup kind.
        private List<Row> CollectRows(
            AnalyticsQuery q,
            List<AnalyticsStoredBucket> buckets,
            bool setup,
            bool counter,
            AnalyticsDimensionEnum groupBy,
            out HashSet<string> instances,
            out HashSet<string> unmeasuredGroups,
            out bool unmeasuredAny)
        {
            instances = new HashSet<string>(StringComparer.Ordinal);
            unmeasuredGroups = new HashSet<string>(StringComparer.Ordinal);
            unmeasuredAny = false;
            List<Row> rows = new List<Row>();
            bool connectPhases = setup && (q.Latency == LatencyKindEnum.OriginDns || q.Latency == LatencyKindEnum.OriginConnect || q.Latency == LatencyKindEnum.OriginTls);
            foreach (AnalyticsStoredBucket bucket in buckets)
            {
                AnalyticsRollupSet set = bucket.Rollups;
                if (!set.IsEmpty) instances.Add(bucket.InstanceId);
                if (counter)
                {
                    foreach (KeyValuePair<AnalyticsCounterKey, long> kvp in set.Counters)
                    {
                        if (!String.Equals(kvp.Key.Name, q.Counter, StringComparison.Ordinal) || !MatchesCounter(q, kvp.Key)) continue;
                        rows.Add(new Row { BucketStartUtc = bucket.BucketStartUtc, Group = CounterValue(kvp.Key, groupBy, bucket.InstanceId), Value = kvp.Value });
                    }
                }
                else if (setup)
                {
                    foreach (AnalyticsSetupRollup r in set.Setup.Values)
                    {
                        if (!MatchesSetup(q, r.Key)) continue;
                        string group = SetupValue(r.Key, groupBy, bucket.InstanceId);
                        // HTTP/3 origin connections are counted as unmeasured under OriginConnect only; they leave all three
                        // connect phases out.
                        if (connectPhases && r.Key.Kind == LatencyKindEnum.OriginConnect && r.Unmeasured > 0)
                        {
                            unmeasuredAny = true;
                            unmeasuredGroups.Add(group);
                        }
                        if (r.Key.Kind != q.Latency) continue;
                        rows.Add(new Row { BucketStartUtc = bucket.BucketStartUtc, Group = group, Setup = r });
                    }
                }
                else
                {
                    foreach (AnalyticsSeriesRollup r in set.Series.Values)
                    {
                        if (!MatchesSeries(q, r.Key)) continue;
                        rows.Add(new Row { BucketStartUtc = bucket.BucketStartUtc, Group = AnalyticsReader.DimensionValue(r.Key, groupBy, bucket.InstanceId), Series = r });
                    }
                }
            }
            return rows;
        }

        private static void AddRow(Agg agg, Row row, AnalyticsQuery q, bool latencyHistogram, bool full)
        {
            if (row.Series != null)
            {
                LatencyKindEnum? kind = q.View == AnalyticsViewEnum.Series && q.Metric != AnalyticsMetricEnum.Latency ? (LatencyKindEnum?)null : q.Latency;
                agg.AddSeries(row.Series, kind, latencyHistogram, full);
            }
            else if (row.Setup != null)
            {
                agg.AddSetup(row.Setup, latencyHistogram);
            }
            else
            {
                agg.CounterValue += row.Value;
            }
        }

        private static double RankValue(Agg a, AnalyticsQuery q)
        {
            switch (q.Metric)
            {
                case AnalyticsMetricEnum.Errors: return a.Errors;
                case AnalyticsMetricEnum.BytesIn: return a.BytesIn;
                case AnalyticsMetricEnum.BytesOut: return a.BytesOut;
                case AnalyticsMetricEnum.Counter: return a.CounterValue;
                case AnalyticsMetricEnum.Latency: return AnalyticsQuery.IsSetupKind(q.Latency) ? a.Setups : a.Count;
                default: return a.Count;
            }
        }

        // False when HTTP/3 origin connections were left out of one of the connect phases for this group. Grouped by a
        // dimension the unmeasured count does not carry, any unmeasured connection in the window counts.
        private static bool SetupMeasured(AnalyticsQuery q, LatencyKindEnum? kind, string? group, List<string> ranked, int shown, HashSet<string> unmeasuredGroups, bool unmeasuredAny)
        {
            if (!kind.HasValue || !unmeasuredAny) return true;
            if (kind.Value != LatencyKindEnum.OriginDns && kind.Value != LatencyKindEnum.OriginConnect && kind.Value != LatencyKindEnum.OriginTls) return true;
            bool carried = q.GroupBy == AnalyticsDimensionEnum.None || q.GroupBy == AnalyticsDimensionEnum.Instance || q.GroupBy == AnalyticsDimensionEnum.Origin;
            if (!carried) return false;
            if (q.GroupBy == AnalyticsDimensionEnum.None) return false;
            if (group != null) return !unmeasuredGroups.Contains(group);
            for (int i = shown; i < ranked.Count; i++)
            {
                if (unmeasuredGroups.Contains(ranked[i])) return false;
            }
            return true;
        }

        private static AnalyticsSeriesPoint BuildPoint(Agg? a, Window w, int index, DateTime now, AnalyticsQuery q)
        {
            DateTime start = w.StartOf(index);
            double seconds = BucketSeconds(w, start, now);
            AnalyticsSeriesPoint p = new AnalyticsSeriesPoint { BucketStartUtc = start, Open = IsOpen(w, start, now) };
            if (q.Metric == AnalyticsMetricEnum.Concurrency)
            {
                p.AverageConcurrent = 0;
                p.PeakConcurrent = 0;
            }
            if (q.Metric == AnalyticsMetricEnum.Counter)
            {
                p.CounterValue = 0;
                p.CounterPerSecond = 0;
            }
            if (a == null) return p;
            p.Count = a.Count;
            p.SuccessCount = a.Success;
            p.ClientErrorCount = a.ClientError;
            p.ServerErrorCount = a.ServerError;
            p.ErrorRate = Rate(a.Errors, a.Count);
            p.RequestsPerSecond = Round(a.Count / seconds);
            p.BytesIn = a.BytesIn;
            p.BytesOut = a.BytesOut;
            p.BytesInPerSecond = Round(a.BytesIn / seconds);
            p.BytesOutPerSecond = Round(a.BytesOut / seconds);
            if (q.Metric == AnalyticsMetricEnum.Latency) p.Latency = a.Summary;
            if (q.Metric == AnalyticsMetricEnum.Concurrency)
            {
                p.AverageConcurrent = Round(a.TotalUs / 1000000.0 / seconds);
                p.PeakConcurrent = a.PeakConcurrent;
            }
            if (q.Metric == AnalyticsMetricEnum.Counter)
            {
                p.CounterValue = a.CounterValue;
                p.CounterPerSecond = Round(a.CounterValue / seconds);
            }
            return p;
        }

        private static AnalyticsSeriesTotals BuildTotals(Agg all, Agg[] perPoint, Window w, DateTime now, AnalyticsQuery q, bool latency)
        {
            AnalyticsSeriesTotals t = new AnalyticsSeriesTotals
            {
                Count = all.Count,
                SuccessCount = all.Success,
                ClientErrorCount = all.ClientError,
                ServerErrorCount = all.ServerError,
                ErrorRate = Rate(all.Errors, all.Count),
                BytesIn = all.BytesIn,
                BytesOut = all.BytesOut
            };
            double peak = 0;
            DateTime? peakStart = null;
            double windowSeconds = 0;
            for (int i = 0; i < w.Points; i++)
            {
                DateTime start = w.StartOf(i);
                double seconds = BucketSeconds(w, start, now);
                if (start <= now) windowSeconds += seconds;
                Agg? a = perPoint[i];
                if (a == null || a.Count == 0) continue;
                double rate = a.Count / seconds;
                if (rate > peak)
                {
                    peak = rate;
                    peakStart = start;
                }
            }
            if (peakStart.HasValue)
            {
                t.PeakRequestsPerSecond = Round(peak);
                t.PeakBucketStartUtc = peakStart;
            }
            if (latency) t.Latency = Summary(all.Latency, q.Percentiles);
            if (q.Metric == AnalyticsMetricEnum.Concurrency)
            {
                t.AverageConcurrent = windowSeconds > 0 ? Round(all.TotalUs / 1000000.0 / windowSeconds) : 0;
                t.PeakConcurrent = all.PeakConcurrent;
            }
            if (q.Metric == AnalyticsMetricEnum.Counter) t.CounterValue = all.CounterValue;
            return t;
        }

        #endregion
    }
}
