namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Settings;

    /// <summary>
    /// OpenAPI description of the native Prometheus scrape endpoint (v7.4.0).
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-Prometheus

        // Listed at its default path (Telemetry.Metrics.Prometheus.Path), at the root of the management listener rather
        // than under the base path, whether or not it is enabled: the document is generated once and describes the API
        // surface, like the root /openapi.json and /swagger paths.
        private void AddPrometheusPaths(Dictionary<string, object> paths)
        {
            paths[PrometheusSettings.DefaultPath] = new Dictionary<string, object>
            {
                ["get"] = new Dictionary<string, object>
                {
                    ["tags"] = new List<string> { "Metrics" },
                    ["summary"] = "Prometheus metrics",
                    ["description"] = "Every metric Switchboard records (its own instruments and the Watson web server's), collected now and "
                        + "rendered in the Prometheus text exposition format 0.0.4, under the same names the OpenTelemetry Collector's Prometheus "
                        + "exporter produces in the Docker telemetry stack. Served only when Telemetry.Metrics.Prometheus.Enable was true at start, "
                        + "at Telemetry.Metrics.Prometheus.Path (default /metrics); otherwise 404. With Telemetry.Metrics.Prometheus.RequireAuthentication "
                        + "(the default) any management bearer token is accepted, read-only credentials included. Scrapes are not recorded in management history.",
                    ["security"] = new List<object> { new Dictionary<string, object> { ["bearerAuth"] = new List<string>() } },
                    ["responses"] = new Dictionary<string, object>
                    {
                        ["200"] = new Dictionary<string, object>
                        {
                            ["description"] = "Metrics in Prometheus text format (Content-Type text/plain; version=0.0.4; charset=utf-8).",
                            ["content"] = new Dictionary<string, object>
                            {
                                ["text/plain"] = new Dictionary<string, object>
                                {
                                    ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
                                }
                            }
                        },
                        ["401"] = new Dictionary<string, object> { ["description"] = "Unauthorized (RequireAuthentication is on and no valid management bearer token was sent)" },
                        ["404"] = new Dictionary<string, object> { ["description"] = "Not found (the endpoint is disabled or served at another path)" },
                        ["503"] = new Dictionary<string, object> { ["description"] = "Metrics are not being collected" }
                    }
                }
            };
        }

        #endregion
    }
}
