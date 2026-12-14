#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    using OpenTelemetry;
    using OpenTelemetry.Metrics;

    /// <summary>
    /// Pull exporter behind <see cref="PrometheusMetricReader"/> (v7.4.0): renders the batch of metrics one collection
    /// hands it as Prometheus text exposition format 0.0.4. Counters are <c>counter</c>, up-down counters and gauges are
    /// <c>gauge</c> (the OpenTelemetry Collector also exports non-monotonic sums as gauges), and histograms are
    /// <c>histogram</c> with cumulative <c>_bucket{le}</c> series ending in <c>+Inf</c>, then <c>_sum</c> and
    /// <c>_count</c>. Every sample carries the resource labels (<c>service_name</c>, <c>service_version</c>,
    /// <c>service_instance_id</c>), as the Collector's <c>resource_to_telemetry_conversion</c> adds them. Instruments
    /// whose names sanitize to the same metric name are written as one family. Exponential histograms are not used by
    /// Switchboard and are skipped. Used only under the reader's lock.
    /// </summary>
    [ExportModes(ExportModes.Pull)]
    internal sealed class PrometheusMetricExporter : BaseExporter<Metric>, IPullMetricExporter
    {
        #region Public-Members

        /// <summary>
        /// Runs one collection; set by the reader (<see cref="BaseExportingMetricReader"/>), which only collects for a
        /// pull-only exporter inside this call.
        /// </summary>
        public Func<int, bool>? Collect { get; set; } = null;

        #endregion

        #region Internal-Members

        /// <summary>
        /// The text of the last export; empty before the first.
        /// </summary>
        internal string LastText
        {
            get => _LastText;
        }

        #endregion

        #region Private-Members

        private readonly List<KeyValuePair<string, string>> _ResourceLabels;
        private string _LastText = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="resourceLabels">Labels added to every sample, by label name (sanitized here); may be null.</param>
        internal PrometheusMetricExporter(IEnumerable<KeyValuePair<string, string>>? resourceLabels)
        {
            _ResourceLabels = new List<KeyValuePair<string, string>>();
            if (resourceLabels == null) return;
            foreach (KeyValuePair<string, string> label in resourceLabels)
                _ResourceLabels.Add(new KeyValuePair<string, string>(PrometheusTextFormat.SanitizeLabelName(label.Key), label.Value ?? ""));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Render the batch into <see cref="LastText"/>.
        /// </summary>
        /// <param name="batch">Metrics of one collection.</param>
        /// <returns>Always <see cref="ExportResult.Success"/>.</returns>
        public override ExportResult Export(in Batch<Metric> batch)
        {
            // Families by metric name, in first-seen order, so instruments that sanitize to one name stay together.
            List<string> order = new List<string>();
            Dictionary<string, Family> families = new Dictionary<string, Family>(StringComparer.Ordinal);
            foreach (Metric metric in batch)
            {
                if (metric.MetricType == MetricType.ExponentialHistogram) continue;
                string name = PrometheusTextFormat.SanitizeMetricName(metric.Name);
                string type = TypeOf(metric.MetricType);
                if (!families.TryGetValue(name, out Family? family))
                {
                    family = new Family(name, type, metric.Description);
                    families[name] = family;
                    order.Add(name);
                }
                else if (!String.Equals(family.Type, type, StringComparison.Ordinal))
                {
                    // Two instruments of different kinds under one name cannot share a family; keep the first.
                    continue;
                }
                WriteSamples(family, metric);
            }

            StringBuilder text = new StringBuilder(4096);
            foreach (string name in order)
            {
                Family family = families[name];
                if (family.Samples.Length == 0) continue;
                text.Append("# HELP ").Append(name).Append(' ').Append(PrometheusTextFormat.EscapeHelp(family.Help)).Append('\n');
                text.Append("# TYPE ").Append(name).Append(' ').Append(family.Type).Append('\n');
                text.Append(family.Samples);
            }
            _LastText = text.ToString();
            return ExportResult.Success;
        }

        #endregion

        #region Private-Methods

        private static string TypeOf(MetricType type)
        {
            switch (type)
            {
                case MetricType.LongSum:
                case MetricType.DoubleSum:
                    return "counter";
                case MetricType.Histogram:
                    return "histogram";
                default:
                    return "gauge";
            }
        }

        private void WriteSamples(Family family, Metric metric)
        {
            StringBuilder sb = family.Samples;
            foreach (ref readonly MetricPoint point in metric.GetMetricPoints())
            {
                string labels = Labels(point.Tags, null);
                switch (metric.MetricType)
                {
                    case MetricType.LongSum:
                    case MetricType.LongSumNonMonotonic:
                        Sample(sb, family.Name, labels, point.GetSumLong().ToString(System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case MetricType.DoubleSum:
                    case MetricType.DoubleSumNonMonotonic:
                        Sample(sb, family.Name, labels, PrometheusTextFormat.FormatDouble(point.GetSumDouble()));
                        break;
                    case MetricType.LongGauge:
                        Sample(sb, family.Name, labels, point.GetGaugeLastValueLong().ToString(System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case MetricType.DoubleGauge:
                        Sample(sb, family.Name, labels, PrometheusTextFormat.FormatDouble(point.GetGaugeLastValueDouble()));
                        break;
                    case MetricType.Histogram:
                        long cumulative = 0;
                        bool sawInfinity = false;
                        foreach (HistogramBucket bucket in point.GetHistogramBuckets())
                        {
                            cumulative += bucket.BucketCount;
                            if (Double.IsPositiveInfinity(bucket.ExplicitBound)) sawInfinity = true;
                            string le = PrometheusTextFormat.FormatDouble(bucket.ExplicitBound);
                            Sample(sb, family.Name + "_bucket", Labels(point.Tags, le), cumulative.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        }
                        long count = point.GetHistogramCount();
                        if (!sawInfinity)
                            Sample(sb, family.Name + "_bucket", Labels(point.Tags, "+Inf"), count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        Sample(sb, family.Name + "_sum", labels, PrometheusTextFormat.FormatDouble(point.GetHistogramSum()));
                        Sample(sb, family.Name + "_count", labels, count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        break;
                }
            }
        }

        private string Labels(ReadOnlyTagCollection tags, string? le)
        {
            StringBuilder sb = new StringBuilder(128);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                string name = PrometheusTextFormat.SanitizeLabelName(tag.Key);
                if (String.Equals(name, "le", StringComparison.Ordinal) || !seen.Add(name)) continue;
                Append(sb, name, PrometheusTextFormat.FormatLabelValue(tag.Value));
            }
            foreach (KeyValuePair<string, string> label in _ResourceLabels)
            {
                if (!seen.Add(label.Key)) continue;
                Append(sb, label.Key, label.Value);
            }
            if (le != null) Append(sb, "le", le);
            return sb.Length == 0 ? "" : "{" + sb.ToString() + "}";
        }

        private static void Append(StringBuilder sb, string name, string value)
        {
            if (sb.Length > 0) sb.Append(',');
            sb.Append(name).Append("=\"").Append(PrometheusTextFormat.EscapeLabelValue(value)).Append('"');
        }

        private static void Sample(StringBuilder sb, string name, string labels, string value)
        {
            sb.Append(name).Append(labels).Append(' ').Append(value).Append('\n');
        }

        #endregion

        #region Private-Classes

        private sealed class Family
        {
            internal string Name { get; }

            internal string Type { get; }

            internal string Help { get; }

            internal StringBuilder Samples { get; } = new StringBuilder();

            internal Family(string name, string type, string? help)
            {
                Name = name;
                Type = type;
                Help = help ?? "";
            }
        }

        #endregion
    }
}
