#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Management API: slow requests (ANALYTICS.md, Slow requests; ../../../archive/V7_ANALYTICS_PLAN.md F8). Reads accept read-only
    /// credentials: <c>GET /analytics/slow-requests</c> (query string) and <c>POST /analytics/slow-requests/enumerate</c>
    /// (JSON <see cref="SlowRequestEnumerationQuery"/>), both answering an <see cref="EnumerationResult{T}"/> of
    /// <see cref="SlowRequest"/>.
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members-SlowRequests

        /// <summary>
        /// The analytics read side; null answers the slow request routes with an empty page.
        /// </summary>
        public AnalyticsReader? AnalyticsReader { get; set; } = null;

        #endregion

        #region Private-Methods-SlowRequests

        private void InitializeSlowRequestRoutes(Webserver webserver, string basePath)
        {
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, basePath + "/analytics/slow-requests", GetSlowRequestsAsync);
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.POST, basePath + "/analytics/slow-requests/enumerate", GetSlowRequestsAsync);
        }

        private async Task GetSlowRequestsAsync(HttpContextBase ctx)
        {
            await SendEnumerationAsync<SlowRequestEnumerationQuery, SlowRequest>(ctx, EnumerateSlowRequestsAsync).ConfigureAwait(false);
        }

        private Task<EnumerationResult<SlowRequest>> EnumerateSlowRequestsAsync(SlowRequestEnumerationQuery query, CancellationToken token)
        {
            AnalyticsReader? reader = AnalyticsReader;
            if (reader == null) return Task.FromResult(new EnumerationResult<SlowRequest>());
            return reader.EnumerateSlowRequestsAsync(query, token);
        }

        #endregion
    }
}
