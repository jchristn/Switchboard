namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0 item 10, second half: hold-until-available (<c>RetryPolicy.WaitForOriginMs</c> and
    /// <c>WaitForOriginPollMs</c>). When no origin is available a request waits, selecting again every poll interval,
    /// before the usual 502 or 503. Off by default; bounded by the endpoint's <c>TimeoutMs</c>.
    /// </summary>
    public static class V74HoldUntilAvailableSuites
    {
        #region Private-Members

        private const string UnitSuiteId = "V74Unit_HoldUntilAvailable";
        private const string IntegrationSuiteId = "V74Int_HoldUntilAvailable";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        #endregion

        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get { return new List<TestSuiteDescriptor> { UnitSuite() }; }
        }

        /// <summary>
        /// Integration suites (bind loopback ports).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get { return new List<TestSuiteDescriptor> { IntegrationSuite() }; }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(UnitSuiteId, "DefaultsAndClamps", "WaitForOriginMs defaults to 0 (off) and clamps to 0-300000; WaitForOriginPollMs defaults to 250 and clamps to 10-10000", () =>
                {
                    RetryPolicy p = new RetryPolicy();
                    Check.Equal(0, p.WaitForOriginMs, "off by default");
                    Check.Equal(250, p.WaitForOriginPollMs, "poll default");
                    p.WaitForOriginMs = -5;
                    Check.Equal(0, p.WaitForOriginMs, "min");
                    p.WaitForOriginMs = 999999;
                    Check.Equal(300000, p.WaitForOriginMs, "max");
                    p.WaitForOriginPollMs = 1;
                    Check.Equal(10, p.WaitForOriginPollMs, "poll min");
                    p.WaitForOriginPollMs = 60000;
                    Check.Equal(10000, p.WaitForOriginPollMs, "poll max");
                }),

                PolicyTestKit.Case(UnitSuiteId, "Persistence", "The wait settings survive the policies_json round trip, and a 7.3 row reads as off", () =>
                {
                    ApiEndpointConfig cfg = new ApiEndpointConfig("hold");
                    cfg.RetryPolicy.WaitForOriginMs = 5000;
                    cfg.RetryPolicy.WaitForOriginPollMs = 100;
                    ApiEndpoint runtime = new ApiEndpoint();
                    EndpointPolicySet.ApplyJson(EndpointPolicySet.ToJson(cfg), runtime);
                    Check.Equal(5000, runtime.RetryPolicy.WaitForOriginMs, "wait");
                    Check.Equal(100, runtime.RetryPolicy.WaitForOriginPollMs, "poll");
                    ApiEndpoint old = new ApiEndpoint();
                    EndpointPolicySet.ApplyJson("{\"RetryPolicy\":{\"BackoffBaseMs\":222}}", old);
                    Check.Equal(0, old.RetryPolicy.WaitForOriginMs, "7.3 row");
                    Check.Equal(222, old.RetryPolicy.BackoffBaseMs, "other fields kept");
                }),

                PolicyTestKit.Case(UnitSuiteId, "TelemetryAndCounters", "RecordOriginWait counts by endpoint and outcome and times the wait; the analytics catalog has OriginWaits and OriginWaitTimeouts", () =>
                {
                    List<string> seen = Capture(() =>
                    {
                        SwitchboardTelemetry.RecordOriginWait("u-hold", TelemetryLabels.OriginWaitOutcome.Available, 0.4);
                        SwitchboardTelemetry.RecordOriginWait("u-hold", TelemetryLabels.OriginWaitOutcome.Timeout, 2.0);
                    }, "u-hold");
                    Check.True(seen.Contains("switchboard_origin_waits_total|available|1"), "available: " + String.Join(" ", seen));
                    Check.True(seen.Contains("switchboard_origin_waits_total|timeout|1"), "timeout");
                    Check.True(seen.Contains("switchboard_origin_wait_duration_seconds|timeout|2"), "duration");
                    Check.True(SwitchboardTelemetry.DurationHistogramNames.Contains("switchboard_origin_wait_duration_seconds"), "duration buckets");
                    Check.True(AnalyticsCounterNames.All.Contains(AnalyticsCounterNames.OriginWaits) && AnalyticsCounterNames.All.Contains(AnalyticsCounterNames.OriginWaitTimeouts), "counters listed");
                    Check.Equal(2, AnalyticsCounterNames.Definitions.Count(d => d.Name == AnalyticsCounterNames.OriginWaits || d.Name == AnalyticsCounterNames.OriginWaitTimeouts), "counters defined");
                })
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v7.4 unit: hold until an origin is available", cases: cases);
        }

        /// <summary>
        /// Build the integration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                IntCase("OriginReturnsWithinWindow", "A request held while no origin is healthy is proxied once the origin passes its health checks again", async ct =>
                {
                    using (ProxyHarness h = await DownHarness(15000, 0, ct).ConfigureAwait(false))
                    {
                        List<string> seen = new List<string>();
                        using (MeterListener listener = Listen(seen, "test-endpoint"))
                        {
                            Stopwatch sw = Stopwatch.StartNew();
                            Task<int> request = Status(h, "/api/users");
                            await Task.Delay(800, ct).ConfigureAwait(false);
                            Check.False(request.IsCompleted, "held while no origin is available");
                            h.Origins[0].HealthStatusCode = 200;
                            int status = await request.ConfigureAwait(false);
                            Check.Equal(200, status, "proxied after the origin came back");
                            Check.True(sw.ElapsedMilliseconds >= 800, "waited: " + sw.ElapsedMilliseconds + "ms");
                        }
                        Check.True(seen.Contains("switchboard_origin_waits_total|available|1"), "counted as available: " + String.Join(" ", seen));
                    }
                }),

                IntCase("WindowExpires", "With no origin back within WaitForOriginMs the request gets the usual 502 after the wait", async ct =>
                {
                    using (ProxyHarness h = await DownHarness(700, 0, ct).ConfigureAwait(false))
                    {
                        List<string> seen = new List<string>();
                        using (MeterListener listener = Listen(seen, "test-endpoint"))
                        {
                            Stopwatch sw = Stopwatch.StartNew();
                            int status = await Status(h, "/api/users").ConfigureAwait(false);
                            Check.Equal(502, status, "no origin");
                            Check.True(sw.ElapsedMilliseconds >= 600, "waited first: " + sw.ElapsedMilliseconds + "ms");
                            Check.True(sw.ElapsedMilliseconds < 10000, "but not much longer");
                        }
                        Check.True(seen.Contains("switchboard_origin_waits_total|timeout|1"), "counted as a timeout: " + String.Join(" ", seen));
                    }
                }),

                IntCase("OffByDefault", "Without WaitForOriginMs a request with no available origin gets 502 at once", async ct =>
                {
                    using (ProxyHarness h = await DownHarness(0, 0, ct).ConfigureAwait(false))
                    {
                        Stopwatch sw = Stopwatch.StartNew();
                        Check.Equal(502, await Status(h, "/api/users").ConfigureAwait(false), "502");
                        Check.True(sw.ElapsedMilliseconds < 500, "no wait: " + sw.ElapsedMilliseconds + "ms");
                    }
                }),

                IntCase("BoundedByEndpointTimeout", "The wait never exceeds the endpoint's TimeoutMs", async ct =>
                {
                    using (ProxyHarness h = await DownHarness(60000, 800, ct).ConfigureAwait(false))
                    {
                        Stopwatch sw = Stopwatch.StartNew();
                        Check.Equal(502, await Status(h, "/api/users").ConfigureAwait(false), "502");
                        Check.True(sw.ElapsedMilliseconds >= 700 && sw.ElapsedMilliseconds < 10000, "capped by TimeoutMs: " + sw.ElapsedMilliseconds + "ms");
                    }
                }),

                IntCase("PinnedRejectWaits", "A Reject pinning rule whose origin is down waits too, and gets the usual 503 when the window ends", async ct =>
                {
                    using (ProxyHarness h = await DownHarness(600, 0, ct, s => s.Endpoints[0].PinningRules = new List<PinningRule>
                    {
                        new PinningRule { KeySource = RequestKeySourceEnum.Header, KeyName = "x-tenant", Values = new List<string> { "acme" }, Origin = "Server 1", Fallback = PinningFallbackEnum.Reject }
                    }).ConfigureAwait(false))
                    {
                        Stopwatch sw = Stopwatch.StartNew();
                        using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url("/api/users")))
                        {
                            req.Headers.TryAddWithoutValidation("x-tenant", "acme");
                            using (HttpResponseMessage resp = await _Http.SendAsync(req, ct).ConfigureAwait(false))
                                Check.Equal(503, (int)resp.StatusCode, "pinned unavailable");
                        }
                        Check.True(sw.ElapsedMilliseconds >= 500, "waited: " + sw.ElapsedMilliseconds + "ms");
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: IntegrationSuiteId, displayName: "v7.4 integration: hold until an origin is available", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor IntCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId: IntegrationSuiteId, caseId: caseId, displayName: displayName, executeAsync: body);
        }

        // A harness whose one origin is unhealthy (its health check answers 500) when this returns.
        private static async Task<ProxyHarness> DownHarness(int waitMs, int timeoutMs, CancellationToken ct, Action<SwitchboardSettings>? extra = null)
        {
            ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, waitForHealthy: true, configure: s =>
            {
                s.Origins[0].HealthCheckIntervalMs = 250;
                s.Origins[0].UnhealthyThreshold = 1;
                s.Origins[0].HealthyThreshold = 1;
                s.Endpoints[0].RetryPolicy.WaitForOriginMs = waitMs;
                s.Endpoints[0].RetryPolicy.WaitForOriginPollMs = 50;
                if (timeoutMs > 0) s.Endpoints[0].TimeoutMs = timeoutMs;
                extra?.Invoke(s);
            });
            try
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                h.Origins[0].HealthStatusCode = 500;
                DateTime deadline = DateTime.UtcNow.AddSeconds(30);
                while (h.Settings.Origins[0].Healthy)
                {
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("origin did not become unhealthy");
                    await Task.Delay(50, ct).ConfigureAwait(false);
                }
                return h;
            }
            catch
            {
                h.Dispose();
                throw;
            }
        }

        private static async Task<int> Status(ProxyHarness h, string path)
        {
            using (HttpResponseMessage resp = await _Http.GetAsync(h.Url(path)).ConfigureAwait(false))
                return (int)resp.StatusCode;
        }

        private static MeterListener Listen(List<string> seen, string endpoint)
        {
            MeterListener listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name.StartsWith("switchboard_origin_wait", StringComparison.Ordinal))
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => Note(seen, endpoint, instrument.Name, value, tags));
            listener.SetMeasurementEventCallback<double>((instrument, value, tags, state) => Note(seen, endpoint, instrument.Name, value, tags));
            listener.Start();
            return listener;
        }

        private static void Note(List<string> seen, string endpoint, string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            string? ep = null, outcome = null;
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "endpoint") ep = tag.Value?.ToString();
                else if (tag.Key == "outcome") outcome = tag.Value?.ToString();
            }
            if (ep != endpoint) return;
            lock (seen) seen.Add(name + "|" + outcome + "|" + Math.Round(value).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        private static List<string> Capture(Action action, string endpoint)
        {
            List<string> seen = new List<string>();
            using (MeterListener listener = Listen(seen, endpoint)) action();
            return seen;
        }

        #endregion
    }
}
