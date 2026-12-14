#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Settings that control OpenTelemetry metric collection and export.
    /// Metrics are exported over OTLP to the configured collector, and since v7.4.0 can also be scraped directly in
    /// Prometheus text format from the management listener (<see cref="Prometheus"/>).
    /// </summary>
    public class TelemetryMetricsSettings
    {
        #region Public-Members

        /// <summary>
        /// Enable or disable metric export over OTLP (only while <c>Telemetry.Enable</c> is true). The Prometheus scrape
        /// endpoint (<see cref="Prometheus"/>) does not depend on it.
        /// Default is true.
        /// </summary>
        public bool Enable { get; set; } = true;

        /// <summary>
        /// Interval, in milliseconds, at which collected metrics are exported over OTLP.
        /// Default is 60000 (60 seconds).
        /// Minimum is 1000 (1 second), maximum is 300000 (5 minutes).
        /// </summary>
        public int ExportIntervalMs
        {
            get => _ExportIntervalMs;
            set
            {
                if (value < 1000) value = 1000;
                if (value > 300000) value = 300000;
                _ExportIntervalMs = value;
            }
        }

        /// <summary>
        /// Native Prometheus scrape endpoint on the management listener (v7.4.0). Null sets the defaults (disabled).
        /// </summary>
        public PrometheusSettings Prometheus
        {
            get => _Prometheus;
            set => _Prometheus = value ?? new PrometheusSettings();
        }

        #endregion

        #region Private-Members

        private int _ExportIntervalMs = 60000;
        private PrometheusSettings _Prometheus = new PrometheusSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TelemetryMetricsSettings()
        {
        }

        #endregion
    }
}
