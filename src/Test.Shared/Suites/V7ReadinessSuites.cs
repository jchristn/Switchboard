#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 G1: readiness (<c>/_sb/ready</c>) on every listener, draining the instance through the management API, and
    /// graceful shutdown (<c>Shutdown.ReadinessGraceMs</c>, <c>Shutdown.DrainTimeoutMs</c>, registered drainables).
    /// </summary>
    public static class V7ReadinessSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_Readiness";
        private const string IntSuiteId = "V7Int_Readiness";
        private const string Base = "/_sb/v1.0";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMilliseconds(1),
            UseProxy = false
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "StateMachine", "Starting until started; drain and undrain toggle Drained; shutting down wins and cannot be undone", () =>
                {
                    InstanceReadiness r = new InstanceReadiness();
                    Check.Equal(InstanceStateEnum.Starting, r.State, "starts in Starting");
                    Check.False(r.IsReady, "not ready while starting");
                    Check.True(r.Drain(), "drain while starting is accepted");
                    Check.Equal(InstanceStateEnum.Starting, r.State, "still starting");
                    r.MarkStarted();
                    Check.Equal(InstanceStateEnum.Drained, r.State, "a drain set while starting applies once started");
                    Check.True(r.Undrain(), "undrain");
                    Check.Equal(InstanceStateEnum.Ready, r.State, "ready");
                    Check.True(r.IsReady, "ready flag");
                    Check.True(r.Drain(), "drain");
                    Check.True(r.Drain(), "drain twice is fine");
                    Check.True(r.IsDrained, "drained flag");
                    r.BeginShutdown();
                    Check.Equal(InstanceStateEnum.ShuttingDown, r.State, "shutting down wins");
                    Check.False(r.Undrain(), "undrain refused while shutting down");
                    Check.False(r.Drain(), "drain refused while shutting down");
                    Check.Equal(InstanceStateEnum.ShuttingDown, r.ToStatus().State, "status snapshot");
                    Check.False(r.ToStatus().Ready, "status not ready");
                }),
                PolicyTestKit.Case(s, "ShutdownDefaultsAndClamps", "Shutdown.ReadinessGraceMs defaults to 0 and DrainTimeoutMs to 10000; both are clamped", () =>
                {
                    ShutdownSettings d = new ShutdownSettings();
                    Check.Equal(0, d.ReadinessGraceMs, "grace default");
                    Check.Equal(10000, d.DrainTimeoutMs, "drain default");
                    Check.False(d.DrainTimeoutMsSpecified, "not specified");
                    d.ReadinessGraceMs = -5;
                    d.DrainTimeoutMs = 99999999;
                    Check.Equal(0, d.ReadinessGraceMs, "grace clamped low");
                    Check.Equal(3600000, d.DrainTimeoutMs, "drain clamped high");
                    d.ReadinessGraceMs = 999999;
                    Check.Equal(300000, d.ReadinessGraceMs, "grace clamped high");
                    Check.True(new SwitchboardSettings { Shutdown = null! }.Shutdown != null, "null section replaced");
                }),
                PolicyTestKit.Case(s, "LegacyShutdownTimeout", "Listeners.ShutdownTimeoutMs fills Shutdown.DrainTimeoutMs with a warning; Shutdown wins when both are set; absent is not written", () =>
                {
                    SwitchboardSettings none = new SwitchboardSettings();
                    Check.True(none.ApplyLegacyShutdownTimeout() == null, "no alias, no warning");
                    Check.False(IntegrationSupport.Json.SerializeJson(none, false).Contains("ShutdownTimeoutMs"), "absent alias not written");

                    SwitchboardSettings legacy = IntegrationSupport.Json.DeserializeJson<SwitchboardSettings>("{ \"Listeners\": { \"ShutdownTimeoutMs\": 2500 } }");
                    string? warning = legacy.ApplyLegacyShutdownTimeout();
                    Check.True(warning != null && warning.Contains("Shutdown.DrainTimeoutMs"), "warning names the replacement");
                    Check.Equal(2500, legacy.Shutdown.DrainTimeoutMs, "alias applied");

                    SwitchboardSettings both = IntegrationSupport.Json.DeserializeJson<SwitchboardSettings>(
                        "{ \"Listeners\": { \"ShutdownTimeoutMs\": 2500 }, \"Shutdown\": { \"DrainTimeoutMs\": 7000, \"ReadinessGraceMs\": 1500 } }");
                    string? bothWarning = both.ApplyLegacyShutdownTimeout();
                    Check.Equal(7000, both.Shutdown.DrainTimeoutMs, "Shutdown wins");
                    Check.Equal(1500, both.Shutdown.ReadinessGraceMs, "grace read");
                    Check.True(bothWarning != null && bothWarning.Contains("7000"), "warning says which value is used");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Readiness and graceful shutdown (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(s, "ReadyOnEveryListener", "/_sb/ready answers 200 on every gateway listener and on the management listener, for GET and HEAD", st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("second", "127.0.0.1", TestPorts.Next()));
                }, async h =>
                {
                    Check.Equal(InstanceStateEnum.Ready, h.Daemon!.Readiness.State, "ready once the constructor returns");
                    V6Response gw = await V6IntKit.GetAsync(h, Constants.ReadinessPath).ConfigureAwait(false);
                    Check.Equal(200, gw.Status, "gateway");
                    Check.Equal("Ready", gw.Body, "body");
                    Check.Equal(0, h.Origins[0].RequestCount, "never proxied");
                    Check.Equal(200, (await Send(h.ManagementUrl(Constants.ReadinessPath), HttpMethod.Get).ConfigureAwait(false)).Status, "management");
                    Check.Equal(200, (await Send(SecondUrl(h, Constants.ReadinessPath), HttpMethod.Get).ConfigureAwait(false)).Status, "second listener");
                    Check.Equal(200, (await Send(h.Url(Constants.ReadinessPath), HttpMethod.Head).ConfigureAwait(false)).Status, "HEAD");
                }),
                Case(s, "DrainAndUndrain", "POST /instance/drain makes readiness 503 everywhere while traffic is still served; undrain restores 200", null, async h =>
                {
                    Check.Equal(401, (await Mgmt(h, "POST", "/instance/drain", false).ConfigureAwait(false)).Status, "no token");
                    V6Response drained = await Mgmt(h, "POST", "/instance/drain", true).ConfigureAwait(false);
                    Check.Equal(200, drained.Status, "drain: " + drained.Body);
                    JsonNode status = JsonNode.Parse(drained.Body)!;
                    Check.Equal("Drained", status["State"]!.GetValue<string>(), "state");
                    Check.False(status["Ready"]!.GetValue<bool>(), "not ready");
                    Check.True(status["Drained"]!.GetValue<bool>(), "drained");

                    V6Response gw = await V6IntKit.GetAsync(h, Constants.ReadinessPath).ConfigureAwait(false);
                    Check.Equal(503, gw.Status, "gateway readiness");
                    Check.Equal("Drained", gw.Body, "body names the state");
                    Check.Equal(503, (await Send(h.ManagementUrl(Constants.ReadinessPath), HttpMethod.Get).ConfigureAwait(false)).Status, "management readiness");
                    Check.Equal(200, (await V6IntKit.GetAsync(h, Constants.LivenessPath).ConfigureAwait(false)).Status, "liveness unchanged");
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "traffic still served");
                    Check.Equal("Drained", JsonNode.Parse((await Mgmt(h, "GET", "/instance", true).ConfigureAwait(false)).Body)!["State"]!.GetValue<string>(), "GET /instance");

                    V6Response undrained = await Mgmt(h, "POST", "/instance/undrain", true).ConfigureAwait(false);
                    Check.Equal(200, undrained.Status, "undrain");
                    Check.Equal("Ready", JsonNode.Parse(undrained.Body)!["State"]!.GetValue<string>(), "ready again");
                    Check.Equal(200, (await V6IntKit.GetAsync(h, Constants.ReadinessPath).ConfigureAwait(false)).Status, "readiness 200");
                }),
                Case(s, "GraceThenDrainThenRefuse", "StopAsync: readiness flips at once, the listener keeps serving for the grace period, the in-flight request completes, then new connections are refused", st =>
                {
                    st.Shutdown.ReadinessGraceMs = 3000;
                    st.Shutdown.DrainTimeoutMs = 30000;
                }, async h =>
                {
                    // Hold the request at the origin so it is in flight for certain when shutdown starts, and
                    // release it only after the grace period, so StopAsync has to wait for it.
                    TaskCompletionSource<bool> release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        h.Origins[0].RequestGate = release.Task;
                        Task<V6Response> inFlight = V6IntKit.GetAsync(h, "/api/users");
                        await WaitFor(() => h.Origins[0].HeldRequestCount == 1, "the request is held at the origin").ConfigureAwait(false);
                        h.Origins[0].RequestGate = null;

                        Stopwatch sw = Stopwatch.StartNew();
                        Task stop = h.Daemon!.StopAsync();
                        await Task.Delay(200).ConfigureAwait(false);
                        Check.Equal(InstanceStateEnum.ShuttingDown, h.Daemon.Readiness.State, "shutting down");
                        V6Response notReady = await Send(h.Url(Constants.ReadinessPath), HttpMethod.Get).ConfigureAwait(false);
                        Check.Equal(503, notReady.Status, "readiness 503 during the grace period");
                        Check.Equal("ShuttingDown", notReady.Body, "state name");
                        Check.Equal(200, (await Send(h.Url(Constants.LivenessPath), HttpMethod.Get).ConfigureAwait(false)).Status, "still accepting during the grace period");

                        int untilAfterGrace = 3500 - (int)sw.ElapsedMilliseconds;
                        if (untilAfterGrace > 0) await Task.Delay(untilAfterGrace).ConfigureAwait(false);
                        Check.False(stop.IsCompleted, "StopAsync waits for the request in flight");
                        release.TrySetResult(true);

                        V6Response done = await inFlight.ConfigureAwait(false);
                        Check.Equal(200, done.Status, "in-flight request completed");
                        await stop.ConfigureAwait(false);
                        Check.True(sw.ElapsedMilliseconds >= 2900, "waited for the grace period: " + sw.ElapsedMilliseconds + "ms");
                    }
                    finally
                    {
                        release.TrySetResult(true);
                    }

                    bool refused = false;
                    try
                    {
                        V6Response after = await Send(h.Url(Constants.LivenessPath), HttpMethod.Get).ConfigureAwait(false);
                        refused = after.Status == 0;
                    }
                    catch (HttpRequestException)
                    {
                        refused = true;
                    }
                    catch (TaskCanceledException)
                    {
                        refused = true;
                    }
                    Check.True(refused, "new connections refused after shutdown");
                }),
                Case(s, "DrainTimeoutBoundsTheWait", "StopAsync stops waiting for a request still in flight once Shutdown.DrainTimeoutMs passes", st =>
                {
                    st.Shutdown.ReadinessGraceMs = 0;
                    st.Shutdown.DrainTimeoutMs = 500;
                }, async h =>
                {
                    // The request is held at the origin until the test ends, so it is in flight for certain when
                    // StopAsync starts and never completes on its own.
                    TaskCompletionSource<bool> release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        h.Origins[0].RequestGate = release.Task;
                        Task<V6Response> inFlight = V6IntKit.GetAsync(h, "/api/users");
                        await WaitFor(() => h.Origins[0].HeldRequestCount == 1, "the request is held at the origin").ConfigureAwait(false);
                        h.Origins[0].RequestGate = null;

                        Stopwatch sw = Stopwatch.StartNew();
                        await h.Daemon!.StopAsync().ConfigureAwait(false);
                        Check.True(sw.ElapsedMilliseconds >= 400, "waited for the request in flight: " + sw.ElapsedMilliseconds + "ms");
                        Check.True(sw.ElapsedMilliseconds < 5000, "returned after the drain timeout: " + sw.ElapsedMilliseconds + "ms");
                        h.Daemon.Dispose();
                        release.TrySetResult(true);
                        try
                        {
                            await inFlight.ConfigureAwait(false);
                        }
                        catch (HttpRequestException)
                        {
                        }
                        catch (TaskCanceledException)
                        {
                        }
                    }
                    finally
                    {
                        release.TrySetResult(true);
                    }
                }),
                Case(s, "RegisteredDrainableIsDrained", "StopAsync tells a registered drainable (a TCP listener host) to stop accepting and waits until it is idle", st =>
                {
                    st.Shutdown.DrainTimeoutMs = 10000;
                }, async h =>
                {
                    FakeListenerHost host = new FakeListenerHost("tcp-x") { Bound = true, Active = 2 };
                    h.Daemon!.Drainables.Register(host);
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(700).ConfigureAwait(false);
                        host.Active = 0;
                    });
                    Stopwatch sw = Stopwatch.StartNew();
                    await h.Daemon.StopAsync().ConfigureAwait(false);
                    Check.Equal(1, host.StopCalls, "told to stop accepting once");
                    Check.True(sw.ElapsedMilliseconds >= 600, "waited for its connections: " + sw.ElapsedMilliseconds + "ms");
                    await h.Daemon.StopAsync().ConfigureAwait(false);
                    Check.Equal(1, host.StopCalls, "a second StopAsync does nothing");
                }),
                Case(s, "ReadOnlyCannotDrain", "A read-only credential can read GET /instance but gets 403 from drain and undrain", null, async h =>
                {
                    V6Response user = await Send(h, "POST", "/users", h.Settings.Management.AdminToken!, "{ \"Username\": \"ro-admin\", \"IsAdmin\": true, \"Active\": true }").ConfigureAwait(false);
                    Check.Equal(201, user.Status, "create user: " + user.Body);
                    string userGuid = JsonNode.Parse(user.Body)!["GUID"]!.GetValue<string>();
                    V6Response cred = await Send(h, "POST", "/credentials", h.Settings.Management.AdminToken!, "{ \"UserGUID\": \"" + userGuid + "\", \"IsReadOnly\": true, \"Name\": \"ro\" }").ConfigureAwait(false);
                    Check.Equal(201, cred.Status, "create credential: " + cred.Body);
                    string token = JsonNode.Parse(cred.Body)!["BearerToken"]!.GetValue<string>();

                    Check.Equal(200, (await Send(h, "GET", "/instance", token, null).ConfigureAwait(false)).Status, "read allowed");
                    Check.Equal(403, (await Send(h, "POST", "/instance/drain", token, "").ConfigureAwait(false)).Status, "drain forbidden");
                    Check.Equal(403, (await Send(h, "POST", "/instance/undrain", token, "").ConfigureAwait(false)).Status, "undrain forbidden");
                    Check.Equal(InstanceStateEnum.Ready, h.Daemon!.Readiness.State, "still ready");
                }),
                Case(s, "DrainRefusedWhileShuttingDown", "Drain and undrain answer 409 once the instance is shutting down", st =>
                {
                    st.Shutdown.ReadinessGraceMs = 3000;
                }, async h =>
                {
                    Task stop = h.Daemon!.StopAsync();
                    await Task.Delay(200).ConfigureAwait(false);
                    V6Response r = await Mgmt(h, "POST", "/instance/undrain", true).ConfigureAwait(false);
                    Check.Equal(409, r.Status, "conflict: " + r.Body);
                    await stop.ConfigureAwait(false);
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Readiness and graceful shutdown (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string suiteId, string caseId, string name, Action<SwitchboardSettings>? configure, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(suiteId, caseId, name, 1, configure, body, enableManagement: true);
        }

        private static string SecondUrl(ProxyHarness h, string path)
        {
            return "http://127.0.0.1:" + h.Settings.Listeners.Http[1].Port + path;
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        private static async Task<V6Response> Send(string url, HttpMethod method)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(method, url))
            using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
            {
                return new V6Response
                {
                    Status = (int)resp.StatusCode,
                    Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false)
                };
            }
        }

        private static async Task<V6Response> Send(ProxyHarness h, string method, string path, string token, string? body)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl(Base + path)))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return new V6Response
                    {
                        Status = (int)resp.StatusCode,
                        Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false)
                    };
                }
            }
        }

        private static async Task<V6Response> Mgmt(ProxyHarness h, string method, string path, bool withToken)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl(Base + path)))
            {
                if (withToken) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + h.Settings.Management.AdminToken);
                if (method == "POST") req.Content = new StringContent("", Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return new V6Response
                    {
                        Status = (int)resp.StatusCode,
                        Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false)
                    };
                }
            }
        }

        #endregion
    }
}
