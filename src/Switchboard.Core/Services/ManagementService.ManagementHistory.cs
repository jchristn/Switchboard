#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.Routing;
    using Switchboard.Core.Client;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Management API history: recording each management request (<see cref="RecordManagementRequestAsync"/>, the
    /// management listener's post-routing hook) and the <c>/management-history</c> routes that read it. Every route is
    /// for administrators only; read-only credentials are refused.
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members

        /// <summary>
        /// Where management requests are recorded. Set by the daemon; null records nothing (the routes still read what
        /// is stored).
        /// </summary>
        public ManagementHistoryCaptureService? ManagementHistoryCapture { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a finished management request in management history. Runs as the management listener's post-routing
        /// hook, after the response has been sent. Skips CORS preflight (OPTIONS) requests, excluded paths, and
        /// everything when <see cref="ManagementHistorySettings.Enable"/> is false. The caller is resolved from the
        /// bearer token and recorded by name; the token itself, other headers, and the response body are never stored.
        /// The body of a POST, PUT, or DELETE request is kept only when
        /// <see cref="ManagementHistorySettings.CaptureWriteRequestBodies"/> is on (never for sign-in, password, and
        /// credential routes), and is masked before it is stored. Never throws.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <returns>Task.</returns>
        public async Task RecordManagementRequestAsync(HttpContextBase ctx)
        {
            ManagementHistoryCaptureService? capture = ManagementHistoryCapture;
            if (capture == null || ctx == null) return;

            try
            {
                ManagementHistorySettings settings = capture.Settings;
                if (ctx.Request.Method == HttpMethod.OPTIONS) return;

                string path = ctx.Request.Url?.RawWithoutQuery ?? "/";
                if (!capture.Accepts(path)) return;

                DateTime start = ctx.Timestamp.Start;
                DateTime received = start.Kind == DateTimeKind.Local ? start.ToUniversalTime() : DateTime.SpecifyKind(start, DateTimeKind.Utc);
                int status = ctx.Response.StatusCode;
                string? template = RouteTemplateOf(ctx);
                ManagementHistoryRecord record = new ManagementHistoryRecord
                {
                    TimestampUtc = received,
                    HttpMethod = ctx.Request.Method.ToString(),
                    RouteTemplate = template ?? ManagementHistoryRecord.UnmatchedRoute,
                    RequestPath = path,
                    StatusCode = status,
                    Success = status < 400,
                    DurationMs = Math.Max(0, Math.Round((DateTime.UtcNow - received).TotalMilliseconds, 2)),
                    ClientIp = ClientIp(ctx)
                };

                byte[]? body = ctx.Request.DataAsBytes;
                record.RequestBodySize = body?.LongLength ?? 0;
                if (settings.CaptureWriteRequestBodies
                    && body != null
                    && body.Length > 0
                    && body.Length <= settings.MaxRequestBodySize
                    && IsBodyCaptureMethod(ctx.Request.Method)
                    && !IsSecretBodyRoute(template))
                {
                    // Masked by the writer before it is stored.
                    record.RequestBody = System.Text.Encoding.UTF8.GetString(body);
                }

                // The response has been sent, so the request token may already be cancelled.
                ManagementPrincipal? principal = await ResolvePrincipalAsync(ctx, CancellationToken.None).ConfigureAwait(false);
                if (principal != null)
                {
                    record.AuthMethod = principal.AuthMethod.ToString();
                    switch (principal.AuthMethod)
                    {
                        case ManagementAuthMethodEnum.AdminToken:
                            record.Principal = ManagementHistoryRecord.AdminTokenPrincipal;
                            break;
                        case ManagementAuthMethodEnum.Session:
                            record.Principal = principal.User?.Username;
                            break;
                        case ManagementAuthMethodEnum.Credential:
                            record.Principal = !String.IsNullOrWhiteSpace(principal.Credential?.Name)
                                ? principal.Credential!.Name
                                : principal.Credential?.GUID.ToString();
                            break;
                    }
                }

                capture.Submit(record);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "could not record a management request in management history: " + ex.Message);
            }
        }

        #endregion

        #region Private-Methods-ManagementHistoryRecord

        private void InitializeManagementHistoryRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/management-history", GetManagementHistoryAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/management-history/enumerate", GetManagementHistoryAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/management-history/stats", GetManagementHistoryStatsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/management-history/timeseries", GetManagementHistoryTimeSeriesAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/management-history/breakdown", GetManagementHistoryBreakdownAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/management-history/cleanup", RunManagementHistoryCleanupAsync);
            webserver.Routes.PreAuthentication.Parameter.Add(HttpMethod.GET, basePath + "/management-history/{id}", GetManagementHistoryByIdAsync);
        }

        private async Task GetManagementHistoryAsync(HttpContextBase ctx)
        {
            try
            {
                if (await RequireAdminAsync(ctx, "read management API history").ConfigureAwait(false) == null) return;
            }
            catch (Exception ex)
            {
                await SendError(ctx, ex).ConfigureAwait(false);
                return;
            }

            await SendEnumerationAsync<ManagementHistoryEnumerationQuery, ManagementHistoryRecord>(ctx, _Client.ManagementHistory.EnumerateAsync).ConfigureAwait(false);
        }

        private async Task GetManagementHistoryByIdAsync(HttpContextBase ctx)
        {
            try
            {
                if (await RequireAdminAsync(ctx, "read management API history").ConfigureAwait(false) == null) return;

                string? idStr = ctx.Request.Url.Parameters["id"];
                ManagementHistoryRecord? record;
                if (Guid.TryParse(idStr, out Guid guid))
                    record = await _Client.ManagementHistory.GetByGuidAsync(guid, ctx.Token).ConfigureAwait(false);
                else if (Int64.TryParse(idStr, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long id))
                    record = await _Client.ManagementHistory.GetByIdAsync(id, ctx.Token).ConfigureAwait(false);
                else
                {
                    await SendBadRequest(ctx, "Invalid ID or GUID").ConfigureAwait(false);
                    return;
                }

                if (record == null) { await SendNotFound(ctx, "Management history record not found").ConfigureAwait(false); return; }

                await SendOk(ctx, record).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetManagementHistoryStatsAsync(HttpContextBase ctx)
        {
            try
            {
                if (await RequireAdminAsync(ctx, "read management API history").ConfigureAwait(false) == null) return;

                ManagementHistoryStats stats = await _Client.ManagementHistory.GetStatsAsync(null, null, ctx.Token).ConfigureAwait(false);
                await SendOk(ctx, new
                {
                    totalRequests = stats.TotalRequests,
                    failedRequests = stats.FailedRequests,
                    successRate = stats.TotalRequests > 0 ? Math.Round((double)(stats.TotalRequests - stats.FailedRequests) / stats.TotalRequests * 100, 2) : 0
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetManagementHistoryTimeSeriesAsync(HttpContextBase ctx)
        {
            try
            {
                if (await RequireAdminAsync(ctx, "read management API history").ConfigureAwait(false) == null) return;

                await SendTimeSeriesAsync(ctx, "distinctPrincipals", async (aggregator, token) =>
                {
                    ManagementHistoryEnumerationQuery rangeQuery = EnumerationPager.CreationOrder<ManagementHistoryEnumerationQuery>();
                    rangeQuery.CreatedAfterUtc = aggregator.StartUtc;
                    rangeQuery.CreatedBeforeUtc = aggregator.EndUtc;
                    await foreach (ManagementHistoryRecord row in EnumerationPager.WalkAsync<ManagementHistoryEnumerationQuery, ManagementHistoryRecord>(
                        _Client.ManagementHistory.EnumerateAsync, rangeQuery, token).ConfigureAwait(false))
                    {
                        aggregator.Add(row);
                    }

                    ManagementHistoryStats window = await _Client.ManagementHistory.GetStatsAsync(aggregator.StartUtc, aggregator.EndUtc, token).ConfigureAwait(false);
                    return window.DistinctPrincipals;
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // Management API usage (AN-52): calls in a window grouped by route group, route, or principal, streamed from
        // the table one page at a time like the time series.
        private async Task GetManagementHistoryBreakdownAsync(HttpContextBase ctx)
        {
            try
            {
                if (await RequireAdminAsync(ctx, "read management API history").ConfigureAwait(false) == null) return;

                string? groupByStr = ctx.Request.Query.Elements["groupBy"];
                string groupBy = ManagementHistoryBreakdownAggregator.GroupByRouteGroup;
                if (!String.IsNullOrEmpty(groupByStr))
                {
                    string? found = ManagementHistoryBreakdownAggregator.FindGroupBy(groupByStr);
                    if (found == null)
                    {
                        await SendBadRequest(ctx, "Invalid 'groupBy': '" + groupByStr + "'. Use one of "
                            + String.Join(", ", ManagementHistoryBreakdownAggregator.GroupByValues) + ".").ConfigureAwait(false);
                        return;
                    }
                    groupBy = found;
                }

                string? topStr = ctx.Request.Query.Elements["top"];
                int top = ManagementHistoryBreakdownAggregator.DefaultTop;
                if (!String.IsNullOrEmpty(topStr)
                    && (!Int32.TryParse(topStr, out top) || top < ManagementHistoryBreakdownAggregator.MinTop || top > ManagementHistoryBreakdownAggregator.MaxTop))
                {
                    await SendBadRequest(ctx, "Invalid 'top': '" + topStr + "'. Use an integer from "
                        + ManagementHistoryBreakdownAggregator.MinTop + " to " + ManagementHistoryBreakdownAggregator.MaxTop + ".").ConfigureAwait(false);
                    return;
                }

                string? startStr = ctx.Request.Query.Elements["start"];
                string? endStr = ctx.Request.Query.Elements["end"];
                DateTime end = DateTime.UtcNow;
                if (!String.IsNullOrEmpty(endStr) && !TryParseUtc(endStr, out end)) { await SendBadRequest(ctx, "Invalid 'end' timestamp").ConfigureAwait(false); return; }
                DateTime start = end.AddHours(-24);
                if (!String.IsNullOrEmpty(startStr) && !TryParseUtc(startStr, out start)) { await SendBadRequest(ctx, "Invalid 'start' timestamp").ConfigureAwait(false); return; }
                if (start >= end) { await SendBadRequest(ctx, "'start' must be earlier than 'end'").ConfigureAwait(false); return; }

                ManagementHistoryBreakdownAggregator aggregator = new ManagementHistoryBreakdownAggregator(groupBy, _AuthBasePath);
                ManagementHistoryEnumerationQuery rangeQuery = EnumerationPager.CreationOrder<ManagementHistoryEnumerationQuery>();
                rangeQuery.CreatedAfterUtc = start;
                rangeQuery.CreatedBeforeUtc = end;
                await foreach (ManagementHistoryRecord row in EnumerationPager.WalkAsync<ManagementHistoryEnumerationQuery, ManagementHistoryRecord>(
                    _Client.ManagementHistory.EnumerateAsync, rangeQuery, ctx.Token).ConfigureAwait(false))
                {
                    aggregator.Add(row);
                }

                ManagementHistoryStats window = await _Client.ManagementHistory.GetStatsAsync(start, end, ctx.Token).ConfigureAwait(false);
                await SendOk(ctx, new
                {
                    startUtc = start.ToString("o"),
                    endUtc = end.ToString("o"),
                    groupBy = aggregator.GroupBy,
                    totalRequests = aggregator.Total,
                    failedRequests = aggregator.Failure,
                    distinctPrincipals = window.DistinctPrincipals,
                    rows = aggregator.Build(top).Select(r => new
                    {
                        key = r.Key,
                        total = r.Total,
                        success = r.Success,
                        failure = r.Failure,
                        avgDurationMs = r.AvgDurationMs,
                        lastUtc = r.LastUtc?.ToString("o")
                    }).ToList()
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task RunManagementHistoryCleanupAsync(HttpContextBase ctx)
        {
            try
            {
                if (await RequireAdminAsync(ctx, "delete management API history").ConfigureAwait(false) == null) return;

                int days = Int32.TryParse(ctx.Request.Query.Elements["days"], out int daysVal) ? daysVal : 0;

                int deleted = 0;
                if (days > 0)
                {
                    DateTime cutoff = DateTime.UtcNow.AddDays(-days);
                    deleted = await _Client.ManagementHistory.DeleteOlderThanAsync(cutoff, ctx.Token).ConfigureAwait(false);
                }

                await SendOk(ctx, new { deletedRecords = deleted }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // Watson stores static routes with a trailing slash; the template is reported as registered.
        private static string? RouteTemplateOf(HttpContextBase ctx)
        {
            object? route = ctx.Route;
            string? path = null;
            if (route is StaticRoute staticRoute) path = staticRoute.Path;
            else if (route is ParameterRoute parameterRoute) path = parameterRoute.Path;
            else if (route is ContentRoute contentRoute) path = contentRoute.Path;
            if (String.IsNullOrEmpty(path)) return null;
            return path.Length > 1 ? path.TrimEnd('/') : path;
        }

        private static bool IsBodyCaptureMethod(HttpMethod method)
        {
            return method == HttpMethod.POST || method == HttpMethod.PUT || method == HttpMethod.DELETE;
        }

        // Routes whose bodies are never stored, whatever the masking would leave: sign-in, password changes, and
        // credentials.
        private bool IsSecretBodyRoute(string? template)
        {
            if (template == null) return false;
            string relative = template.StartsWith(_AuthBasePath, StringComparison.OrdinalIgnoreCase)
                ? template.Substring(_AuthBasePath.Length)
                : template;
            return relative.Equals("/login", StringComparison.OrdinalIgnoreCase)
                || relative.Equals("/me/password", StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith("/users/{guid}/password", StringComparison.OrdinalIgnoreCase)
                || relative.Equals("/credentials", StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith("/credentials/", StringComparison.OrdinalIgnoreCase);
        }

        #endregion
    }
}
