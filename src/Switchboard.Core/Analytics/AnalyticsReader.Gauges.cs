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
    /// Gauge samples (for <c>GET /analytics/gauges</c>, built by <see cref="AnalyticsQueryService"/>) and slow requests
    /// (<c>/analytics/slow-requests</c>).
    /// </summary>
    public sealed partial class AnalyticsReader
    {
        #region Public-Methods

        /// <summary>
        /// Read the stored gauge samples of a tier and window for the named gauges, in the shape
        /// <see cref="AnalyticsQueryService.GaugeSamples"/> takes. The query's instances narrow only <c>Instance</c>
        /// gauges, and its listeners, protocols, endpoints, and origins only the gauges with that dimension. Rows of a
        /// <c>Shared</c> gauge with the same bucket and dimension values are merged into one sample (one instance samples
        /// at a time, so a handover within a bucket is not counted twice); the merged sample carries the instance that
        /// sampled last. <see cref="AnalyticsGaugeSample.LastSampleUtc"/> is the bucket start (sample times are not
        /// stored).
        /// </summary>
        /// <param name="query">Tier, window, and filters.</param>
        /// <param name="gauges">Gauge names (catalog spelling); empty reads every gauge.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Samples, one per stored row (shared rows merged).</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="query"/> or <paramref name="gauges"/> is null.</exception>
        public async Task<List<AnalyticsGaugeSample>> ReadGaugeSamplesAsync(AnalyticsBucketQuery query, IReadOnlyList<string> gauges, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            ArgumentNullException.ThrowIfNull(gauges);
            AnalyticsSampleQuery sq = new AnalyticsSampleQuery
            {
                BucketMinutes = query.BucketMinutes,
                FromUtc = query.FromUtc,
                ToUtc = query.ToUtc,
                Gauges = gauges.Count > 0 ? new List<string>(gauges) : null,
                Instances = query.Instances,
                Listeners = query.Listeners,
                Protocols = query.Protocols,
                Endpoints = query.Endpoints,
                Origins = query.Origins
            };
            List<AnalyticsSampleRow> rows = await _Driver.ReadAnalyticsSamplesAsync(sq, token).ConfigureAwait(false);
            return ToGaugeSamples(rows);
        }

        /// <summary>
        /// Convert sample rows to <see cref="AnalyticsGaugeSample"/>s, merging <c>Shared</c> rows with the same bucket and
        /// dimension values across instances (see <see cref="ReadGaugeSamplesAsync"/>).
        /// </summary>
        /// <param name="rows">Rows, in any order.</param>
        /// <returns>Samples.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="rows"/> is null.</exception>
        public static List<AnalyticsGaugeSample> ToGaugeSamples(IEnumerable<AnalyticsSampleRow> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            List<AnalyticsGaugeSample> result = new List<AnalyticsGaugeSample>();
            Dictionary<string, AnalyticsSampleRow> shared = new Dictionary<string, AnalyticsSampleRow>(StringComparer.Ordinal);
            List<AnalyticsSampleRow> sharedOrder = new List<AnalyticsSampleRow>();
            foreach (AnalyticsSampleRow row in rows)
            {
                if (row.Scope != GaugeScopeEnum.Shared)
                {
                    result.Add(ToSample(row));
                    continue;
                }
                string key = row.BucketMinutes + "\u001e" + row.BucketStartUtc.Ticks + "\u001e" + row.RowKey();
                if (shared.TryGetValue(key, out AnalyticsSampleRow? existing))
                {
                    existing.Merge(row);
                    existing.InstanceId = row.InstanceId;
                }
                else
                {
                    AnalyticsSampleRow copy = row.Clone();
                    shared[key] = copy;
                    sharedOrder.Add(copy);
                }
            }
            foreach (AnalyticsSampleRow row in sharedOrder) result.Add(ToSample(row));
            return result;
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

        #endregion

        #region Private-Methods

        private static AnalyticsGaugeSample ToSample(AnalyticsSampleRow row)
        {
            return new AnalyticsGaugeSample
            {
                BucketMinutes = row.BucketMinutes,
                BucketStartUtc = row.BucketStartUtc,
                InstanceId = row.InstanceId,
                Gauge = row.Gauge,
                Listener = row.Listener,
                Protocol = row.Protocol,
                Endpoint = row.Endpoint,
                Origin = row.Origin,
                Certificate = row.Certificate,
                Last = row.Last,
                Min = row.Min,
                Max = row.Max,
                Sum = row.Sum,
                Count = row.SampleCount,
                LastSampleUtc = row.BucketStartUtc
            };
        }

        #endregion
    }
}
