#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Pieces of the Prometheus text exposition format 0.0.4 (v7.4.0): metric and label name sanitizing, label value and
    /// HELP escaping, and number formatting. Names follow what the OpenTelemetry Collector's Prometheus exporter produces
    /// with <c>add_metric_suffixes: false</c> (the setting in <c>Docker/telemetry/otel-collector-config.yaml</c>): every
    /// character outside <c>[a-zA-Z0-9_:]</c> becomes <c>_</c> and no <c>_total</c> or unit suffix is added, so the
    /// provisioned Grafana dashboards query the same names from either source. Stateless and thread-safe.
    /// </summary>
    internal static class PrometheusTextFormat
    {
        #region Internal-Members

        /// <summary>
        /// Content type of a scrape response.
        /// </summary>
        internal const string ContentType = "text/plain; version=0.0.4; charset=utf-8";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Turn an instrument name into a Prometheus metric name: characters outside <c>[a-zA-Z0-9_:]</c> become
        /// <c>_</c>, and a name that starts with a digit gets a leading <c>_</c>. Null or empty is <c>_</c>.
        /// </summary>
        /// <param name="name">Instrument name, for example <c>http.server.request.duration</c>.</param>
        /// <returns>The metric name, for example <c>http_server_request_duration</c>.</returns>
        internal static string SanitizeMetricName(string? name)
        {
            return Sanitize(name, allowColon: true);
        }

        /// <summary>
        /// Turn an attribute key into a Prometheus label name: characters outside <c>[a-zA-Z0-9_]</c> become <c>_</c>, and
        /// a name that starts with a digit gets a leading <c>_</c>. Null or empty is <c>_</c>.
        /// </summary>
        /// <param name="name">Attribute key, for example <c>service.instance.id</c>.</param>
        /// <returns>The label name, for example <c>service_instance_id</c>.</returns>
        internal static string SanitizeLabelName(string? name)
        {
            return Sanitize(name, allowColon: false);
        }

        /// <summary>
        /// Escape a label value: backslash, double quote, and line feed become <c>\\</c>, <c>\"</c>, and <c>\n</c>.
        /// </summary>
        /// <param name="value">Value; null is empty.</param>
        /// <returns>The escaped value, without the surrounding quotes.</returns>
        internal static string EscapeLabelValue(string? value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            if (value.IndexOfAny(_LabelSpecials) < 0) return value;
            StringBuilder sb = new StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\n') sb.Append("\\n");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Escape HELP text: backslash and line feed become <c>\\</c> and <c>\n</c> (double quotes stay as they are).
        /// </summary>
        /// <param name="value">Text; null is empty.</param>
        /// <returns>The escaped text.</returns>
        internal static string EscapeHelp(string? value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
        }

        /// <summary>
        /// Format a sample value or bucket bound: <c>+Inf</c>, <c>-Inf</c>, <c>NaN</c>, else the shortest round-trip
        /// form in the invariant culture.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Text.</returns>
        internal static string FormatDouble(double value)
        {
            if (Double.IsPositiveInfinity(value)) return "+Inf";
            if (Double.IsNegativeInfinity(value)) return "-Inf";
            if (Double.IsNaN(value)) return "NaN";
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Format an attribute value as label text: booleans as <c>true</c>/<c>false</c>, numbers in the invariant
        /// culture, null as empty.
        /// </summary>
        /// <param name="value">Attribute value.</param>
        /// <returns>Text, not yet escaped.</returns>
        internal static string FormatLabelValue(object? value)
        {
            switch (value)
            {
                case null: return "";
                case string s: return s;
                case bool b: return b ? "true" : "false";
                case double d: return FormatDouble(d);
                case float f: return FormatDouble(f);
                case IFormattable formattable: return formattable.ToString(null, CultureInfo.InvariantCulture);
                default: return value.ToString() ?? "";
            }
        }

        #endregion

        #region Private-Members

        private static readonly char[] _LabelSpecials = new[] { '\\', '"', '\n' };

        #endregion

        #region Private-Methods

        private static string Sanitize(string? name, bool allowColon)
        {
            if (String.IsNullOrEmpty(name)) return "_";
            StringBuilder sb = new StringBuilder(name.Length + 1);
            if (name[0] >= '0' && name[0] <= '9') sb.Append('_');
            foreach (char c in name)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || (allowColon && c == ':');
                sb.Append(ok ? c : '_');
            }
            return sb.ToString();
        }

        #endregion
    }
}
