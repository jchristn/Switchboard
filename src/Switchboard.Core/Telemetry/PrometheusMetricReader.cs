#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Threading;

    using OpenTelemetry.Metrics;

    /// <summary>
    /// The metric reader behind the native Prometheus scrape endpoint (v7.4.0). It is added to the same OpenTelemetry
    /// meter provider (and the same views, so the same histogram buckets) as the OTLP exporter, or to a provider of its
    /// own when OTLP export is off, and collects only when scraped: <see cref="Scrape"/> runs one cumulative collection
    /// and returns it as Prometheus text (<see cref="PrometheusMetricExporter"/>). No new dependency: it uses the
    /// OpenTelemetry SDK's pull-reader support. Scrapes are serialized; thread-safe.
    /// </summary>
    internal sealed class PrometheusMetricReader : BaseExportingMetricReader
    {
        #region Private-Members

        private readonly PrometheusMetricExporter _Exporter;
        private readonly object _ScrapeLock = new object();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="resourceLabels">Labels added to every sample (for example <c>service.name</c>); may be null.</param>
        internal PrometheusMetricReader(IEnumerable<KeyValuePair<string, string>>? resourceLabels)
            : this(new PrometheusMetricExporter(resourceLabels))
        {
        }

        private PrometheusMetricReader(PrometheusMetricExporter exporter)
            : base(exporter)
        {
            _Exporter = exporter;
            TemporalityPreference = MetricReaderTemporalityPreference.Cumulative;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Collect every instrument now and render the result.
        /// </summary>
        /// <param name="timeoutMs">Longest wait for the collection, in milliseconds; <see cref="Timeout.Infinite"/> waits
        /// as long as it takes.</param>
        /// <returns>Prometheus text; empty when nothing has been recorded or the reader is not attached to a provider.</returns>
        internal string Scrape(int timeoutMs = 10000)
        {
            lock (_ScrapeLock)
            {
                // A pull-only exporter's reader collects only through the exporter's Collect delegate.
                Func<int, bool>? collect = _Exporter.Collect;
                if (collect == null || !collect(timeoutMs)) return "";
                return _Exporter.LastText;
            }
        }

        #endregion
    }
}
