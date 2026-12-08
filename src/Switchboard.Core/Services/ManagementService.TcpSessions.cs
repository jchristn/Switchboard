#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Security;

    /// <summary>
    /// Management API: TCP session history (v7, F11), mirroring the request history routes. Reads accept read-only
    /// credentials: <c>GET /tcp-sessions</c> and <c>POST /tcp-sessions/enumerate</c>, <c>GET /tcp-sessions/{id}</c> (the
    /// connection GUID or the numeric id), <c>GET /tcp-sessions/stats</c>, <c>GET /tcp-sessions/timeseries</c>, and the
    /// open connections of this instance at <c>GET /tcp-sessions/active</c> and
    /// <c>POST /tcp-sessions/active/enumerate</c>. <c>POST /tcp-sessions/cleanup</c> needs write access.
    /// </summary>
    public partial class ManagementService
    {
        #region Private-Methods-TcpSessions

        private void InitializeTcpSessionRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/tcp-sessions", GetTcpSessionsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/tcp-sessions/enumerate", GetTcpSessionsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/tcp-sessions/active", GetActiveTcpSessionsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/tcp-sessions/active/enumerate", GetActiveTcpSessionsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/tcp-sessions/cleanup", RunTcpSessionCleanupAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/tcp-sessions/stats", GetTcpSessionStatsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/tcp-sessions/timeseries", GetTcpSessionTimeSeriesAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/tcp-sessions/{id}", GetTcpSessionByIdAsync);
        }

        private async Task GetTcpSessionsAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<TcpSessionEnumerationQuery, TcpSessionRecord>(ctx, _Client.TcpSessions.EnumerateAsync).ConfigureAwait(false);
        }

        private async Task GetTcpSessionByIdAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? idStr = ctx.Request.Url.Parameters["id"];
                TcpSessionRecord? session = null;

                // Try GUID first, then numeric ID
                if (Guid.TryParse(idStr, out Guid guid))
                {
                    session = await _Client.TcpSessions.GetByConnectionGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                }
                else if (Int64.TryParse(idStr, out long id))
                {
                    session = await _Client.TcpSessions.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                }
                else
                {
                    await SendBadRequest(ctx, "Invalid ID or GUID").ConfigureAwait(false);
                    return;
                }

                if (session == null) { await SendNotFound(ctx, "TCP session not found").ConfigureAwait(false); return; }

                await SendOk(ctx, session).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task RunTcpSessionCleanupAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }

                // Get optional days parameter
                int days = Int32.TryParse(ctx.Request.Query.Elements["days"], out int daysVal) ? daysVal : 0;

                int deleted = 0;
                if (days > 0)
                {
                    DateTime cutoff = DateTime.UtcNow.AddDays(-days);
                    deleted = await _Client.TcpSessions.DeleteOlderThanAsync(cutoff, ctx.Token).ConfigureAwait(false);
                }

                await SendOk(ctx, new { deletedRecords = deleted }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetTcpSessionStatsAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                Dictionary<TcpOutcomeEnum, long> counts = await _Client.TcpSessions.CountByOutcomeAsync(ctx.Token).ConfigureAwait(false);
                long totalCount = counts.Values.Sum();
                long failedCount = counts.Where(kv => TcpCloseReasons.IsFailure(kv.Key)).Sum(kv => kv.Value);

                await SendOk(ctx, new
                {
                    totalSessions = totalCount,
                    failedSessions = failedCount,
                    successRate = totalCount > 0 ? Math.Round((double)(totalCount - failedCount) / totalCount * 100, 2) : 0,
                    activeSessions = TcpProxy?.OpenConnections ?? 0
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetTcpSessionTimeSeriesAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? startStr = ctx.Request.Query.Elements["start"];
                string? endStr = ctx.Request.Query.Elements["end"];

                DateTime end;
                DateTime start;

                if (!String.IsNullOrEmpty(endStr))
                {
                    if (!TryParseUtc(endStr, out end)) { await SendBadRequest(ctx, "Invalid 'end' timestamp").ConfigureAwait(false); return; }
                }
                else
                {
                    end = DateTime.UtcNow;
                }

                if (!String.IsNullOrEmpty(startStr))
                {
                    if (!TryParseUtc(startStr, out start)) { await SendBadRequest(ctx, "Invalid 'start' timestamp").ConfigureAwait(false); return; }
                }
                else
                {
                    start = end.AddHours(-24);
                }

                if (start >= end) { await SendBadRequest(ctx, "'start' must be earlier than 'end'").ConfigureAwait(false); return; }

                string? intervalStr = ctx.Request.Query.Elements["intervalMinutes"];
                int intervalMinutes = 60;
                if (!String.IsNullOrEmpty(intervalStr) && !Int32.TryParse(intervalStr, out intervalMinutes))
                {
                    await SendBadRequest(ctx, "Invalid 'intervalMinutes': '" + intervalStr + "' is not an integer.").ConfigureAwait(false);
                    return;
                }
                if (intervalMinutes < 1) intervalMinutes = 1;

                long bucketCount = TimeSeriesAggregator.CountBuckets(start, end, intervalMinutes);
                if (bucketCount > TimeSeriesAggregator.MaxBuckets)
                {
                    await SendBadRequest(ctx, "The range and 'intervalMinutes' would produce " + bucketCount + " buckets; the maximum is "
                        + TimeSeriesAggregator.MaxBuckets + ". Use a shorter range or a larger interval.").ConfigureAwait(false);
                    return;
                }

                // Rows are streamed one page at a time by close time and aggregated as they arrive, so memory stays
                // bounded by the bucket count rather than the number of sessions in the range.
                TcpSessionTimeSeriesAggregator aggregator = new TcpSessionTimeSeriesAggregator(start, end, intervalMinutes);
                TcpSessionEnumerationQuery rangeQuery = EnumerationPager.CreationOrder<TcpSessionEnumerationQuery>();
                rangeQuery.CreatedAfterUtc = start;
                rangeQuery.CreatedBeforeUtc = end;
                await foreach (TcpSessionRecord row in EnumerationPager.WalkAsync<TcpSessionEnumerationQuery, TcpSessionRecord>(
                    _Client.TcpSessions.EnumerateAsync, rangeQuery, ctx.Token).ConfigureAwait(false))
                {
                    aggregator.Add(row);
                }

                List<TcpSessionTimeSeriesBucket> buckets = aggregator.Build();

                // camelCase, as /history/timeseries.
                await SendOk(ctx, new
                {
                    startUtc = start.ToString("o"),
                    endUtc = end.ToString("o"),
                    intervalMinutes,
                    buckets = buckets.Select(b => new
                    {
                        bucketStartUtc = b.BucketStartUtc.ToString("o"),
                        total = b.Total,
                        success = b.Success,
                        failure = b.Failure,
                        avgDurationMs = b.AvgDurationMs,
                        peakActiveConnections = b.PeakActiveConnections,
                        avgActiveConnections = b.AvgActiveConnections,
                        bytesIn = b.BytesIn,
                        bytesOut = b.BytesOut,
                        avgConnectLatencyMs = b.AvgConnectLatencyMs,
                        clean = b.Clean,
                        dialFailure = b.DialFailure,
                        resetOrTimeout = b.ResetOrTimeout,
                        rejected = b.Rejected,
                        drained = b.Drained
                    }).ToList()
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetActiveTcpSessionsAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<TcpActiveSessionEnumerationQuery, TcpActiveSession>(ctx, EnumerateActiveTcpSessionsAsync).ConfigureAwait(false);
        }

        // Open connections live in memory, so they are filtered, ordered, and paged here with the same semantics as the
        // database-backed collections. A continuation token names a connection GUID.
        private Task<EnumerationResult<TcpActiveSession>> EnumerateActiveTcpSessionsAsync(TcpActiveSessionEnumerationQuery query, CancellationToken token)
        {
            System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
            IEnumerable<TcpActiveSession> rows = TcpProxy?.ActiveSessions() ?? new List<TcpActiveSession>();

            if (!String.IsNullOrWhiteSpace(query.ListenerId))
            {
                string listener = query.ListenerId.Trim();
                rows = rows.Where(r => String.Equals(r.ListenerId, listener, StringComparison.OrdinalIgnoreCase));
            }
            if (query.TcpEndpointIdentifier != null) rows = rows.Where(r => String.Equals(r.TcpEndpointIdentifier, query.TcpEndpointIdentifier, StringComparison.Ordinal));
            if (query.OriginIdentifier != null) rows = rows.Where(r => String.Equals(r.OriginIdentifier, query.OriginIdentifier, StringComparison.Ordinal));
            if (query.ClientIp != null) rows = rows.Where(r => String.Equals(r.ClientAddress, query.ClientIp, StringComparison.Ordinal));
            if (query.CreatedAfterUtc.HasValue)
            {
                DateTime after = query.CreatedAfterUtc.Value.ToUniversalTime();
                rows = rows.Where(r => r.ConnectedUtc >= after);
            }
            if (query.CreatedBeforeUtc.HasValue)
            {
                DateTime before = query.CreatedBeforeUtc.Value.ToUniversalTime();
                rows = rows.Where(r => r.ConnectedUtc < before);
            }
            if (!String.IsNullOrEmpty(query.Search))
            {
                string term = query.Search;
                rows = rows.Where(r => (r.ClientAddress != null && r.ClientAddress.Contains(term, StringComparison.OrdinalIgnoreCase))
                    || (r.SniHostname != null && r.SniHostname.Contains(term, StringComparison.OrdinalIgnoreCase)));
            }

            List<TcpActiveSession> sessions = rows.ToList();
            bool byName = query.Ordering == EnumerationOrderEnum.NameAscending || query.Ordering == EnumerationOrderEnum.NameDescending;
            bool descending = query.Ordering == EnumerationOrderEnum.CreatedDescending || query.Ordering == EnumerationOrderEnum.NameDescending;
            Comparison<TcpActiveSession> compare = (a, b) =>
            {
                int c = byName ? String.CompareOrdinal(a.ClientAddress ?? "", b.ClientAddress ?? "") : a.ConnectedUtc.CompareTo(b.ConnectedUtc);
                if (c == 0) c = a.ConnectionGUID.CompareTo(b.ConnectionGUID);
                return descending ? -c : c;
            };
            sessions.Sort(compare);

            int start = query.Skip;
            int skipReported = query.Skip;
            if (!String.IsNullOrEmpty(query.ContinuationToken))
            {
                string key = ContinuationTokenCodec.Decode(query.ContinuationToken);
                int index = sessions.FindIndex(s => String.Equals(s.ConnectionGUID.ToString(), key, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    throw new EnumerationQueryException("continuationToken", "Invalid 'continuationToken': the connection it refers to has closed; restart the enumeration.");
                start = index + 1;
                skipReported = 0;
            }

            List<TcpActiveSession> page = sessions.Skip(start).Take(query.MaxResults).ToList();
            long remaining = Math.Max(0, sessions.Count - start - page.Count);
            string? next = page.Count > 0 ? ContinuationTokenCodec.Encode(page[page.Count - 1].ConnectionGUID.ToString()) : null;
            EnumerationResult<TcpActiveSession> result = EnumerationResult<TcpActiveSession>.Build(
                query, skipReported, sessions.Count, remaining, page, next);
            result.TotalMs = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 2);
            return Task.FromResult(result);
        }

        #endregion
    }
}
