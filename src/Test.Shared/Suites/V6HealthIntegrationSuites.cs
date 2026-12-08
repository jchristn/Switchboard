namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Integration suite for v6 origin health-check rules against live probes: ExpectedStatusCodes
    /// (single, range, list, redirects not followed), BodyContains, custom Headers and HostHeader,
    /// Port override, TimeoutMs, and the management API's per-origin LastError. Origins are configured
    /// through the harness configure callback (HealthCheckIntervalMs 1000, thresholds 2) and health
    /// state is observed by polling. A <see cref="V6SlowHealthServer"/> serves as a fully controllable
    /// probe target (via Port override) where a scenario needs non-200 responses before start.
    /// </summary>
    public static class V6HealthIntegrationSuites
    {
        #region Private-Members

        private const string SuiteId = "V6Int_HealthRules";
        private const string AdminToken = "sbadmin";

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Public-Members

        /// <summary>
        /// All health-rule integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return new List<TestSuiteDescriptor> { Suite() }; }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the health-rule suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Suite()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "v6 integration: origin health-check rules",
                cases: new List<TestCaseDescriptor>
                {
                    HealthCase("Expect200Got204Unhealthy", "ExpectedStatusCodes '200' marks a 204 health response unhealthy and the proxy returns 502", (s, slow) =>
                    {
                        Rules(s, 0).ExpectedStatusCodes = "200";
                    }, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 204;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        Check.Contains(h.Settings.Origins[0].LastError ?? "", "HTTP 204 not in expected status codes 200", "last error");
                        V6Response r = await Get(h, "/api/users").ConfigureAwait(false);
                        Check.Equal(502, r.Status, "proxy status");
                    }),

                    HealthCase("ExpectRangeGot204Healthy", "ExpectedStatusCodes '200-299' keeps a 204 health response healthy", (s, slow) =>
                    {
                        Rules(s, 0).ExpectedStatusCodes = "200-299";
                    }, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 204;
                        await StaysHealthy(h, 0).ConfigureAwait(false);
                        Check.Equal(200, (await Get(h, "/api/users").ConfigureAwait(false)).Status, "proxy status");
                    }),

                    HealthCase("ExpectListGot204Healthy", "ExpectedStatusCodes ' 200 , 204 ' (list with spaces) keeps a 204 healthy", (s, slow) =>
                    {
                        Rules(s, 0).ExpectedStatusCodes = " 200 , 204 ";
                    }, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 204;
                        await StaysHealthy(h, 0).ConfigureAwait(false);
                    }),

                    HealthCase("ExpectListGot202Unhealthy", "ExpectedStatusCodes '200,204' marks a 202 unhealthy", (s, slow) =>
                    {
                        Rules(s, 0).ExpectedStatusCodes = "200,204";
                    }, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 202;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                    }),

                    HealthCase("DefaultAccepts2xx", "Without rules any 2xx (204) is healthy", null, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 204;
                        await StaysHealthy(h, 0).ConfigureAwait(false);
                    }),

                    HealthCase("DefaultRejects500", "Without rules a 500 is unhealthy and LastError carries the status", null, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 500;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        Check.Contains(h.Settings.Origins[0].LastError ?? "", "HTTP 500", "last error");
                        Check.Equal(502, (await Get(h, "/api/users").ConfigureAwait(false)).Status, "proxy status");
                    }),

                    HealthCase("NonSuccessCodeCanBeHealthy", "ExpectedStatusCodes '200,503' treats a 503 health response as healthy", (s, slow) =>
                    {
                        Rules(s, 0).ExpectedStatusCodes = "200,503";
                    }, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 503;
                        await StaysHealthy(h, 0).ConfigureAwait(false);
                        Check.Equal(200, (await Get(h, "/api/users").ConfigureAwait(false)).Status, "proxy status");
                    }),

                    HealthCase("RecoversAfterFix", "An origin failing ExpectedStatusCodes recovers once the expected code returns", (s, slow) =>
                    {
                        Rules(s, 0).ExpectedStatusCodes = "200";
                    }, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 204;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        h.Origins[0].HealthStatusCode = 200;
                        await WaitHealthy(h, 0, true).ConfigureAwait(false);
                        Check.True(h.Settings.Origins[0].LastError == null, "last error cleared");
                        Check.Equal(200, (await Get(h, "/api/users").ConfigureAwait(false)).Status, "proxy status");
                    }),

                    HealthCase("OnlyFailingOriginRemoved", "With two origins only the one failing its rule leaves rotation", (s, slow) =>
                    {
                        Rules(s, 0).ExpectedStatusCodes = "200";
                        Rules(s, 1).ExpectedStatusCodes = "200";
                    }, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 204;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        Check.True(h.Settings.Origins[1].Healthy, "second origin healthy");
                        for (int i = 0; i < 8; i++)
                        {
                            V6Response r = await Get(h, "/api/users").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "status " + i);
                            Check.Equal("Server 2", r.Header("X-Origin-Server"), "served by healthy origin " + i);
                        }
                    }, originCount: 2),

                    HealthCase("Expect301Healthy", "ExpectedStatusCodes '301' with a 301 probe response is healthy (redirect not followed)", (s, slow) =>
                    {
                        slow!.StatusCode = 301;
                        slow.Location = "http://127.0.0.1:1/unreachable";
                        HealthCheckRules r = Rules(s, 0);
                        r.ExpectedStatusCodes = "301";
                        r.Port = slow.Port;
                    }, async (h, slow) =>
                    {
                        await StaysHealthy(h, 0).ConfigureAwait(false);
                        Check.True(slow!.RequestCount >= 2, "probe target was used");
                        Check.Equal(0, h.Origins[0].HealthCheckCount, "redirect target never probed");
                        Check.Equal(200, (await Get(h, "/api/users").ConfigureAwait(false)).Status, "proxy status");
                    }, slowServer: true),

                    HealthCase("Expect200Got301Unhealthy", "ExpectedStatusCodes '200' does not follow a 301 and marks the origin unhealthy", (s, slow) =>
                    {
                        HealthCheckRules r = Rules(s, 0);
                        r.ExpectedStatusCodes = "200";
                        r.Port = slow!.Port;
                        slow.Location = "http://127.0.0.1:" + s.Origins[0].Port + "/";
                    }, async (h, slow) =>
                    {
                        slow!.StatusCode = 301;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        Check.Contains(h.Settings.Origins[0].LastError ?? "", "HTTP 301", "last error");
                    }, slowServer: true),

                    HealthCase("DefaultFollowsRedirect", "Without ExpectedStatusCodes a 301 to a healthy target is followed and healthy", (s, slow) =>
                    {
                        slow!.StatusCode = 301;
                        slow.Location = "http://127.0.0.1:" + s.Origins[0].Port + "/";
                        Rules(s, 0).Port = slow.Port;
                    }, async (h, slow) =>
                    {
                        h.Origins[0].ResetCounters();
                        await StaysHealthy(h, 0).ConfigureAwait(false);
                        Check.True(h.Origins[0].HealthCheckCount >= 1, "redirect target probed");
                    }, slowServer: true),

                    HealthCase("BodyContainsMatch", "BodyContains matching the health body keeps the origin healthy", (s, slow) =>
                    {
                        slow!.Body = "status=UP;db=ok";
                        HealthCheckRules r = Rules(s, 0);
                        r.Port = slow.Port;
                        r.BodyContains = "db=ok";
                    }, async (h, slow) =>
                    {
                        await StaysHealthy(h, 0).ConfigureAwait(false);
                    }, slowServer: true),

                    HealthCase("BodyContainsMismatch", "BodyContains not found in the body marks the origin unhealthy with a body reason", (s, slow) =>
                    {
                        slow!.Body = "status=UP;db=ok";
                        HealthCheckRules r = Rules(s, 0);
                        r.Port = slow.Port;
                        r.BodyContains = "db=ok";
                    }, async (h, slow) =>
                    {
                        slow!.Body = "status=DOWN;db=down";
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        Check.Equal("Response body does not contain expected text", h.Settings.Origins[0].LastError, "last error");
                        Check.Equal(502, (await Get(h, "/api/users").ConfigureAwait(false)).Status, "proxy status");
                    }, slowServer: true),

                    HealthCase("BodyContainsCaseSensitive", "BodyContains is case-sensitive", (s, slow) =>
                    {
                        slow!.Body = "db=ok";
                        HealthCheckRules r = Rules(s, 0);
                        r.Port = slow.Port;
                        r.BodyContains = "db=ok";
                    }, async (h, slow) =>
                    {
                        slow!.Body = "DB=OK";
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                    }, slowServer: true),

                    HealthCase("BodyContainsEmptyBody", "BodyContains with an empty health body is unhealthy", (s, slow) =>
                    {
                        slow!.Body = "ready";
                        HealthCheckRules r = Rules(s, 0);
                        r.Port = slow.Port;
                        r.BodyContains = "ready";
                    }, async (h, slow) =>
                    {
                        slow!.Body = null;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                    }, slowServer: true),

                    HealthCase("BodyContainsStatusStillChecked", "With BodyContains matching, a status outside ExpectedStatusCodes is still unhealthy", (s, slow) =>
                    {
                        slow!.Body = "ready";
                        HealthCheckRules r = Rules(s, 0);
                        r.Port = slow.Port;
                        r.BodyContains = "ready";
                        r.ExpectedStatusCodes = "200";
                    }, async (h, slow) =>
                    {
                        slow!.StatusCode = 500;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        Check.Contains(h.Settings.Origins[0].LastError ?? "", "HTTP 500", "status reason wins");
                    }, slowServer: true),

                    HealthCase("CustomHeadersAndHostHeader", "Custom Headers and HostHeader are sent on health probes", (s, slow) =>
                    {
                        HealthCheckRules r = Rules(s, 0);
                        r.Headers = new Dictionary<string, string> { { "X-Health-Probe", "v6" }, { "X-Second", "2" } };
                        r.HostHeader = "health.example.test";
                    }, async (h, slow) =>
                    {
                        IReadOnlyDictionary<string, string>? headers = await WaitForHealthHeaders(h.Origins[0]).ConfigureAwait(false);
                        Check.Equal("v6", headers["X-Health-Probe"], "custom header");
                        Check.Equal("2", headers["X-Second"], "second custom header");
                        Check.Equal("health.example.test", headers["Host"], "host header");
                    }),

                    HealthCase("DefaultHostHeader", "Without HostHeader the probe sends the origin host:port", null, async (h, slow) =>
                    {
                        IReadOnlyDictionary<string, string>? headers = await WaitForHealthHeaders(h.Origins[0]).ConfigureAwait(false);
                        Check.Equal("127.0.0.1:" + h.Settings.Origins[0].Port, headers["Host"], "host header");
                        Check.False(headers.ContainsKey("X-Health-Probe"), "no custom header");
                    }),

                    HealthCase("PortOverrideProbesOtherHost", "A Port override probes a different OriginHost; the origin's own health endpoint is ignored", (s, slow) =>
                    {
                        Rules(s, 0).Port = s.Origins[1].Port;
                    }, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 500;
                        h.Origins[0].ResetCounters();
                        await StaysHealthy(h, 0).ConfigureAwait(false);
                        Check.Equal(0, h.Origins[0].HealthCheckCount, "origin's own port never probed");
                        Check.True(h.Origins[1].HealthCheckCount >= 2, "override target probed");
                        Check.Equal(200, (await Get(h, "/api/data").ConfigureAwait(false)).Status, "traffic still proxied");
                    }, originCount: 2),

                    HealthCase("PortOverrideTargetFails", "When the Port override target fails, the overriding origin becomes unhealthy", (s, slow) =>
                    {
                        Rules(s, 0).Port = s.Origins[1].Port;
                    }, async (h, slow) =>
                    {
                        h.Origins[1].HealthStatusCode = 500;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        await WaitHealthy(h, 1, false).ConfigureAwait(false);
                        Check.Equal(502, (await Get(h, "/api/users").ConfigureAwait(false)).Status, "no healthy origin");
                    }, originCount: 2),

                    HealthCase("PortOverrideClosedPort", "A Port override pointing at a closed port marks the origin unhealthy", (s, slow) =>
                    {
                        Rules(s, 0).Port = slow!.Port;
                    }, async (h, slow) =>
                    {
                        slow!.Dispose();
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        Check.True(!String.IsNullOrEmpty(h.Settings.Origins[0].LastError), "connection error recorded");
                    }, slowServer: true),

                    HealthCase("TimeoutTooShort", "TimeoutMs shorter than a slow health response marks the origin unhealthy with 'Timeout'", (s, slow) =>
                    {
                        HealthCheckRules r = Rules(s, 0);
                        r.Port = slow!.Port;
                        r.TimeoutMs = 400;
                    }, async (h, slow) =>
                    {
                        slow!.DelayMs = 2500;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        Check.Equal("Timeout", h.Settings.Origins[0].LastError, "last error");
                    }, slowServer: true),

                    HealthCase("TimeoutGenerous", "A TimeoutMs longer than the health response delay stays healthy", (s, slow) =>
                    {
                        slow!.DelayMs = 600;
                        HealthCheckRules r = Rules(s, 0);
                        r.Port = slow.Port;
                        r.TimeoutMs = 4000;
                    }, async (h, slow) =>
                    {
                        await StaysHealthy(h, 0).ConfigureAwait(false);
                    }, slowServer: true),

                    HealthCase("MgmtLastErrorStatus", "Management origin health reports IsHealthy false and the status-code LastError", (s, slow) =>
                    {
                        Rules(s, 0).ExpectedStatusCodes = "200";
                    }, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 204;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        OriginServerHealthStatus st = await MgmtHealth(h, "Server 1").ConfigureAwait(false);
                        Check.False(st.IsHealthy, "IsHealthy");
                        Check.Contains(st.LastError ?? "", "HTTP 204 not in expected status codes 200", "LastError");
                        Check.True(st.ConsecutiveFailures >= 2, "consecutive failures");
                    }, management: true),

                    HealthCase("MgmtLastErrorTimeout", "Management origin health reports a probe timeout as LastError 'Timeout'", (s, slow) =>
                    {
                        HealthCheckRules r = Rules(s, 0);
                        r.Port = slow!.Port;
                        r.TimeoutMs = 400;
                    }, async (h, slow) =>
                    {
                        slow!.DelayMs = 2500;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        OriginServerHealthStatus st = await MgmtHealth(h, "Server 1").ConfigureAwait(false);
                        Check.False(st.IsHealthy, "IsHealthy");
                        Check.Equal("Timeout", st.LastError, "LastError");
                    }, management: true, slowServer: true),

                    HealthCase("MgmtLastErrorBody", "Management origin health reports the BodyContains failure reason", (s, slow) =>
                    {
                        slow!.Body = "OK";
                        HealthCheckRules r = Rules(s, 0);
                        r.Port = slow.Port;
                        r.BodyContains = "OK";
                    }, async (h, slow) =>
                    {
                        slow!.Body = "FAIL";
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        OriginServerHealthStatus st = await MgmtHealth(h, "Server 1").ConfigureAwait(false);
                        Check.Equal("Response body does not contain expected text", st.LastError, "LastError");
                    }, management: true, slowServer: true),

                    HealthCase("MgmtLastErrorClearedOnRecovery", "Management origin health clears LastError after recovery", (s, slow) =>
                    {
                        Rules(s, 0).ExpectedStatusCodes = "200";
                    }, async (h, slow) =>
                    {
                        h.Origins[0].HealthStatusCode = 500;
                        await WaitHealthy(h, 0, false).ConfigureAwait(false);
                        h.Origins[0].HealthStatusCode = 200;
                        await WaitHealthy(h, 0, true).ConfigureAwait(false);
                        OriginServerHealthStatus st = await MgmtHealth(h, "Server 1").ConfigureAwait(false);
                        Check.True(st.IsHealthy, "IsHealthy");
                        Check.True(st.LastError == null, "LastError cleared");
                    }, management: true)
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor HealthCase(
            string caseId,
            string displayName,
            Action<SwitchboardSettings, V6SlowHealthServer?>? configure,
            Func<ProxyHarness, V6SlowHealthServer?, Task> body,
            int originCount = 1,
            bool management = false,
            bool slowServer = false)
        {
            return new TestCaseDescriptor(
                suiteId: SuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    V6SlowHealthServer? slow = slowServer ? new V6SlowHealthServer() : null;
                    List<string> names = new List<string>();
                    for (int i = 1; i <= originCount; i++) names.Add("Server " + i);
                    ProxyHarness harness = new ProxyHarness(names, enableManagement: management, configure: s => configure?.Invoke(s, slow));
                    try
                    {
                        slow?.Start();
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        await body(harness, slow).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                        slow?.Dispose();
                    }
                });
        }

        private static HealthCheckRules Rules(SwitchboardSettings s, int index)
        {
            return s.Origins[index].HealthCheckRules;
        }

        private static async Task WaitHealthy(ProxyHarness h, int index, bool healthy)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (h.Settings.Origins[index].Healthy != healthy)
            {
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException("origin " + index + " did not become " + (healthy ? "healthy" : "unhealthy") + "; LastError=" + h.Settings.Origins[index].LastError);
                await Task.Delay(200).ConfigureAwait(false);
            }
        }

        private static async Task StaysHealthy(ProxyHarness h, int index)
        {
            // Several probe intervals (1000 ms, unhealthy threshold 2) without ever flipping.
            DateTime until = DateTime.UtcNow.AddMilliseconds(3500);
            while (DateTime.UtcNow < until)
            {
                Check.True(h.Settings.Origins[index].Healthy, "origin " + index + " stays healthy (LastError=" + h.Settings.Origins[index].LastError + ")");
                await Task.Delay(200).ConfigureAwait(false);
            }
            Check.True(h.Settings.Origins[index].LastError == null, "no LastError: " + h.Settings.Origins[index].LastError);
        }

        private static async Task<IReadOnlyDictionary<string, string>> WaitForHealthHeaders(OriginHost origin)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (origin.LastHealthHeaders == null)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("no health probe observed");
                await Task.Delay(100).ConfigureAwait(false);
            }
            return origin.LastHealthHeaders;
        }

        private static async Task<OriginServerHealthStatus> MgmtHealth(ProxyHarness h, string identifier)
        {
            Guid guid = new OriginServerConfig { Identifier = identifier }.GUID;
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.ManagementUrl("/_sb/v1.0/origins/" + guid + "/health")))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AdminToken);
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "health status: " + body);
                    return JsonSerializer.Deserialize<OriginServerHealthStatus>(body, _Json)!;
                }
            }
        }

        private static async Task<V6Response> Get(ProxyHarness h, string path)
        {
            using (HttpResponseMessage resp = await _Http.GetAsync(h.Url(path)).ConfigureAwait(false))
            {
                V6Response ret = new V6Response();
                ret.Status = (int)resp.StatusCode;
                ret.Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (resp.Headers.TryGetValues("X-Origin-Server", out IEnumerable<string>? values))
                    ret.OriginServer = values.FirstOrDefault();
                return ret;
            }
        }

        #endregion

        #region Private-Classes

        private sealed class V6Response
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";

            public string? OriginServer { get; set; }

            public string? Header(string name)
            {
                return String.Equals(name, "X-Origin-Server", StringComparison.OrdinalIgnoreCase) ? OriginServer : null;
            }
        }

        #endregion
    }
}
