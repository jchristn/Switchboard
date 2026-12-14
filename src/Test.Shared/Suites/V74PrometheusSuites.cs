#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using OpenTelemetry;
    using OpenTelemetry.Metrics;
    using Switchboard.Core;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0: the native Prometheus scrape endpoint (<c>Telemetry.Metrics.Prometheus</c>). The unit suite covers the text
    /// exposition format (names, escaping, counters, gauges, up-down counters, histograms), the settings, and the
    /// validator; the integration suite scrapes a running daemon's management listener after traffic, with and without
    /// authentication, disabled, on a custom path, and checks the settings update rules.
    /// </summary>
    public static class V74PrometheusSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V74Unit_Prometheus";
        private const string IntSuiteId = "V74Int_Prometheus";
        private const string AdminToken = "sbadmin";
        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            return new TestSuiteDescriptor(s, "7.4.0 Prometheus scrape endpoint (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "Off by default, path /metrics, authentication required; null and blank paths are the default", () =>
                {
                    TelemetrySettings telemetry = new TelemetrySettings();
                    PrometheusSettings p = telemetry.Metrics.Prometheus;
                    Check.False(p.Enable, "disabled");
                    Check.Equal("/metrics", p.Path, "path");
                    Check.True(p.RequireAuthentication, "authentication required");
                    p.Path = "  /prom  ";
                    Check.Equal("/prom", p.Path, "trimmed");
                    p.Path = null!;
                    Check.Equal("/metrics", p.Path, "null is the default");
                    p.Path = "   ";
                    Check.Equal("/metrics", p.Path, "blank is the default");
                    telemetry.Metrics.Prometheus = null!;
                    Check.True(telemetry.Metrics.Prometheus != null, "null section is the defaults");
                    SwitchboardSettings parsed = System.Text.Json.JsonSerializer.Deserialize<SwitchboardSettings>("{\"Telemetry\":{\"Metrics\":{\"Prometheus\":{\"Enable\":true,\"Path\":\"/m\",\"RequireAuthentication\":false}}}}")!;
                    Check.True(parsed.Telemetry.Metrics.Prometheus.Enable, "JSON Enable");
                    Check.Equal("/m", parsed.Telemetry.Metrics.Prometheus.Path, "JSON Path");
                    Check.False(parsed.Telemetry.Metrics.Prometheus.RequireAuthentication, "JSON RequireAuthentication");
                }),

                PolicyTestKit.Case(s, "Names", "Instrument and attribute names sanitize the way the Collector's Prometheus exporter does, with no suffixes added", () =>
                {
                    Check.Equal("switchboard_requests_total", PrometheusTextFormat.SanitizeMetricName("switchboard_requests_total"), "already valid");
                    Check.Equal("http_server_request_duration", PrometheusTextFormat.SanitizeMetricName("http.server.request.duration"), "dots");
                    Check.Equal("watson_server_connections_total", PrometheusTextFormat.SanitizeMetricName("watson.server.connections.total"), "Watson counter");
                    Check.Equal("a:b_c_d", PrometheusTextFormat.SanitizeMetricName("a:b-c d"), "colon kept in metric names");
                    Check.Equal("_9lives", PrometheusTextFormat.SanitizeMetricName("9lives"), "leading digit");
                    Check.Equal("_", PrometheusTextFormat.SanitizeMetricName(""), "empty");
                    Check.Equal("service_instance_id", PrometheusTextFormat.SanitizeLabelName("service.instance.id"), "label dots");
                    Check.Equal("a_b", PrometheusTextFormat.SanitizeLabelName("a:b"), "colon not kept in label names");
                    Check.Equal("_1x", PrometheusTextFormat.SanitizeLabelName("1x"), "label leading digit");
                }),

                PolicyTestKit.Case(s, "Escaping", "Label values escape backslash, quote, and line feed; HELP escapes backslash and line feed only", () =>
                {
                    Check.Equal("plain", PrometheusTextFormat.EscapeLabelValue("plain"), "plain");
                    Check.Equal("a\\\\b\\\"c\\nd", PrometheusTextFormat.EscapeLabelValue("a\\b\"c\nd"), "label specials");
                    Check.Equal("", PrometheusTextFormat.EscapeLabelValue(null), "null");
                    Check.Equal("say \"hi\"\\nback\\\\slash", PrometheusTextFormat.EscapeHelp("say \"hi\"\nback\\slash"), "help");
                }),

                PolicyTestKit.Case(s, "Numbers", "Values and bounds: +Inf, -Inf, NaN, shortest round trip in the invariant culture", () =>
                {
                    Check.Equal("+Inf", PrometheusTextFormat.FormatDouble(double.PositiveInfinity), "+Inf");
                    Check.Equal("-Inf", PrometheusTextFormat.FormatDouble(double.NegativeInfinity), "-Inf");
                    Check.Equal("NaN", PrometheusTextFormat.FormatDouble(double.NaN), "NaN");
                    Check.Equal("0.005", PrometheusTextFormat.FormatDouble(0.005), "small");
                    Check.Equal("1", PrometheusTextFormat.FormatDouble(1.0), "whole");
                    Check.Equal("2.5", PrometheusTextFormat.FormatDouble(2.5), "fraction");
                    Check.Equal("true", PrometheusTextFormat.FormatLabelValue(true), "bool label");
                    Check.Equal("42", PrometheusTextFormat.FormatLabelValue(42), "int label");
                    Check.Equal("", PrometheusTextFormat.FormatLabelValue(null), "null label");
                }),

                PolicyTestKit.Case(s, "CounterAndGauge", "A counter is TYPE counter under its own name with every label set, an up-down counter and a gauge are TYPE gauge; resource labels on every sample", () =>
                {
                    string text = ScrapeTestMeter(meter =>
                    {
                        Counter<long> c = meter.CreateCounter<long>("v74.requests_total", null, "Requests \"served\"\nby route.");
                        c.Add(2, new KeyValuePair<string, object?>("route", "a\"b"));
                        c.Add(3, new KeyValuePair<string, object?>("route", "c\\d"));
                        UpDownCounter<long> u = meter.CreateUpDownCounter<long>("v74.active");
                        u.Add(5);
                        u.Add(-2);
                        meter.CreateObservableGauge<double>("v74.ratio", () => 0.25);
                    });
                    Check.Contains(text, "# HELP v74_requests_total Requests \"served\"\\nby route.\n", "help escaped");
                    Check.Contains(text, "# TYPE v74_requests_total counter\n", "counter type");
                    Check.Contains(text, "v74_requests_total{route=\"a\\\"b\",service_name=\"svc\",service_instance_id=\"inst-1\"} 2\n", "first series");
                    Check.Contains(text, "v74_requests_total{route=\"c\\\\d\",service_name=\"svc\",service_instance_id=\"inst-1\"} 3\n", "second series");
                    Check.Contains(text, "# TYPE v74_active gauge\n", "up-down counter is a gauge");
                    Check.Contains(text, "v74_active{service_name=\"svc\",service_instance_id=\"inst-1\"} 3\n", "up-down value");
                    Check.Contains(text, "# TYPE v74_ratio gauge\n", "gauge type");
                    Check.Contains(text, "v74_ratio{service_name=\"svc\",service_instance_id=\"inst-1\"} 0.25\n", "gauge value");
                    Check.Equal(1, Count(text, "# TYPE v74_requests_total "), "one TYPE line per family");
                }),

                PolicyTestKit.Case(s, "Histogram", "A histogram has cumulative _bucket{le} series ending in +Inf, then _sum and _count; le comes last among the labels", () =>
                {
                    string text = ScrapeTestMeter(meter =>
                    {
                        Histogram<double> h = meter.CreateHistogram<double>("v74.duration_seconds", "s", "Duration.");
                        h.Record(0.5, new KeyValuePair<string, object?>("op", "x"));
                        h.Record(2.0, new KeyValuePair<string, object?>("op", "x"));
                        h.Record(9.0, new KeyValuePair<string, object?>("op", "x"));
                    }, new[] { 1.0, 5.0 });
                    string labels = "op=\"x\",service_name=\"svc\",service_instance_id=\"inst-1\"";
                    Check.Contains(text, "# TYPE v74_duration_seconds histogram\n", "type");
                    Check.Contains(text, "v74_duration_seconds_bucket{" + labels + ",le=\"1\"} 1\n", "le 1");
                    Check.Contains(text, "v74_duration_seconds_bucket{" + labels + ",le=\"5\"} 2\n", "le 5 cumulative");
                    Check.Contains(text, "v74_duration_seconds_bucket{" + labels + ",le=\"+Inf\"} 3\n", "+Inf is the count");
                    Check.Contains(text, "v74_duration_seconds_sum{" + labels + "} 11.5\n", "sum");
                    Check.Contains(text, "v74_duration_seconds_count{" + labels + "} 3\n", "count");
                    Check.False(text.Contains("v74_duration_seconds_seconds"), "no unit suffix added");
                    int le1 = text.IndexOf("le=\"1\"", StringComparison.Ordinal);
                    int inf = text.IndexOf("le=\"+Inf\"", StringComparison.Ordinal);
                    int sum = text.IndexOf("v74_duration_seconds_sum", StringComparison.Ordinal);
                    Check.True(le1 < inf && inf < sum, "buckets in order, then sum");
                }),

                PolicyTestKit.Case(s, "MergedFamilies", "Two instruments that sanitize to one name are one family with one HELP and TYPE", () =>
                {
                    string text = ScrapeTestMeter(meter =>
                    {
                        meter.CreateCounter<long>("v74.dup").Add(1, new KeyValuePair<string, object?>("k", "a"));
                        meter.CreateCounter<long>("v74_dup").Add(2, new KeyValuePair<string, object?>("k", "b"));
                    });
                    Check.Equal(1, Count(text, "# TYPE v74_dup counter"), "one TYPE line");
                    Check.Equal(1, Count(text, "# HELP v74_dup "), "one HELP line");
                    Check.Contains(text, "v74_dup{k=\"a\"", "first instrument");
                    Check.Contains(text, "v74_dup{k=\"b\"", "second instrument");
                }),

                PolicyTestKit.Case(s, "ServiceWithoutOtlp", "Telemetry.Enable false with Prometheus on: the service collects for the reader only; Switchboard's instruments render under the dashboard names", () =>
                {
                    TelemetrySettings telemetry = new TelemetrySettings { Enable = false };
                    telemetry.Metrics.Prometheus.Enable = true;
                    SwitchboardSettings root = new SwitchboardSettings();
                    SyslogLogging.LoggingModule logging = new SyslogLogging.LoggingModule();
                    logging.Settings.EnableConsole = false;
                    using (TelemetryService svc = new TelemetryService(telemetry, root, logging))
                    {
                        Check.True(svc.PrometheusEnabled, "reader on");
                        Check.False(svc.ExportsOtlpMetrics, "no OTLP export");
                        SwitchboardTelemetry.RecordRequest("v74-endpoint", "GET", 200);
                        string? text = svc.ScrapePrometheus();
                        Check.True(text != null, "text");
                        Check.Contains(text!, "# TYPE switchboard_requests_total counter", "request counter under its dashboard name");
                        Check.Contains(text!, "endpoint=\"v74-endpoint\"", "endpoint label");
                        Check.Contains(text!, "switchboard_build_info{", "build info gauge");
                        Check.Contains(text!, "service_name=\"switchboard\"", "service_name label");
                        Check.Contains(text!, "service_instance_id=\"", "service_instance_id label");
                    }

                    TelemetrySettings off = new TelemetrySettings { Enable = true };
                    off.Otlp.Endpoint = "http://127.0.0.1:1";
                    using (TelemetryService svc = new TelemetryService(off, root, logging))
                    {
                        Check.False(svc.PrometheusEnabled, "reader off by default");
                        Check.True(svc.ExportsOtlpMetrics, "OTLP export as before");
                        Check.True(svc.ScrapePrometheus() == null, "nothing to scrape");
                    }
                }),

                PolicyTestKit.Case(s, "Validator", "Path rules and the management-disabled warning; nothing is checked while disabled", () =>
                {
                    ManagementSettings management = new ManagementSettings();
                    OpenApiDocumentSettings openApi = new OpenApiDocumentSettings { Enable = true, DocumentPath = "/gateway.json", SwaggerUiPath = "/docs" };
                    Check.Equal(0, Issues("/_sb/x", false, management, openApi).Count, "disabled: nothing");
                    Check.Equal(0, Issues("/metrics", true, management, openApi).Count, "default is valid");
                    Check.Equal(0, Issues("/ops/prometheus", true, management, openApi).Count, "custom path valid");
                    foreach (string bad in new[] { "metrics", "/met rics", "/m?x=1", "/m#a", "/{x}", "/m*", "/" + new string('a', 300) })
                        Check.Equal(PrometheusSettingsValidator.CodePathInvalid, Issues(bad, true, management, openApi).Single().Code, "invalid: " + bad.Substring(0, Math.Min(12, bad.Length)));
                    foreach (string conflict in new[] { "/_sb/health", "/_sb", "/_sb/v1.0/metrics", "/openapi.json", "/swagger", "/swagger/index.html", "/gateway.json", "/docs", "/docs/x" })
                        Check.Equal(PrometheusSettingsValidator.CodePathConflict, Issues(conflict, true, management, openApi).Single().Code, "conflict: " + conflict);
                    ManagementSettings custom = new ManagementSettings { BasePath = "/admin/" };
                    Check.Equal(PrometheusSettingsValidator.CodePathConflict, Issues("/admin/metrics", true, custom, null).Single().Code, "under a custom base path");
                    Check.Equal(0, Issues("/administrator", true, custom, null).Count, "a prefix that is not a segment is fine");
                    ManagementSettings disabled = new ManagementSettings { Enable = false };
                    ListenerValidationIssue warning = Issues("/metrics", true, disabled, null).Single();
                    Check.Equal(PrometheusSettingsValidator.CodeManagementDisabled, warning.Code, "management disabled");
                    Check.True(warning.IsWarning, "a warning");
                    Check.Equal(PrometheusSettingsValidator.EnableField, warning.Field, "field");
                    Check.Equal(PrometheusSettingsValidator.PathField, Issues("/openapi.json", true, management, null).Single().Field, "path field");
                }),
            });
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            return new TestSuiteDescriptor(s, "7.4.0 Prometheus scrape endpoint (integration, " + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                Case(s, "ScrapeAfterTraffic", "With OTLP telemetry off: 401 without a token, 200 with one; the text has the request, Watson, and gauge metrics with their labels", st =>
                {
                    st.Telemetry.Enable = false;
                    st.Telemetry.Metrics.Prometheus.Enable = true;
                }, async h =>
                {
                    for (int i = 0; i < 3; i++)
                    {
                        using (HttpResponseMessage r = await _Http.GetAsync(h.Url("/api/users")).ConfigureAwait(false))
                            Check.Equal(200, (int)r.StatusCode, "gateway request");
                    }

                    using (HttpResponseMessage anonymous = await _Http.GetAsync(h.ManagementUrl("/metrics")).ConfigureAwait(false))
                        Check.Equal(401, (int)anonymous.StatusCode, "no token");
                    using (HttpResponseMessage wrong = await SendAsync(h.ManagementUrl("/metrics"), "not-a-token").ConfigureAwait(false))
                        Check.Equal(401, (int)wrong.StatusCode, "wrong token");

                    using (HttpResponseMessage ok = await SendAsync(h.ManagementUrl("/metrics"), AdminToken).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)ok.StatusCode, "admin token");
                        Check.Equal("text/plain", ok.Content.Headers.ContentType?.MediaType, "media type");
                        Check.Contains(ok.Content.Headers.ContentType?.ToString() ?? "", "version=0.0.4", "format version");
                        string text = await ok.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Check.Contains(text, "# TYPE switchboard_requests_total counter", "request counter");
                        Check.True(text.Split('\n').Any(l => l.StartsWith("switchboard_requests_total{", StringComparison.Ordinal) && l.Contains("endpoint=\"test-endpoint\"")), "endpoint series");
                        Check.Contains(text, "# TYPE switchboard_request_duration_seconds histogram", "duration histogram");
                        Check.Contains(text, "switchboard_request_duration_seconds_bucket{", "buckets");
                        Check.Contains(text, "le=\"0.001\"", "seconds-scale buckets from the shared views");
                        Check.Contains(text, "le=\"+Inf\"", "+Inf bucket");
                        Check.Contains(text, "switchboard_origin_up{", "origin gauge");
                        Check.Contains(text, "# TYPE http_server_request_duration histogram", "Watson histogram, same name as through the Collector");
                        Check.Contains(text, "service_instance_id=\"", "instance label for the dashboards");
                    }

                    string? inProcess = h.Daemon!.GetPrometheusMetrics();
                    Check.True(inProcess != null && inProcess.Contains("switchboard_requests_total"), "GetPrometheusMetrics returns the same text");
                }),

                Case(s, "NoAuthentication", "RequireAuthentication false: anyone reaching the management listener can scrape", st =>
                {
                    st.Telemetry.Metrics.Prometheus.Enable = true;
                    st.Telemetry.Metrics.Prometheus.RequireAuthentication = false;
                }, async h =>
                {
                    using (HttpResponseMessage r = await _Http.GetAsync(h.ManagementUrl("/metrics")).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)r.StatusCode, "open scrape");
                        string text = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Check.Contains(text, "switchboard_build_info", "metrics");
                    }
                }),

                Case(s, "Disabled", "Off (the default): the path is 404 and GetPrometheusMetrics is null", null, async h =>
                {
                    using (HttpResponseMessage r = await SendAsync(h.ManagementUrl("/metrics"), AdminToken).ConfigureAwait(false))
                        Check.Equal(404, (int)r.StatusCode, "not served");
                    Check.True(h.Daemon!.GetPrometheusMetrics() == null, "nothing in process");
                }),

                Case(s, "CustomPath", "A custom path is served and /metrics is not; scrapes stay out of management history", st =>
                {
                    st.Telemetry.Metrics.Prometheus.Enable = true;
                    st.Telemetry.Metrics.Prometheus.Path = "/ops/prom";
                }, async h =>
                {
                    using (HttpResponseMessage r = await SendAsync(h.ManagementUrl("/ops/prom"), AdminToken).ConfigureAwait(false))
                        Check.Equal(200, (int)r.StatusCode, "custom path");
                    using (HttpResponseMessage r = await SendAsync(h.ManagementUrl("/metrics"), AdminToken).ConfigureAwait(false))
                        Check.Equal(404, (int)r.StatusCode, "default path not served");
                    await Task.Delay(500).ConfigureAwait(false);
                    using (HttpResponseMessage r = await SendAsync(h.ManagementUrl("/_sb/v1.0/management-history?pageSize=100"), AdminToken).ConfigureAwait(false))
                    {
                        string body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Check.Equal(200, (int)r.StatusCode, "history readable");
                        Check.False(body.Contains("/ops/prom"), "scrape not recorded");
                    }
                }),

                Case(s, "InvalidPathNotServed", "A conflicting path at startup is logged and not served; the management API still runs", st =>
                {
                    st.Telemetry.Metrics.Prometheus.Enable = true;
                    st.Telemetry.Metrics.Prometheus.Path = "/openapi.json";
                }, async h =>
                {
                    Check.True(h.Daemon!.GetPrometheusMetrics() != null, "the reader still collects");
                    using (HttpResponseMessage r = await SendAsync(h.ManagementUrl("/openapi.json"), AdminToken).ConfigureAwait(false))
                    {
                        string body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Check.Equal(200, (int)r.StatusCode, "OpenAPI still served");
                        Check.False(body.Contains("# TYPE"), "not the metrics");
                    }
                }),

                Case(s, "SettingsUpdate", "PUT /settings refuses a conflicting path (400 PrometheusPathConflict at its field), accepts a valid change, and reports the new fields as restart-required or runtime-editable", st =>
                {
                    st.Telemetry.Metrics.Prometheus.Enable = true;
                }, async h =>
                {
                    JsonObject settings;
                    using (HttpResponseMessage r = await SendAsync(h.ManagementUrl("/_sb/v1.0/settings"), AdminToken).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)r.StatusCode, "GET /settings");
                        settings = (JsonObject)JsonNode.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false))!;
                    }
                    JsonObject prometheus = (JsonObject)settings["Telemetry"]!["Metrics"]!["Prometheus"]!;
                    Check.Equal("/metrics", prometheus["Path"]!.GetValue<string>(), "path in GET /settings");
                    string restart = settings["restartRequiredSettings"]!.ToJsonString();
                    Check.Contains(restart, "Telemetry.Metrics.Prometheus.Enable", "Enable restart required");
                    Check.Contains(restart, "Telemetry.Metrics.Prometheus.Path", "Path restart required");
                    Check.Contains(settings["runtimeEditableSettings"]!.ToJsonString(), "Telemetry.Metrics.Prometheus.RequireAuthentication", "RequireAuthentication applies immediately");

                    prometheus["Path"] = "/_sb/metrics";
                    using (HttpResponseMessage r = await PutAsync(h.ManagementUrl("/_sb/v1.0/settings"), settings.ToJsonString()).ConfigureAwait(false))
                    {
                        string body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Check.Equal(400, (int)r.StatusCode, "conflict refused");
                        Check.Contains(body, PrometheusSettingsValidator.CodePathConflict, "code");
                        Check.Contains(body, PrometheusSettingsValidator.PathField, "field");
                    }

                    prometheus["Path"] = "/metrics";
                    prometheus["RequireAuthentication"] = false;
                    using (HttpResponseMessage r = await PutAsync(h.ManagementUrl("/_sb/v1.0/settings"), settings.ToJsonString()).ConfigureAwait(false))
                        Check.Equal(200, (int)r.StatusCode, "valid update");
                    using (HttpResponseMessage r = await _Http.GetAsync(h.ManagementUrl("/metrics")).ConfigureAwait(false))
                        Check.Equal(200, (int)r.StatusCode, "RequireAuthentication off at once");
                }),
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string suiteId, string caseId, string name, Action<SwitchboardSettings>? configure, Func<ProxyHarness, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, async ct =>
            {
                ProxyHarness h = new ProxyHarness(V6IntKit.Names(1), enableManagement: true, configure: configure);
                try
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    await body(h).ConfigureAwait(false);
                }
                finally
                {
                    h.Dispose();
                }
            });
        }

        private static async Task<HttpResponseMessage> SendAsync(string url, string token)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await _Http.SendAsync(request).ConfigureAwait(false);
        }

        private static async Task<HttpResponseMessage> PutAsync(string url, string json)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AdminToken);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return await _Http.SendAsync(request).ConfigureAwait(false);
        }

        private static List<ListenerValidationIssue> Issues(string path, bool enable, ManagementSettings management, OpenApiDocumentSettings? openApi)
        {
            TelemetrySettings telemetry = new TelemetrySettings();
            telemetry.Metrics.Prometheus.Enable = enable;
            telemetry.Metrics.Prometheus.Path = path;
            return PrometheusSettingsValidator.Validate(telemetry, management, openApi);
        }

        private static string ScrapeTestMeter(Action<Meter> record, double[]? boundaries = null)
        {
            string meterName = "Test.V74.Prometheus." + Guid.NewGuid().ToString("N");
            PrometheusMetricReader reader = new PrometheusMetricReader(new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("service.name", "svc"),
                new KeyValuePair<string, string>("service.instance.id", "inst-1")
            });
            MeterProviderBuilder builder = Sdk.CreateMeterProviderBuilder().AddMeter(meterName).AddReader(reader);
            if (boundaries != null)
                builder.AddView(instrument => instrument.GetType().Name.StartsWith("Histogram", StringComparison.Ordinal)
                    ? new ExplicitBucketHistogramConfiguration { Boundaries = boundaries }
                    : null);
            using (MeterProvider provider = builder.Build())
            using (Meter meter = new Meter(meterName))
            {
                record(meter);
                return reader.Scrape();
            }
        }

        private static int Count(string text, string needle)
        {
            int count = 0;
            int at = 0;
            while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
            {
                count++;
                at += needle.Length;
            }
            return count;
        }

        #endregion
    }
}
