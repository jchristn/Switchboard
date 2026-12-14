#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// The native Prometheus scrape endpoint (v7.4.0): <c>GET {Telemetry.Metrics.Prometheus.Path}</c> on the management
    /// listener, at the root rather than under <c>Management.BasePath</c>. Answers the text exposition format 0.0.4.
    /// With <c>RequireAuthentication</c> (the default) it takes any management bearer token, read-only credentials
    /// included, and answers 401 without one. Scrapes are not recorded in management history.
    /// </summary>
    public partial class ManagementService
    {
        #region Public-Members

        /// <summary>
        /// Path the Prometheus scrape endpoint is served at, set by the daemon before <see cref="InitializeRoutes"/> when
        /// it is enabled and valid; null serves nothing (the path is then a 404 like any unknown path).
        /// </summary>
        public string? PrometheusPath { get; set; } = null;

        /// <summary>
        /// Returns the scrape text (see <see cref="TelemetryService.ScrapePrometheus"/>); null text answers 503. Set by
        /// the daemon with <see cref="PrometheusPath"/>.
        /// </summary>
        public Func<string?>? PrometheusScrape { get; set; } = null;

        #endregion

        #region Private-Methods-PrometheusRoutes

        private void InitializePrometheusRoute(Webserver webserver)
        {
            string? path = PrometheusPath;
            if (String.IsNullOrEmpty(path) || PrometheusScrape == null) return;
            webserver.Routes.PreAuthentication.Static.Add(HttpMethod.GET, path, GetPrometheusMetricsAsync);
        }

        private bool IsPrometheusScrape(string? path)
        {
            string? served = PrometheusPath;
            return !String.IsNullOrEmpty(served) && String.Equals(path, served, StringComparison.Ordinal);
        }

        private async Task GetPrometheusMetricsAsync(HttpContextBase ctx)
        {
            try
            {
                bool requireAuthentication = _SwitchboardSettings?.Telemetry.Metrics.Prometheus.RequireAuthentication ?? true;
                if (requireAuthentication && !AuthenticateRequest(ctx)) { await SendUnauthorized(ctx).ConfigureAwait(false); return; }

                string? text = PrometheusScrape?.Invoke();
                if (text == null)
                {
                    await SendError(ctx, 503, ApiErrorEnum.ServiceUnavailable, "Prometheus metrics are not being collected").ConfigureAwait(false);
                    return;
                }

                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = PrometheusTextFormat.ContentType;
                await ctx.Response.Send(text).ConfigureAwait(false);
            }
            catch (Exception ex) { await SendError(ctx, ex).ConfigureAwait(false); }
        }

        #endregion
    }
}
