#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.Settings;

    /// <summary>
    /// v7 K1 (D24): <c>IO.EnableKeepAlive</c> defaults to true on HTTP listeners and the management listener, a
    /// settings file that sets it keeps its value, and draining and shutdown close keep-alive connections. Connection
    /// reuse is observed on raw sockets, one HTTP/1.1 request after another on the same connection.
    /// </summary>
    public static class V7KeepAliveSuites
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

        private const string UnitSuiteId = "V7Unit_KeepAlive";
        private const string IntSuiteId = "V7Int_KeepAlive";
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
                PolicyTestKit.Case(s, "Defaults", "HTTP listeners and the management listener default to keep-alive; a legacy Webserver section keeps Watson's value", () =>
                {
                    Check.True(new HttpListenerSettings().IO.EnableKeepAlive, "parameterless constructor");
                    HttpListenerSettings listener = new HttpListenerSettings("a", "127.0.0.1", 8000);
                    Check.True(listener.IO.EnableKeepAlive, "constructor with id");
                    WebserverSettings asBase = listener;
                    Check.True(ReferenceEquals(asBase.IO, listener.IO), "one IO object, seen through the base type too");

                    SwitchboardSettings settings = new SwitchboardSettings();
                    Check.True(settings.BuildManagementWebserverSettings().IO.EnableKeepAlive, "management listener");

                    SwitchboardSettings legacy = new SwitchboardSettings { Webserver = new WebserverSettings("127.0.0.1", 9100) };
                    legacy.ApplyLegacyWebserver();
                    Check.False(legacy.BuildManagementWebserverSettings().IO.EnableKeepAlive, "legacy Webserver section taken as written");
                }),
                PolicyTestKit.Case(s, "SettingsFileKeepsItsValue", "A listener without IO, or with an IO section that leaves EnableKeepAlive out, gets true; an explicit false or true is kept", () =>
                {
                    foreach (string serializer in new[] { "SerializationHelper", "System.Text.Json" })
                    {
                        List<HttpListenerSettings> http = Read(serializer,
                            "{ \"Listeners\": { \"Http\": ["
                            + "{ \"Id\": \"none\", \"Port\": 8001 },"
                            + "{ \"Id\": \"other\", \"Port\": 8002, \"IO\": { \"MaxRequests\": 2048 } },"
                            + "{ \"Id\": \"off\", \"Port\": 8003, \"IO\": { \"EnableKeepAlive\": false } },"
                            + "{ \"Id\": \"on\", \"Port\": 8004, \"IO\": { \"EnableKeepAlive\": true, \"ReadTimeoutMs\": 5000 } }"
                            + "] } }").Listeners.Http;
                        Check.Equal(4, http.Count, serializer + ": listeners read");
                        Check.True(http[0].IO.EnableKeepAlive, serializer + ": no IO section");
                        Check.True(http[1].IO.EnableKeepAlive, serializer + ": IO section without EnableKeepAlive");
                        Check.Equal(2048, http[1].IO.MaxRequests, serializer + ": the section's other fields applied");
                        Check.False(http[2].IO.EnableKeepAlive, serializer + ": explicit false kept");
                        Check.True(http[3].IO.EnableKeepAlive, serializer + ": explicit true kept");
                        Check.Equal(5000, http[3].IO.ReadTimeoutMs, serializer + ": read timeout applied");
                    }

                    SwitchboardSettings off = new SwitchboardSettings();
                    HttpListenerSettings optOut = new HttpListenerSettings("off", "127.0.0.1", 8000);
                    optOut.IO.EnableKeepAlive = false;
                    off.Listeners.Http.Add(optOut);
                    string json = IntegrationSupport.Json.SerializeJson(off, false);
                    Check.False(Read("SerializationHelper", json).Listeners.Http[0].IO.EnableKeepAlive, "false survives a round trip");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Keep-alive defaults (unit)", cases: cases);
        }

        private static SwitchboardSettings Read(string serializer, string json)
        {
            if (serializer == "SerializationHelper") return IntegrationSupport.Json.DeserializeJson<SwitchboardSettings>(json);
            return JsonSerializer.Deserialize<SwitchboardSettings>(json)!;
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(s, "ReuseByDefault", "With the default, gateway and management responses say keep-alive and the next request reuses the connection", null, async h =>
                {
                    using (KeepAliveConnection c = await KeepAliveConnection.OpenAsync(h.ProxyPort).ConfigureAwait(false))
                    {
                        for (int i = 1; i <= 3; i++)
                        {
                            KeepAliveResponse r = await c.GetAsync("/api/users").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "gateway request " + i);
                            Check.Equal("keep-alive", r.Connection, "gateway request " + i + " keeps the connection");
                        }
                        Check.Equal(3, h.Origins[0].RequestCount, "three requests reached the origin over one client connection");
                    }

                    using (KeepAliveConnection m = await KeepAliveConnection.OpenAsync(h.ManagementPort).ConfigureAwait(false))
                    {
                        KeepAliveResponse first = await m.GetAsync(Constants.LivenessPath).ConfigureAwait(false);
                        KeepAliveResponse second = await m.GetAsync(Constants.ReadinessPath).ConfigureAwait(false);
                        Check.Equal(200, first.Status, "management first request");
                        Check.Equal("keep-alive", first.Connection, "management keeps the connection");
                        Check.Equal(200, second.Status, "management second request on the same connection");
                    }
                }),
                Case(s, "FalseOptOutClosesConnection", "IO.EnableKeepAlive false on a listener answers with Connection: close and closes the connection (v6 behavior)", st =>
                {
                    st.Listeners.Http[0].IO.EnableKeepAlive = false;
                }, async h =>
                {
                    using (KeepAliveConnection c = await KeepAliveConnection.OpenAsync(h.ProxyPort).ConfigureAwait(false))
                    {
                        KeepAliveResponse r = await c.GetAsync("/api/users").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "served");
                        Check.Equal("close", r.Connection, "Connection: close");
                        Check.True(await c.WaitForCloseAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false), "server closed the connection");
                    }
                }),
                Case(s, "DrainClosesAfterNextResponse", "After POST /instance/drain, a keep-alive connection opened before the drain is answered with Connection: close and closed", null, async h =>
                {
                    using (KeepAliveConnection c = await KeepAliveConnection.OpenAsync(h.ProxyPort).ConfigureAwait(false))
                    {
                        KeepAliveResponse before = await c.GetAsync("/api/users").ConfigureAwait(false);
                        Check.Equal("keep-alive", before.Connection, "kept alive before the drain");

                        Check.Equal(200, await DrainAsync(h).ConfigureAwait(false), "drain");

                        KeepAliveResponse after = await c.GetAsync("/api/users").ConfigureAwait(false);
                        Check.Equal(200, after.Status, "traffic on the open connection is still served");
                        Check.Equal("close", after.Connection, "Connection: close once drained");
                        Check.True(await c.WaitForCloseAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false), "server closed the connection");
                    }

                    using (KeepAliveConnection probe = await KeepAliveConnection.OpenAsync(h.ProxyPort).ConfigureAwait(false))
                    {
                        KeepAliveResponse ready = await probe.GetAsync(Constants.ReadinessPath).ConfigureAwait(false);
                        Check.Equal(503, ready.Status, "readiness 503");
                        Check.Equal("close", ready.Connection, "readiness probes are closed too");
                    }
                }),
                Case(s, "ShutdownClosesIdleConnections", "Idle keep-alive connections (gateway and management, one opened before an instance drain) do not hold up StopAsync and are closed by it", st =>
                {
                    st.Shutdown.ReadinessGraceMs = 0;
                    st.Shutdown.DrainTimeoutMs = 20000;
                }, async h =>
                {
                    using (KeepAliveConnection gateway = await KeepAliveConnection.OpenAsync(h.ProxyPort).ConfigureAwait(false))
                    using (KeepAliveConnection management = await KeepAliveConnection.OpenAsync(h.ManagementPort).ConfigureAwait(false))
                    {
                        Check.Equal("keep-alive", (await gateway.GetAsync("/api/users").ConfigureAwait(false)).Connection, "gateway connection kept");
                        Check.Equal("keep-alive", (await management.GetAsync(Constants.LivenessPath).ConfigureAwait(false)).Connection, "management connection kept");

                        Check.Equal(200, await DrainAsync(h).ConfigureAwait(false), "drain");

                        Stopwatch sw = Stopwatch.StartNew();
                        await h.Daemon!.StopAsync().ConfigureAwait(false);
                        Check.True(sw.ElapsedMilliseconds < 10000, "StopAsync did not wait out the drain timeout for idle connections: " + sw.ElapsedMilliseconds + "ms");

                        Check.True(await gateway.WaitForCloseAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false), "idle gateway connection closed");
                        Check.True(await management.WaitForCloseAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false), "idle management connection closed");
                    }
                }),
                Case(s, "InFlightThenClosed", "A request in flight on a keep-alive connection when StopAsync starts completes with Connection: close, then the connection closes", st =>
                {
                    st.Shutdown.ReadinessGraceMs = 0;
                    st.Shutdown.DrainTimeoutMs = 20000;
                }, async h =>
                {
                    using (KeepAliveConnection c = await KeepAliveConnection.OpenAsync(h.ProxyPort).ConfigureAwait(false))
                    {
                        Check.Equal("keep-alive", (await c.GetAsync("/api/users").ConfigureAwait(false)).Connection, "kept alive");
                        h.Origins[0].ArtificialDelayMs = 2000;
                        await c.SendGetAsync("/api/users").ConfigureAwait(false);
                        await Task.Delay(500).ConfigureAwait(false);

                        Task stop = h.Daemon!.StopAsync();
                        KeepAliveResponse r = await c.ReadResponseAsync().ConfigureAwait(false);
                        Check.Equal(200, r.Status, "in-flight request completed");
                        Check.Equal("close", r.Connection, "Connection: close while shutting down");
                        await stop.ConfigureAwait(false);
                        Check.True(await c.WaitForCloseAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false), "connection closed after the response");
                    }
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Keep-alive, drain, and shutdown (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string suiteId, string caseId, string name, Action<SwitchboardSettings>? configure, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(suiteId, caseId, name, 1, configure, body, enableManagement: true);
        }

        private static async Task<int> DrainAsync(ProxyHarness h)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(System.Net.Http.HttpMethod.Post, h.ManagementUrl(Base + "/instance/drain")))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + h.Settings.Management.AdminToken);
                req.Content = new StringContent("", Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return (int)resp.StatusCode;
                }
            }
        }

        #endregion
    }
}
