#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Native Prometheus scrape endpoint (v7.4.0): serves the metrics Switchboard records (its own instruments and the
    /// Watson web server's) in the Prometheus text exposition format 0.0.4 on the management listener, with no
    /// OpenTelemetry Collector in between. Independent of OTLP export: it works whether or not <c>Telemetry.Enable</c> and
    /// <c>Telemetry.Metrics.Enable</c> are on. <see cref="Enable"/> and <see cref="Path"/> are read when the daemon
    /// starts (restart required); <see cref="RequireAuthentication"/> is read per scrape. Not thread-safe for writes.
    /// </summary>
    public class PrometheusSettings
    {
        #region Public-Members

        /// <summary>
        /// Default <see cref="Path"/>.
        /// </summary>
        public const string DefaultPath = "/metrics";

        /// <summary>
        /// Longest allowed <see cref="Path"/>, in characters.
        /// </summary>
        public const int MaxPathLength = 256;

        /// <summary>
        /// Serve the scrape endpoint on the management listener. Requires <c>Management.Enable</c>. Restart required.
        /// Default is false.
        /// </summary>
        public bool Enable { get; set; } = false;

        /// <summary>
        /// Path of the scrape endpoint on the management listener, at the root (not under <c>Management.BasePath</c>), so
        /// Prometheus' default <c>metrics_path</c> works. Must start with <c>/</c> and must not be a path the management
        /// listener already serves (anything under <c>/_sb/</c> or <c>Management.BasePath</c>, <c>/openapi.json</c>,
        /// <c>/swagger</c>, or the gateway OpenAPI paths). Surrounding spaces are removed; null or empty is the default.
        /// Restart required. Default is <c>/metrics</c>.
        /// </summary>
        public string Path
        {
            get => _Path;
            set
            {
                string? trimmed = value?.Trim();
                _Path = String.IsNullOrEmpty(trimmed) ? DefaultPath : trimmed;
            }
        }

        /// <summary>
        /// Require a management bearer token (the admin token, a sign-in session, or a user's credential, read-only
        /// credentials included; gateway-only API keys are refused) on every scrape, as for any management read. While
        /// <c>Management.RequireAuthentication</c> is false the management API is open and so is the scrape endpoint.
        /// False serves the metrics to anyone who can reach the management listener. Applies immediately.
        /// Default is true.
        /// </summary>
        public bool RequireAuthentication { get; set; } = true;

        #endregion

        #region Private-Members

        private string _Path = DefaultPath;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults: disabled, <c>/metrics</c>, authentication required.
        /// </summary>
        public PrometheusSettings()
        {
        }

        #endregion
    }
}
