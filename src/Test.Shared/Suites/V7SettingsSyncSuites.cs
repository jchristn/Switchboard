#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// The settings file is the source of truth for the stored copy of every resource it defines
    /// (<c>SettingsImportService</c>): a change in the file reaches the stored copy at the next start, drain state
    /// survives, a resource removed from the file becomes an API-managed resource with a warning, and instances
    /// sharing a database with different settings files log the divergence. Unit coverage is in the
    /// <c>SettingsImport</c> suite.
    /// </summary>
    public static class V7SettingsSyncSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string IntSuiteId = "V7Int_SettingsSync";
        private const string Base = "/_sb/v1.0";
        private const string TcpEndpointId = "file-tcp";

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(s, "RestartRefreshesStoredCopy", "After a settings file change and a restart, the API shows the new endpoint, rewrite, origin, and TCP endpoint values; the origin's drain state survives", async ct =>
                {
                    await WithDatabaseAsync(async (db, logDir) =>
                    {
                        using (ProxyHarness a = Instance(db, null, 0, "/x", "o1", 5000))
                        {
                            await a.StartAsync(ct).ConfigureAwait(false);
                            Check.Equal(0, (await GetEndpointAsync(a, "ep").ConfigureAwait(false))["MaxRetries"]!.GetValue<int>(), "MaxRetries before");
                            V6IntKit.Status(200, await Mgmt(a, HttpMethod.Post, "/origins/o1/drain", null).ConfigureAwait(false), "drain");
                        }

                        using (ProxyHarness b = Instance(db, logDir, 1, "/y", "o1 renamed", 1500))
                        {
                            await b.StartAsync(ct).ConfigureAwait(false);
                            JsonObject ep = await GetEndpointAsync(b, "ep").ConfigureAwait(false);
                            Check.Equal(1, ep["MaxRetries"]!.GetValue<int>(), "MaxRetries after the restart");
                            Check.Equal("SettingsFile", ep["Source"]!.GetValue<string>(), "still a settings-file endpoint");

                            V6Response rewrites = await Mgmt(b, HttpMethod.Post, "/rewrites/enumerate", "{}").ConfigureAwait(false);
                            V6IntKit.Status(200, rewrites, "rewrites");
                            List<JsonNode> mine = JsonNode.Parse(rewrites.Body)!["Objects"]!.AsArray()
                                .Where(r => r!["EndpointIdentifier"]?.GetValue<string>() == "ep").Select(r => r!).ToList();
                            Check.Equal(1, mine.Count, "one rewrite");
                            Check.Equal("/y", mine[0]["TargetPattern"]!.GetValue<string>(), "rewrite target after the restart");

                            V6Response origin = await Mgmt(b, HttpMethod.Get, "/origins/" + DeterministicGuid.FromString("o1"), null).ConfigureAwait(false);
                            V6IntKit.Status(200, origin, "origin");
                            JsonNode o = JsonNode.Parse(origin.Body)!;
                            Check.Equal("o1 renamed", o["Name"]!.GetValue<string>(), "origin name after the restart");
                            Check.True(o["Draining"]!.GetValue<bool>(), "drain state survives the refresh");
                            Check.Equal(b.Settings.Origins.First(x => x.Identifier == "o1").Port, o["Port"]!.GetValue<int>(), "port of this instance's file");

                            V6Response tcp = await Mgmt(b, HttpMethod.Get, "/tcp-endpoints/" + TcpEndpointId, null).ConfigureAwait(false);
                            V6IntKit.Status(200, tcp, "TCP endpoint");
                            Check.Equal(1500, JsonNode.Parse(tcp.Body)!["ConnectTimeoutMs"]!.GetValue<int>(), "TCP connect timeout after the restart");
                        }

                        string log = ReadLog(logDir);
                        Check.Contains(log, "endpoint 'ep' differed from this instance's settings file", "update logged");
                        Check.Contains(log, "MaxRetries", "changed field named");
                    }).ConfigureAwait(false);
                }),

                new TestCaseDescriptor(s, "RemovedResourceEditable", "An endpoint removed from the settings file is kept, logged as a warning, and can then be updated and deleted through the API", async ct =>
                {
                    await WithDatabaseAsync(async (db, logDir) =>
                    {
                        using (ProxyHarness a = Instance(db, null, 0, "/x", "o1", 5000, extraEndpoint: true))
                        {
                            await a.StartAsync(ct).ConfigureAwait(false);
                            JsonObject old = await GetEndpointAsync(a, "ep-old").ConfigureAwait(false);
                            old["Name"] = "renamed through the API";
                            V6IntKit.Status(409, await Mgmt(a, HttpMethod.Put, "/endpoints/" + DeterministicGuid.FromString("ep-old"), old.ToJsonString()).ConfigureAwait(false), "refused while in the file");
                        }

                        using (ProxyHarness b = Instance(db, logDir, 0, "/x", "o1", 5000))
                        {
                            await b.StartAsync(ct).ConfigureAwait(false);
                            JsonObject old = await GetEndpointAsync(b, "ep-old").ConfigureAwait(false);
                            Check.Equal("Database", old["Source"]!.GetValue<string>(), "now API-managed");
                            old["Name"] = "renamed through the API";
                            string url = "/endpoints/" + DeterministicGuid.FromString("ep-old");
                            V6IntKit.Status(200, await Mgmt(b, HttpMethod.Put, url, old.ToJsonString()).ConfigureAwait(false), "update");
                            Check.Equal("renamed through the API", (await GetEndpointAsync(b, "ep-old").ConfigureAwait(false))["Name"]!.GetValue<string>(), "updated");
                            V6Response deleted = await Mgmt(b, HttpMethod.Delete, url, null).ConfigureAwait(false);
                            Check.True(deleted.Status == 200 || deleted.Status == 204, "delete: " + deleted);
                            V6IntKit.Status(404, await Mgmt(b, HttpMethod.Get, url, null).ConfigureAwait(false), "gone");
                        }

                        Check.Contains(ReadLog(logDir), "endpoint 'ep-old' is no longer in this instance's settings file", "warning names the endpoint");
                    }).ConfigureAwait(false);
                }),

                new TestCaseDescriptor(s, "TwoInstancesDivergence", "Two instances with different settings files on one database: the last to start sets the stored copy and logs the differing fields; each runtime follows its own file", async ct =>
                {
                    await WithDatabaseAsync(async (db, logDir) =>
                    {
                        using (ProxyHarness a = Instance(db, null, 0, "/x", "o1", 5000))
                        {
                            await a.StartAsync(ct).ConfigureAwait(false);
                            using (ProxyHarness b = Instance(db, logDir, 2, "/x", "o1", 5000, tcp: false))
                            {
                                await b.StartAsync(ct).ConfigureAwait(false);
                                Check.Equal(2, (await GetEndpointAsync(a, "ep").ConfigureAwait(false))["MaxRetries"]!.GetValue<int>(), "stored copy from the last instance to start");
                                Check.Equal(0, a.Settings.Endpoints.First(e => e.Identifier == "ep").MaxRetries, "first instance runs its own file");
                                Check.Equal(2, b.Settings.Endpoints.First(e => e.Identifier == "ep").MaxRetries, "second instance runs its own file");
                            }
                        }

                        string log = ReadLog(logDir);
                        string? line = log.Split('\n').FirstOrDefault(l => l.Contains("endpoint 'ep' differed from this instance's settings file"));
                        Check.True(line != null, "divergence logged: " + log);
                        Check.Contains(line!, "MaxRetries", "names the field");
                        Check.False(line!.Contains(": 2") || line.Contains("= 2"), "no values");
                    }).ConfigureAwait(false);
                })
            };

            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Settings file sync (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        // A database shared by the case's instances and a directory for the last instance's log; both are removed after.
        private static async Task WithDatabaseAsync(Func<TestDatabaseLease, string, Task> body)
        {
            string logDir = Path.Combine(Path.GetTempPath(), "sbsync_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(logDir);
            TestDatabaseLease db = await TestDatabaseLease.CreateAsync().ConfigureAwait(false);
            try
            {
                await body(db, logDir).ConfigureAwait(false);
            }
            finally
            {
                TestDatabaseLease.ClearPools();
                db.Dispose();
                try { Directory.Delete(logDir, true); } catch (IOException) { }
            }
        }

        // One instance with management, origin o1, endpoint "ep" (GET /api/x, rewrite to rewriteTarget, MaxRetries), and
        // optionally an endpoint "ep-old" and a TCP endpoint (with its listener and a TCP origin on o1's port). With
        // logDir, warnings are written to a file there.
        private static ProxyHarness Instance(TestDatabaseLease db, string? logDir, int maxRetries, string rewriteTarget, string originName, int tcpConnectTimeoutMs, bool extraEndpoint = false, bool tcp = true)
        {
            return new ProxyHarness(V6IntKit.Names(1), enableManagement: true, configure: settings =>
            {
                if (logDir != null)
                {
                    settings.Logging.MinimumSeverity = 2;
                    settings.Logging.LogDirectory = logDir + Path.DirectorySeparatorChar;
                    settings.Logging.LogFilename = "sb.log";
                }

                OriginServer o1 = settings.Origins.First();
                o1.Name = originName;
                o1.HealthyThreshold = 1;

                ApiEndpoint ep = V6IntKit.Endpoint("ep", "o1", "/api/x");
                ep.MaxRetries = maxRetries;
                ep.RewriteUrls["GET"] = new Dictionary<string, string> { { "/api/x", rewriteTarget } };
                settings.Endpoints.Clear();
                settings.Endpoints.Add(ep);
                if (extraEndpoint) settings.Endpoints.Add(V6IntKit.Endpoint("ep-old", "o1", "/api/old"));

                if (tcp)
                {
                    settings.Origins.Add(new OriginServer { Identifier = "file-tcp-origin", Hostname = "127.0.0.1", Port = o1.Port, Type = OriginTypeEnum.Tcp, HealthCheckIntervalMs = 1000, HealthyThreshold = 1 });
                    settings.Listeners.Tcp.Add(new TcpListenerSettings { Id = "file-tcp-listener", IpAddress = "127.0.0.1", Port = TestPorts.Next() });
                    settings.TcpEndpoints.Add(new TcpEndpoint { Identifier = TcpEndpointId, Listener = "file-tcp-listener", OriginServers = new List<string> { "file-tcp-origin" }, ConnectTimeoutMs = tcpConnectTimeoutMs });
                }
            }, database: db);
        }

        private static async Task<JsonObject> GetEndpointAsync(ProxyHarness h, string identifier)
        {
            V6Response resp = await Mgmt(h, HttpMethod.Get, "/endpoints/" + DeterministicGuid.FromString(identifier), null).ConfigureAwait(false);
            V6IntKit.Status(200, resp, "get endpoint " + identifier);
            return JsonNode.Parse(resp.Body)!.AsObject();
        }

        // The daemon writes its log to sb.log.yyyyMMdd; read once the instance is disposed.
        private static string ReadLog(string logDir)
        {
            return String.Join("\n", Directory.GetFiles(logDir, "sb.log*").OrderBy(f => f, StringComparer.Ordinal).Select(File.ReadAllText));
        }

        private static Task<V6Response> Mgmt(ProxyHarness h, HttpMethod method, string path, object? body)
        {
            string? payload = body == null ? null : body as string ?? JsonSerializer.Serialize(body, body.GetType());
            return V6IntKit.SendUrlAsync(h.ManagementUrl(Base + path), method, null, payload, "Authorization", "Bearer " + h.Settings.Management.AdminToken);
        }

        #endregion
    }
}
