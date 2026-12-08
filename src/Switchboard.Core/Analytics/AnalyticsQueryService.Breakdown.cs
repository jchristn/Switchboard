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
    /// <c>GET /analytics/breakdown</c> (F4.3) and <c>GET /analytics/histogram</c> (F4.4).
    /// </summary>
    public sealed partial class AnalyticsQueryService
    {
        #region Public-Methods

        /// <summary>
        /// Totals per group over the window, ordered, with the rows past <c>top</c> merged into one <c>(other)</c> row.
        /// </summary>
        /// <param name="q">Parsed query (<see cref="AnalyticsViewEnum.Breakdown"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Breakdown.</returns>
        /// <exception cref="AnalyticsQueryException">Thrown when the window is invalid.</exception>
        public async Task<AnalyticsBreakdownResponse> BreakdownAsync(AnalyticsQuery q, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(q);
            DateTime now = _Clock();
            Window w = ResolveWindow(q, now);

            bool clients = q.GroupBy == AnalyticsDimensionEnum.ClientIp || q.GroupBy == AnalyticsDimensionEnum.UserAgent || q.GroupBy == AnalyticsDimensionEnum.Credential;
            bool estimated = clients || q.GroupBy == AnalyticsDimensionEnum.Host;
            bool counts = estimated || q.GroupBy == AnalyticsDimensionEnum.GrpcStatus;
            AnalyticsBreakdownResponse response = new AnalyticsBreakdownResponse
            {
                GroupBy = q.GroupBy,
                OrderBy = q.OrderBy,
                Latency = q.Latency,
                Top = q.Top,
                Applicable = !clients || _Settings.Analytics.CaptureClients,
                Estimated = estimated
            };

            if (counts)
            {
                await BreakdownCountsAsync(q, w, now, response, token).ConfigureAwait(false);
                return response;
            }

            bool setup = AnalyticsQuery.IsSetupKind(q.Latency);
            AnalyticsBucketQuery bq = BucketQuery(q, w, !setup, setup, false, false);
            List<AnalyticsStoredBucket> buckets = await _Reader.ReadBucketsAsync(bq, token).ConfigureAwait(false);
            List<Row> rows = CollectRows(q, buckets, setup, false, q.GroupBy, out HashSet<string> instances, out HashSet<string> unmeasuredGroups, out bool unmeasuredAny);
            await FillWindowAsync(response, w, instances, now, token).ConfigureAwait(false);

            // Pass 1: order the groups. Only percentile orderings need a histogram per group.
            bool percentileOrder = q.OrderBy == AnalyticsOrderByEnum.P50 || q.OrderBy == AnalyticsOrderByEnum.P95
                || q.OrderBy == AnalyticsOrderByEnum.P99 || q.OrderBy == AnalyticsOrderByEnum.P999;
            Dictionary<string, Agg> groups = new Dictionary<string, Agg>(StringComparer.Ordinal);
            foreach (Row row in rows)
            {
                if (!groups.TryGetValue(row.Group, out Agg? agg))
                {
                    agg = new Agg();
                    groups[row.Group] = agg;
                }
                AddRow(agg, row, q, percentileOrder, false);
            }
            List<string> ordered = groups.Keys.ToList();
            ordered.Sort((a, b) => CompareGroups(a, groups[a], b, groups[b], q.OrderBy, setup));
            response.GroupCount = ordered.Count;
            response.TotalCount = groups.Values.Sum(g => setup ? g.Setups : g.Count);

            // Pass 2: full sums for the shown groups and (other).
            int shown = Math.Min(ordered.Count, q.Top);
            bool hasOther = ordered.Count > q.Top;
            Dictionary<string, int> index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < shown; i++) index[ordered[i]] = i;
            Agg[] full = new Agg[shown + (hasOther ? 1 : 0)];
            for (int i = 0; i < full.Length; i++) full[i] = new Agg();
            foreach (Row row in rows)
            {
                int i = index.TryGetValue(row.Group, out int found) ? found : shown;
                AddRow(full[i], row, q, true, true);
            }

            for (int i = 0; i < full.Length; i++)
            {
                bool other = i == shown;
                string? group = other ? null : ordered[i];
                AnalyticsBreakdownRow r = BuildRow(full[i], group, response.TotalCount, setup);
                r.SetupMeasured = SetupMeasured(q, setup ? q.Latency : (LatencyKindEnum?)null, group, ordered, shown, unmeasuredGroups, unmeasuredAny);
                response.Rows.Add(r);
            }
            return response;
        }

        /// <summary>
        /// The merged latency or size distribution for the filters, in at most <see cref="MaxBins"/> bins.
        /// </summary>
        /// <param name="q">Parsed query (<see cref="AnalyticsViewEnum.Histogram"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Histogram.</returns>
        /// <exception cref="AnalyticsQueryException">Thrown when the window is invalid.</exception>
        public async Task<AnalyticsHistogramResponse> HistogramAsync(AnalyticsQuery q, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(q);
            DateTime now = _Clock();
            Window w = ResolveWindow(q, now);

            LatencyKindEnum? kind = AnalyticsQuery.LatencyOf(q.Measure);
            bool setup = kind.HasValue && AnalyticsQuery.IsSetupKind(kind.Value);
            if (kind.HasValue) q.Latency = kind.Value;
            AnalyticsBucketQuery bq = BucketQuery(q, w, !setup, setup, false, false);
            List<AnalyticsStoredBucket> buckets = await _Reader.ReadBucketsAsync(bq, token).ConfigureAwait(false);
            List<Row> rows = CollectRows(q, buckets, setup, false, AnalyticsDimensionEnum.None, out HashSet<string> instances, out HashSet<string> unmeasuredGroups, out bool unmeasuredAny);

            AnalyticsHistogramResponse response = new AnalyticsHistogramResponse
            {
                Measure = q.Measure,
                Unit = kind.HasValue ? AnalyticsUnitEnum.Ms : AnalyticsUnitEnum.Bytes
            };
            await FillWindowAsync(response, w, instances, now, token).ConfigureAwait(false);

            AnalyticsBucketHistogram merged = kind.HasValue ? new AnalyticsHistogram() : new AnalyticsSizeHistogram();
            foreach (Row row in rows)
            {
                if (row.Setup != null)
                {
                    merged.Merge(row.Setup.Histogram);
                }
                else if (row.Series != null)
                {
                    if (kind.HasValue)
                    {
                        AnalyticsHistogram? h = LatencyOf(row.Series, kind.Value);
                        if (h != null) merged.Merge(h);
                    }
                    else
                    {
                        merged.Merge(q.Measure == HistogramMeasureEnum.RequestBytes ? row.Series.RequestSize : row.Series.ResponseSize);
                    }
                }
            }

            response.Count = merged.Count;
            response.Summary = kind.HasValue ? Summary(merged, null) : null;
            response.SetupMeasured = SetupMeasured(q, setup ? kind : null, null, new List<string>(), 0, unmeasuredGroups, unmeasuredAny);
            response.Bins = BuildBins(merged, kind.HasValue ? 1000.0 : 1.0);
            return response;
        }

        #endregion

        #region Private-Methods

        // groupBy grpcStatus, host, clientIp, userAgent, credential: counts kept per listener and endpoint, outside the
        // series key, with the requests by status class. Filters on other dimensions do not apply to them.
        private async Task BreakdownCountsAsync(AnalyticsQuery q, Window w, DateTime now, AnalyticsBreakdownResponse response, CancellationToken token)
        {
            if (!response.Applicable)
            {
                await FillWindowAsync(response, w, new List<string>(), now, token).ConfigureAwait(false);
                return;
            }

            AnalyticsBucketQuery bq = new AnalyticsBucketQuery
            {
                BucketMinutes = w.Tier,
                FromUtc = w.From,
                ToUtc = w.To,
                IncludeSeries = false,
                IncludeSetup = false,
                IncludeCounters = false,
                IncludeDimensions = true
            };
            if (q.Instances.Count > 0) bq.Instances = new List<string>(q.Instances);
            if (q.Listeners.Count > 0) bq.Listeners = NormalizeListeners(q.Listeners);
            if (q.Endpoints.Count > 0 && !q.Endpoints.Contains(NoneName)) bq.Endpoints = new List<string>(q.Endpoints);
            List<AnalyticsStoredBucket> buckets = await _Reader.ReadBucketsAsync(bq, token).ConfigureAwait(false);

            string kind = q.GroupBy.ToString();
            HashSet<string> instances = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<string, AnalyticsDimensionCount> groups = new Dictionary<string, AnalyticsDimensionCount>(StringComparer.Ordinal);
            foreach (AnalyticsStoredBucket bucket in buckets)
            {
                if (!bucket.Rollups.IsEmpty) instances.Add(bucket.InstanceId);
                foreach (KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionCount> kvp in bucket.Rollups.Dimensions)
                {
                    if (!String.Equals(kvp.Key.Name, kind, StringComparison.Ordinal)) continue;
                    if (q.Listeners.Count > 0 && !q.Listeners.Any(l => String.Equals(l, kvp.Key.Listener, StringComparison.OrdinalIgnoreCase))) continue;
                    if (!MatchesValue(q.Endpoints, kvp.Key.Endpoint)) continue;
                    string value = q.GroupBy == AnalyticsDimensionEnum.GrpcStatus ? GrpcStatusName(kvp.Key.Value) : (String.IsNullOrEmpty(kvp.Key.Value) ? NoneName : kvp.Key.Value);
                    if (!groups.TryGetValue(value, out AnalyticsDimensionCount? current))
                    {
                        current = new AnalyticsDimensionCount();
                        groups[value] = current;
                    }
                    current.Add(kvp.Value);
                }
            }
            await FillWindowAsync(response, w, instances, now, token).ConfigureAwait(false);

            List<string> ordered = groups.Keys.ToList();
            if (q.OrderBy == AnalyticsOrderByEnum.Value) ordered.Sort(String.CompareOrdinal);
            else ordered.Sort((a, b) => CompareCounts(a, groups[a], b, groups[b], q.OrderBy));
            response.GroupCount = ordered.Count;
            response.TotalCount = groups.Values.Sum(g => g.Count);

            int shown = Math.Min(ordered.Count, q.Top);
            for (int i = 0; i < shown; i++) response.Rows.Add(BuildCountRow(groups[ordered[i]], ordered[i], response.TotalCount));
            if (ordered.Count > shown)
            {
                AnalyticsDimensionCount rest = new AnalyticsDimensionCount();
                for (int i = shown; i < ordered.Count; i++) rest.Add(groups[ordered[i]]);
                response.Rows.Add(BuildCountRow(rest, null, response.TotalCount));
            }
        }

        // Count breakdowns order by errors and error rate as series breakdowns do; every other ordering is by count.
        private static int CompareCounts(string aKey, AnalyticsDimensionCount a, string bKey, AnalyticsDimensionCount b, AnalyticsOrderByEnum orderBy)
        {
            int cmp = 0;
            if (orderBy == AnalyticsOrderByEnum.Errors) cmp = b.ErrorCount.CompareTo(a.ErrorCount);
            else if (orderBy == AnalyticsOrderByEnum.ErrorRate) cmp = Fraction(b.ErrorCount, b.Count).CompareTo(Fraction(a.ErrorCount, a.Count));
            if (cmp == 0) cmp = b.Count.CompareTo(a.Count);
            return cmp != 0 ? cmp : String.CompareOrdinal(aKey, bKey);
        }

        private static double Fraction(long part, long whole)
        {
            return whole == 0 ? 0 : (double)part / whole;
        }

        private static AnalyticsBreakdownRow BuildCountRow(AnalyticsDimensionCount c, string? group, long total)
        {
            return new AnalyticsBreakdownRow
            {
                Value = group,
                Other = group == null,
                Count = c.Count,
                SharePercent = Share(c.Count, total),
                SuccessCount = c.SuccessCount,
                ClientErrorCount = c.ClientErrorCount,
                ServerErrorCount = c.ServerErrorCount,
                ErrorRate = Rate(c.ErrorCount, c.Count)
            };
        }

        private static int CompareGroups(string aKey, Agg a, string bKey, Agg b, AnalyticsOrderByEnum orderBy, bool setup)
        {
            if (orderBy == AnalyticsOrderByEnum.Value) return String.CompareOrdinal(aKey, bKey);
            double av = OrderValue(a, orderBy, setup);
            double bv = OrderValue(b, orderBy, setup);
            int cmp = bv.CompareTo(av);
            if (cmp == 0) cmp = (setup ? b.Setups : b.Count).CompareTo(setup ? a.Setups : a.Count);
            return cmp != 0 ? cmp : String.CompareOrdinal(aKey, bKey);
        }

        private static double OrderValue(Agg a, AnalyticsOrderByEnum orderBy, bool setup)
        {
            switch (orderBy)
            {
                case AnalyticsOrderByEnum.Errors: return a.Errors;
                case AnalyticsOrderByEnum.ErrorRate: return a.Count == 0 ? 0 : (double)a.Errors / a.Count;
                case AnalyticsOrderByEnum.Bytes: return a.BytesIn + a.BytesOut;
                case AnalyticsOrderByEnum.BytesIn: return a.BytesIn;
                case AnalyticsOrderByEnum.BytesOut: return a.BytesOut;
                case AnalyticsOrderByEnum.P50: return a.Latency != null ? a.Latency.GetPercentile(50) : -1;
                case AnalyticsOrderByEnum.P95: return a.Latency != null ? a.Latency.GetPercentile(95) : -1;
                case AnalyticsOrderByEnum.P99: return a.Latency != null ? a.Latency.GetPercentile(99) : -1;
                case AnalyticsOrderByEnum.P999: return a.Latency != null ? a.Latency.GetPercentile(99.9) : -1;
                case AnalyticsOrderByEnum.Avg: return a.LatencyCount == 0 ? -1 : (double)a.SumLatencyUs / a.LatencyCount;
                case AnalyticsOrderByEnum.Max: return a.LatencyCount == 0 ? -1 : a.MaxLatencyUs;
                default: return setup ? a.Setups : a.Count;
            }
        }

        private static AnalyticsBreakdownRow BuildRow(Agg a, string? group, long total, bool setup)
        {
            AnalyticsBreakdownRow r = new AnalyticsBreakdownRow { Value = group, Other = group == null };
            if (setup)
            {
                r.Count = a.Setups;
                r.SharePercent = Share(a.Setups, total);
                r.Latency = Summary(a.Latency, null);
                return r;
            }
            r.Count = a.Count;
            r.SharePercent = Share(a.Count, total);
            r.SuccessCount = a.Success;
            r.ClientErrorCount = a.ClientError;
            r.ServerErrorCount = a.ServerError;
            r.ErrorRate = Rate(a.Errors, a.Count);
            r.BytesIn = a.BytesIn;
            r.BytesOut = a.BytesOut;
            if (a.RequestSize != null && a.RequestSize.Count > 0)
            {
                r.RequestBytesAvg = Math.Round(a.RequestSize.Average, 2);
                r.RequestBytesP95 = SizeUpperBound(a.RequestSize, 95);
            }
            if (a.ResponseSize != null && a.ResponseSize.Count > 0)
            {
                r.ResponseBytesAvg = Math.Round(a.ResponseSize.Average, 2);
                r.ResponseBytesP95 = SizeUpperBound(a.ResponseSize, 95);
            }
            r.Total = Summary(a.Total, null);
            r.Ttfb = Summary(a.Ttfb, null);
            r.Origin = Summary(a.Origin, null);
            r.Latency = Summary(a.Latency, null);
            return r;
        }

        private static double Share(long count, long total)
        {
            return total == 0 ? 0 : Math.Round(count * 100.0 / total, 2);
        }

        // The exclusive upper bound (a power of two) of the size bucket holding a percentile, nearest rank.
        private static long SizeUpperBound(AnalyticsSizeHistogram h, double percentile)
        {
            long total = h.Count;
            if (total == 0) return 0;
            long rank = Math.Max(1, (long)Math.Ceiling(percentile / 100.0 * total));
            long cumulative = 0;
            for (int i = 0; i < h.BucketCount; i++)
            {
                cumulative += h.GetBucketCount(i);
                if (cumulative >= rank)
                {
                    if (i == 0) return 0;
                    if (i == h.BucketCount - 1) return h.GetLowerBound(i);
                    return h.GetUpperBound(i) + 1;
                }
            }
            return h.Max;
        }

        // Non-empty buckets ascending, each run of empty buckets between them as one empty bin, leading and trailing empty
        // buckets dropped; adjacent bins are merged in pairs until at most MaxBins remain.
        private static List<AnalyticsHistogramBin> BuildBins(AnalyticsBucketHistogram h, double scale)
        {
            List<AnalyticsHistogramBin> bins = new List<AnalyticsHistogramBin>();
            int first = -1;
            int last = -1;
            for (int i = 0; i < h.BucketCount; i++)
            {
                if (h.GetBucketCount(i) == 0) continue;
                if (first < 0) first = i;
                last = i;
            }
            if (first < 0) return bins;
            AnalyticsHistogramBin? emptyRun = null;
            for (int i = first; i <= last; i++)
            {
                long count = h.GetBucketCount(i);
                double lower = h.GetLowerBound(i) / scale;
                double upper = (h.GetUpperBound(i) + 1) / scale;
                if (count == 0)
                {
                    if (emptyRun == null)
                    {
                        emptyRun = new AnalyticsHistogramBin { LowerBound = Round(lower), UpperBound = Round(upper), Count = 0 };
                        bins.Add(emptyRun);
                    }
                    else
                    {
                        emptyRun.UpperBound = Round(upper);
                    }
                    continue;
                }
                emptyRun = null;
                bins.Add(new AnalyticsHistogramBin { LowerBound = Round(lower), UpperBound = Round(upper), Count = count });
            }
            while (bins.Count > MaxBins)
            {
                List<AnalyticsHistogramBin> merged = new List<AnalyticsHistogramBin>((bins.Count + 1) / 2);
                for (int i = 0; i < bins.Count; i += 2)
                {
                    if (i + 1 >= bins.Count)
                    {
                        merged.Add(bins[i]);
                        break;
                    }
                    merged.Add(new AnalyticsHistogramBin { LowerBound = bins[i].LowerBound, UpperBound = bins[i + 1].UpperBound, Count = bins[i].Count + bins[i + 1].Count });
                }
                bins = merged;
            }
            return bins;
        }

        #endregion
    }
}
