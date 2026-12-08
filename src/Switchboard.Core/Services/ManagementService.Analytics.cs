#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Management API: analytics (v7, F4 and F5; ANALYTICS.md is the contract). Reads accept read-only credentials:
    /// <c>GET /analytics/series</c>, <c>/analytics/breakdown</c>, <c>/analytics/histogram</c>, <c>/analytics/gauges</c>,
    /// <c>/analytics/catalog</c>, <c>/analytics/live</c>, and <c>/analytics/storage</c>.<c>DELETE /analytics?confirm=true</c> needs write access.
    /// An invalid parameter is <c>400</c> naming it.
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members

        /// <summary>
        /// Answers the analytics routes. Null when analytics is not available (a management service hosted without a
        /// daemon); the analytics routes then answer 404.
        /// </summary>
        public AnalyticsQueryService? Analytics { get; set; } = null;

        #endregion

        #region Private-Methods-Analytics

        private void InitializeAnalyticsRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/analytics/series", GetAnalyticsSeriesAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/analytics/breakdown", GetAnalyticsBreakdownAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/analytics/histogram", GetAnalyticsHistogramAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/analytics/gauges", GetAnalyticsGaugesAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/analytics/catalog", GetAnalyticsCatalogAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/analytics/live", GetAnalyticsLiveAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/analytics/storage", GetAnalyticsStorageAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.DELETE, basePath + "/analytics", ResetAnalyticsAsync);
        }

        private Task GetAnalyticsSeriesAsync(HttpContextBase ctx)
        {
            return SendAnalyticsAsync(ctx, AnalyticsViewEnum.Series, async (service, q) => await service.SeriesAsync(q, ctx.Token).ConfigureAwait(false));
        }

        private Task GetAnalyticsBreakdownAsync(HttpContextBase ctx)
        {
            return SendAnalyticsAsync(ctx, AnalyticsViewEnum.Breakdown, async (service, q) => await service.BreakdownAsync(q, ctx.Token).ConfigureAwait(false));
        }

        private Task GetAnalyticsHistogramAsync(HttpContextBase ctx)
        {
            return SendAnalyticsAsync(ctx, AnalyticsViewEnum.Histogram, async (service, q) => await service.HistogramAsync(q, ctx.Token).ConfigureAwait(false));
        }

        private Task GetAnalyticsGaugesAsync(HttpContextBase ctx)
        {
            return SendAnalyticsAsync(ctx, AnalyticsViewEnum.Gauges, async (service, q) => await service.GaugesAsync(q, ctx.Token).ConfigureAwait(false));
        }

        private Task GetAnalyticsCatalogAsync(HttpContextBase ctx)
        {
            return SendAnalyticsAsync(ctx, AnalyticsViewEnum.Catalog, async (service, q) => await service.CatalogAsync(q, ctx.Token).ConfigureAwait(false));
        }

        private async Task GetAnalyticsLiveAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                AnalyticsQueryService? service = Analytics;
                if (service == null) { await SendNotFound(ctx, "Analytics is not available").ConfigureAwait(false); return; }
                await SendOk(ctx, await service.LiveAsync(ctx.Token).ConfigureAwait(false)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task GetAnalyticsStorageAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                AnalyticsStorageService? storage = Analytics?.Storage;
                if (storage == null) { await SendNotFound(ctx, "Storage utilization is not available").ConfigureAwait(false); return; }
                await SendOk(ctx, await storage.GetAsync(ctx.Token).ConfigureAwait(false)).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        private async Task ResetAnalyticsAsync(HttpContextBase ctx)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                if (!HasWriteAccess(ctx)) { await SendForbidden(ctx, "Read-only credentials cannot delete resources").ConfigureAwait(false); return; }
                AnalyticsQueryService? service = Analytics;
                if (service == null) { await SendNotFound(ctx, "Analytics is not available").ConfigureAwait(false); return; }

                string? confirm = ctx.Request.Query.Elements["confirm"];
                if (!String.Equals(confirm, "true", StringComparison.OrdinalIgnoreCase))
                {
                    await SendBadRequest(ctx, "Invalid 'confirm': clearing analytics deletes every instance's rollups; send confirm=true.").ConfigureAwait(false);
                    return;
                }

                AnalyticsResetResponse result = await service.ResetAsync(ctx.Token).ConfigureAwait(false);
                _Logging.Info(_Header + "analytics cleared (" + result.DeletedRows + " rows) through the management API");
                await SendOk(ctx, result).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        // Shared handler for the windowed routes: authenticate (read-only credentials allowed), parse the query string,
        // answer 400 naming the parameter for an invalid one.
        private async Task SendAnalyticsAsync(HttpContextBase ctx, AnalyticsViewEnum view, Func<AnalyticsQueryService, AnalyticsQuery, Task<object>> answer)
        {
            try
            {
                if (!AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }
                AnalyticsQueryService? service = Analytics;
                if (service == null) { await SendNotFound(ctx, "Analytics is not available").ConfigureAwait(false); return; }

                AnalyticsQuery q = AnalyticsQuery.Parse(view, name => ctx.Request.Query.Elements[name]);
                object result = await answer(service, q).ConfigureAwait(false);
                await SendOk(ctx, result).ConfigureAwait(false);
            }
            catch (AnalyticsQueryException aqe) { await SendBadRequest(ctx, aqe.Describe()).ConfigureAwait(false); }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion
    }
}
