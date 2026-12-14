#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    using OpenTelemetry;
    using OpenTelemetry.Exporter;
    using OpenTelemetry.Metrics;
    using OpenTelemetry.Resources;
    using OpenTelemetry.Trace;

    using SyslogLogging;

    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using WatsonWebserver.Core.Telemetry;

    /// <summary>
    /// Owns the OpenTelemetry metric and trace providers for the process. Constructed when
    /// <see cref="TelemetrySettings.Enable"/> is true or the Prometheus scrape endpoint
    /// (<see cref="TelemetryMetricsSettings.Prometheus"/>) is enabled; wires the shared
    /// <see cref="SwitchboardTelemetry.Meter"/> and <see cref="SwitchboardTelemetry.ActivitySource"/> to an
    /// OTLP exporter so metrics and traces flow to the configured collector (only while <see cref="TelemetrySettings.Enable"/>
    /// is true), and to the Prometheus pull reader when that is enabled, on one meter provider with the same views.
    /// </summary>
    /// <remarks>
    /// Logs are collected out-of-process by the OpenTelemetry Collector's filelog receiver tailing the
    /// Switchboard log files, so no in-process log provider is created here. Thread safety: this type is
    /// constructed once during daemon startup and disposed once during shutdown.
    /// </remarks>
    public class TelemetryService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// True while metrics are exported over OTLP.
        /// </summary>
        public bool ExportsOtlpMetrics
        {
            get => _OtlpMetrics;
        }

        /// <summary>
        /// True while the Prometheus pull reader collects metrics (<see cref="ScrapePrometheus"/> returns text).
        /// </summary>
        public bool PrometheusEnabled
        {
            get => _Prometheus != null;
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[TelemetryService] ";
        private readonly LoggingModule _Logging;
        private readonly TelemetrySettings _Settings;

        private MeterProvider? _MeterProvider = null;
        private Switchboard.Core.Telemetry.PrometheusMetricReader? _Prometheus = null;
        private bool _OtlpMetrics = false;
        private TracerProvider? _TracerProvider = null;
        private bool _IsDisposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and build the enabled telemetry providers.
        /// </summary>
        /// <param name="settings">Telemetry settings; may not be null.</param>
        /// <param name="rootSettings">Root settings whose origins/endpoints back the observable gauges; may not be null.</param>
        /// <param name="logging">Logging module; may not be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when a required argument is null.</exception>
        public TelemetryService(TelemetrySettings settings, SwitchboardSettings rootSettings, LoggingModule logging)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(rootSettings);
            ArgumentNullException.ThrowIfNull(logging);

            _Settings = settings;
            _Logging = logging;

            SwitchboardTelemetry.SetSettings(rootSettings);

            // Watson measures the HTTP layer itself (http.server.* and watson.* metrics, one server span
            // per request) on its own meter and activity source; subscribe to them alongside Switchboard's
            // so the HTTP and application layers land in the same backends and traces.
            string? watsonMeter = rootSettings.Webserver?.Telemetry?.MeterName;
            if (String.IsNullOrEmpty(watsonMeter)) watsonMeter = WatsonTelemetryNames.MeterName;
            string? watsonSource = rootSettings.Webserver?.Telemetry?.ActivitySourceName;
            if (String.IsNullOrEmpty(watsonSource)) watsonSource = WatsonTelemetryNames.ActivitySourceName;

            string instanceId = Guid.NewGuid().ToString();
            ResourceBuilder resourceBuilder = ResourceBuilder.CreateDefault().AddService(
                serviceName: _Settings.ServiceName,
                serviceVersion: Constants.SoftwareVersion,
                serviceInstanceId: instanceId);

            _OtlpMetrics = _Settings.Enable && _Settings.Metrics.Enable;
            bool prometheus = _Settings.Metrics.Prometheus.Enable;
            if (_OtlpMetrics || prometheus)
            {
                MeterProviderBuilder builder = Sdk.CreateMeterProviderBuilder()
                    .SetResourceBuilder(resourceBuilder)
                    .AddMeter(SwitchboardTelemetry.SourceName)
                    .AddMeter(watsonMeter)
                    .AddView(instrument => BucketView(instrument.Name));

                if (prometheus)
                {
                    // The resource attributes the OpenTelemetry Collector turns into labels
                    // (resource_to_telemetry_conversion), so dashboards filter by service_instance_id either way.
                    _Prometheus = new Switchboard.Core.Telemetry.PrometheusMetricReader(new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("service.name", _Settings.ServiceName),
                        new KeyValuePair<string, string>("service.version", Constants.SoftwareVersion),
                        new KeyValuePair<string, string>("service.instance.id", instanceId)
                    });
                    builder.AddReader(_Prometheus);
                }

                if (_OtlpMetrics)
                {
                    builder.AddOtlpExporter((exporterOptions, readerOptions) =>
                    {
                        ConfigureOtlpExporter(exporterOptions);
                        readerOptions.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = _Settings.Metrics.ExportIntervalMs;
                    });
                }

                _MeterProvider = builder.Build();

                if (_OtlpMetrics) _Logging.Info(_Header + "metrics provider started, exporting via OTLP to " + _Settings.Otlp.Endpoint);
                if (prometheus) _Logging.Info(_Header + "Prometheus metric reader started");
            }

            if (_Settings.Enable && _Settings.Traces.Enable)
            {
                _TracerProvider = Sdk.CreateTracerProviderBuilder()
                    .SetResourceBuilder(resourceBuilder)
                    .AddSource(SwitchboardTelemetry.SourceName)
                    .AddSource(watsonSource)
                    .SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(_Settings.Traces.SamplingRatio)))
                    .AddProcessor(new RedactingActivityProcessor(rootSettings, watsonSource))
                    .AddOtlpExporter(ConfigureOtlpExporter)
                    .Build();

                _Logging.Info(_Header + "tracing provider started, exporting via OTLP to " + _Settings.Otlp.Endpoint);
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Collect every metric now and render it in Prometheus text exposition format 0.0.4.
        /// </summary>
        /// <returns>The text, or null when the Prometheus reader is not enabled or the service is disposed.</returns>
        public string? ScrapePrometheus()
        {
            Switchboard.Core.Telemetry.PrometheusMetricReader? reader = _Prometheus;
            if (reader == null || _IsDisposed) return null;
            return reader.Scrape();
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Private-Methods

        // Seconds-scale buckets for latency histograms, long-lived buckets for tunnel lifetimes, and byte-scale
        // buckets for size histograms; every other instrument keeps the SDK default (null means "no change").
        private static MetricStreamConfiguration? BucketView(string instrumentName)
        {
            if (SwitchboardTelemetry.DurationHistogramNames.Contains(instrumentName))
                return new ExplicitBucketHistogramConfiguration { Boundaries = SwitchboardTelemetry.DurationBucketBoundariesSeconds };

            if (SwitchboardTelemetry.SizeHistogramNames.Contains(instrumentName))
                return new ExplicitBucketHistogramConfiguration { Boundaries = SwitchboardTelemetry.SizeBucketBoundariesBytes };

            if (SwitchboardTelemetry.TunnelDurationHistogramNames.Contains(instrumentName))
                return new ExplicitBucketHistogramConfiguration { Boundaries = SwitchboardTelemetry.TunnelDurationBucketBoundariesSeconds };

            if (SwitchboardTelemetry.ConnectionBytesHistogramNames.Contains(instrumentName))
                return new ExplicitBucketHistogramConfiguration { Boundaries = SwitchboardTelemetry.ConnectionBytesBucketBoundaries };

            return null;
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_IsDisposed)
            {
                if (disposing)
                {
                    _Prometheus = null;
                    _MeterProvider?.Dispose();
                    _MeterProvider = null;

                    _TracerProvider?.Dispose();
                    _TracerProvider = null;

                    SwitchboardTelemetry.ClearSettings();
                }

                _IsDisposed = true;
            }
        }

        private void ConfigureOtlpExporter(OtlpExporterOptions options)
        {
            options.Endpoint = new Uri(_Settings.Otlp.Endpoint);
            options.Protocol = String.Equals(_Settings.Otlp.Protocol, "httpprotobuf", StringComparison.OrdinalIgnoreCase)
                ? OtlpExportProtocol.HttpProtobuf
                : OtlpExportProtocol.Grpc;
            options.TimeoutMilliseconds = _Settings.Otlp.TimeoutMs;
            if (!String.IsNullOrEmpty(_Settings.Otlp.Headers)) options.Headers = _Settings.Otlp.Headers;
        }

        #endregion
    }
}
