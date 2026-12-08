#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 L4.4c: renaming a listener through <c>PUT /settings</c> (<c>ListenerRenames</c>) renames every stored
    /// reference to it (HTTP endpoints' <c>Listeners</c>, TCP endpoints' <c>Listener</c>) in one transaction, refuses
    /// with 409 when a settings-file endpoint names it, and <c>GET /listeners/{id}/references</c> previews the change.
    /// </summary>
    public static class V7ListenerRenameSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites (rename validation, and the driver rename on the selected database provider).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_ListenerRename";
        private const string IntSuiteId = "V7Int_ListenerRename";
        private const string Base = "/_sb/v1.0";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromSeconds(5),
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
                PolicyTestKit.Case(s, "ValidRenames", "A rename of an HTTP and a TCP listener, a case-only rename, and a no-op rename pass", () =>
                {
                    ListenersSettings current = Listeners(new[] { "rest", "admin" }, new[] { "resp" });
                    ListenersSettings incoming = Listeners(new[] { "api", "Admin" }, new[] { "redis" });
                    List<ListenerRename> renames = new List<ListenerRename>
                    {
                        new ListenerRename("rest", "api"),
                        new ListenerRename("admin", "Admin"),
                        new ListenerRename("resp", "redis")
                    };
                    Check.Equal(0, ListenerValidator.ValidateRenames(current, incoming, renames).Count, "valid");
                    Check.Equal(0, ListenerValidator.ValidateRenames(current, Listeners(new[] { "rest", "admin" }, new[] { "resp" }), new List<ListenerRename> { new ListenerRename("rest", "rest") }).Count, "no-op");
                    Check.Equal(0, ListenerValidator.ValidateRenames(current, null, new List<ListenerRename>()).Count, "none");
                }),
                PolicyTestKit.Case(s, "RenameRules", "Each rename problem has its own code, at the target's Id field when it exists", () =>
                {
                    ListenersSettings current = Listeners(new[] { "rest", "admin" }, new[] { "resp" });

                    CheckOnly(ListenerValidator.ValidateRenames(current, null, One("rest", "api")), ListenerValidator.CodeRenameWithoutListeners, "ListenerRenames");
                    CheckOnly(ListenerValidator.ValidateRenames(current, Listeners(new[] { "api", "admin" }, new[] { "resp" }), One("rest", "bad id")), ListenerValidator.CodeRenameInvalid, "ListenerRenames[0]");
                    CheckOnly(ListenerValidator.ValidateRenames(current, Listeners(new[] { "api", "admin" }, new[] { "resp" }), One("nope", "api")), ListenerValidator.CodeRenameUnknown, "Listeners.Http[0].Id");
                    CheckOnly(ListenerValidator.ValidateRenames(current, Listeners(new[] { "admin" }, new[] { "resp" }), One("rest", "api")), ListenerValidator.CodeRenameTargetMissing, "ListenerRenames[0]");
                    CheckOnly(ListenerValidator.ValidateRenames(current, Listeners(new[] { "rest", "api", "admin" }, new[] { "resp" }), One("rest", "api")), ListenerValidator.CodeRenameSourceKept, "Listeners.Http[1].Id");
                    CheckOnly(ListenerValidator.ValidateRenames(current, Listeners(new[] { "admin" }, new[] { "resp" }), One("rest", "admin")), ListenerValidator.CodeRenameTargetExists, "Listeners.Http[0].Id");
                    CheckOnly(ListenerValidator.ValidateRenames(current, Listeners(new[] { "admin" }, new[] { "resp", "api" }), One("rest", "api")), ListenerValidator.CodeRenameTypeChanged, "Listeners.Tcp[1].Id");

                    List<ListenerRename> twice = new List<ListenerRename> { new ListenerRename("rest", "api"), new ListenerRename("rest", "api2") };
                    CheckOnly(ListenerValidator.ValidateRenames(current, Listeners(new[] { "api", "api2", "admin" }, new[] { "resp" }), twice), ListenerValidator.CodeRenameDuplicate, "Listeners.Http[1].Id");
                }),
                PolicyTestKit.Case(s, "RenameModelJson", "ListenerRename trims and reads From and To without regard to case; the result reports its counts", () =>
                {
                    List<ListenerRename>? renames = System.Text.Json.JsonSerializer.Deserialize<List<ListenerRename>>(
                        "[{\"from\":\" rest \",\"TO\":\"api\"}]",
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    Check.Equal("rest", renames![0].From, "from trimmed");
                    Check.Equal("api", renames[0].To, "to");
                    ListenerRenameResult result = new ListenerRenameResult { From = "a", To = "b", Endpoints = new List<string> { "x", "y" }, TcpEndpoints = new List<string> { "t" } };
                    string json = System.Text.Json.JsonSerializer.Serialize(result);
                    Check.Contains(json, "\"EndpointsUpdated\":2", "endpoint count");
                    Check.Contains(json, "\"TcpEndpointsUpdated\":1", "TCP endpoint count");
                }),
                Db("DriverRename", "The driver renames HTTP endpoint lists (once, in order, without regard to case) and TCP endpoint listeners, and leaves others alone", async db =>
                {
                    await CreateEndpointAsync(db.Client, "e1", "rest", "admin");
                    await CreateEndpointAsync(db.Client, "e2", "REST");
                    await CreateEndpointAsync(db.Client, "e3", "admin");
                    await CreateEndpointAsync(db.Client, "e4");
                    await CreateEndpointAsync(db.Client, "e5", "rest", "api");
                    await CreateEndpointAsync(db.Client, "e6", "rest_x");
                    await db.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "t1", Listener = "rest", OriginServers = new List<string> { "o" } }));
                    await db.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "t2", Listener = "other", OriginServers = new List<string> { "o" } }));
                    DateTime before = DateTime.UtcNow.AddSeconds(-1);

                    List<ListenerRenameResult> results = await db.Driver.RenameListenerReferencesAsync(new List<ListenerRename> { new ListenerRename("rest", "api") });
                    Check.Equal(1, results.Count, "one result");
                    Check.Equal("e1,e2,e5", String.Join(",", results[0].Endpoints), "endpoints updated");
                    Check.Equal("t1", String.Join(",", results[0].TcpEndpoints), "TCP endpoints updated");

                    Check.Equal("api,admin", await ListenersOfAsync(db.Client, "e1"), "e1 renamed in place");
                    Check.Equal("api", await ListenersOfAsync(db.Client, "e2"), "e2 renamed without regard to case");
                    Check.Equal("admin", await ListenersOfAsync(db.Client, "e3"), "e3 untouched");
                    Check.Equal("", await ListenersOfAsync(db.Client, "e4"), "e4 untouched");
                    Check.Equal("api", await ListenersOfAsync(db.Client, "e5"), "e5 named once");
                    Check.Equal("rest_x", await ListenersOfAsync(db.Client, "e6"), "e6 untouched (LIKE wildcard escaped)");
                    TcpEndpointConfig? t1 = await db.Client.TcpEndpoints.GetByIdentifierAsync("t1");
                    Check.Equal("api", t1!.Listener, "t1 renamed");
                    Check.True(t1.ModifiedUtc.HasValue && t1.ModifiedUtc.Value >= before, "t1 modified time set");
                    Check.Equal("other", (await db.Client.TcpEndpoints.GetByIdentifierAsync("t2"))!.Listener, "t2 untouched");
                    ApiEndpointConfig? e1 = await db.Client.ApiEndpoints.GetByIdentifierAsync("e1");
                    Check.True(e1!.ModifiedUtc.HasValue && e1.ModifiedUtc.Value >= before, "e1 modified time set");
                }),
                Db("DriverRollback", "When the before-commit step throws, nothing is committed and the exception propagates", async db =>
                {
                    await CreateEndpointAsync(db.Client, "e1", "rest");
                    await db.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "t1", Listener = "rest", OriginServers = new List<string> { "o" } }));
                    bool ran = false;
                    bool threw = false;
                    try
                    {
                        await db.Driver.RenameListenerReferencesAsync(new List<ListenerRename> { new ListenerRename("rest", "api") }, () =>
                        {
                            ran = true;
                            throw new System.IO.IOException("settings file not writable");
                        });
                    }
                    catch (System.IO.IOException)
                    {
                        threw = true;
                    }
                    Check.True(ran && threw, "step ran and its exception propagated");
                    Check.Equal("rest", await ListenersOfAsync(db.Client, "e1"), "endpoint rolled back");
                    Check.Equal("rest", (await db.Client.TcpEndpoints.GetByIdentifierAsync("t1"))!.Listener, "TCP endpoint rolled back");

                    // The driver is usable afterwards and a later rename commits.
                    List<ListenerRenameResult> results = await db.Driver.RenameListenerReferencesAsync(new List<ListenerRename> { new ListenerRename("rest", "api") }, () => { });
                    Check.Equal(1, results[0].EndpointsUpdated, "committed");
                    Check.Equal("api", await ListenersOfAsync(db.Client, "e1"), "endpoint renamed");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Listener rename (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(s, "RenameUpdatesReferences", "GET /listeners/{id}/references previews a rename; PUT /settings with ListenerRenames renames the listener and every stored reference, and reports the counts", st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("public", "127.0.0.1", TestPorts.Next()));
                    st.Listeners.Tcp.Add(new TcpListenerSettings { Id = "resp", IpAddress = "127.0.0.1", Port = TestPorts.Next() });
                }, async h =>
                {
                    await SeedAsync(h, async client =>
                    {
                        await CreateEndpointAsync(client, "db-a", "public");
                        await CreateEndpointAsync(client, "db-b", "default", "PUBLIC");
                        await CreateEndpointAsync(client, "db-c", "default");
                        await client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "cache", Listener = "resp", OriginServers = new List<string> { "o" } }));
                    }).ConfigureAwait(false);

                    Resp preview = await SendRaw(h, "GET", Base + "/listeners/PUBLIC/references", null).ConfigureAwait(false);
                    Check.Equal(200, preview.Status, "preview: " + preview.Body);
                    JsonNode refs = JsonNode.Parse(preview.Body)!;
                    Check.Equal("public", refs["ListenerId"]!.GetValue<string>(), "configured Id");
                    Check.Equal("db-a,db-b", Join(refs["Endpoints"]), "endpoints naming it");
                    Check.Equal(0, refs["SettingsFileEndpoints"]!.AsArray().Count, "no settings-file endpoint");
                    Check.Equal(404, (await SendRaw(h, "GET", Base + "/listeners/nope/references", null).ConfigureAwait(false)).Status, "unknown listener");
                    Check.Equal(401, (await SendRaw(h, "GET", Base + "/listeners/public/references", null, withToken: false).ConfigureAwait(false)).Status, "no token");

                    JsonObject root = await GetSettingsAsync(h).ConfigureAwait(false);
                    root["Listeners"]!["Http"]![1]!["Id"] = "edge";
                    root["Listeners"]!["Tcp"]![0]!["Id"] = "redis";
                    root["ListenerRenames"] = new JsonArray
                    {
                        new JsonObject { ["From"] = "public", ["To"] = "edge" },
                        new JsonObject { ["From"] = "resp", ["To"] = "redis" }
                    };
                    Resp put = await SendRaw(h, "PUT", Base + "/settings", root.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "put: " + put.Body);
                    JsonArray results = JsonNode.Parse(put.Body)!["listenerRenames"]!.AsArray();
                    Check.Equal(2, results.Count, "two results");
                    Check.Equal("edge", results[0]!["To"]!.GetValue<string>(), "first rename");
                    Check.Equal(2, results[0]!["EndpointsUpdated"]!.GetValue<int>(), "endpoints updated");
                    Check.Equal(0, results[0]!["TcpEndpointsUpdated"]!.GetValue<int>(), "no TCP endpoint for an HTTP listener");
                    Check.Equal(1, results[1]!["TcpEndpointsUpdated"]!.GetValue<int>(), "TCP endpoint updated");

                    Check.True(h.Settings.Listeners.Http.Any(l => l.Id == "edge") && !h.Settings.Listeners.Http.Any(l => l.Id == "public"), "listener renamed");
                    await SeedAsync(h, async client =>
                    {
                        Check.Equal("edge", await ListenersOfAsync(client, "db-a"), "db-a");
                        Check.Equal("default,edge", await ListenersOfAsync(client, "db-b"), "db-b");
                        Check.Equal("default", await ListenersOfAsync(client, "db-c"), "db-c untouched");
                        Check.Equal("redis", (await client.TcpEndpoints.GetByIdentifierAsync("cache"))!.Listener, "TCP endpoint");
                    }).ConfigureAwait(false);

                    // A plain save afterwards has no listenerRenames.
                    JsonObject again = await GetSettingsAsync(h).ConfigureAwait(false);
                    Check.True(again["listenerRenames"] == null, "GET has no listenerRenames");
                    Resp plain = await SendRaw(h, "PUT", Base + "/settings", again.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, plain.Status, "plain put");
                    Check.True(JsonNode.Parse(plain.Body)!["listenerRenames"] == null, "no renames reported");
                }),
                Case(s, "RenameRefusedForSettingsFileEndpoint", "A settings-file endpoint naming the listener makes PUT /settings 409 with the endpoint named, and nothing changes", st =>
                {
                    st.Endpoints[0].Listeners = new List<string> { "default" };
                }, async h =>
                {
                    await SeedAsync(h, client => CreateEndpointAsync(client, "db-a", "default")).ConfigureAwait(false);

                    Resp preview = await SendRaw(h, "GET", Base + "/listeners/default/references", null).ConfigureAwait(false);
                    JsonNode refs = JsonNode.Parse(preview.Body)!;
                    Check.Equal("test-endpoint", Join(refs["SettingsFileEndpoints"]), "settings-file endpoint listed: " + preview.Body);
                    Check.Equal("db-a", Join(refs["Endpoints"]), "database endpoint listed");

                    JsonObject root = await GetSettingsAsync(h).ConfigureAwait(false);
                    root["Listeners"]!["Http"]![0]!["Id"] = "edge";
                    root["ListenerRenames"] = new JsonArray { new JsonObject { ["From"] = "default", ["To"] = "edge" } };
                    Resp put = await SendRaw(h, "PUT", Base + "/settings", root.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(409, put.Status, "refused: " + put.Body);
                    JsonNode body = JsonNode.Parse(put.Body)!;
                    Check.Equal("Conflict", body["Error"]!.GetValue<string>(), "error");
                    Check.Contains(body["Description"]!.GetValue<string>(), ListenerValidator.CodeRenameSettingsFileReference, "code in description");
                    Check.Contains(body["Description"]!.GetValue<string>(), "test-endpoint", "endpoint named");
                    Check.Equal(ListenerValidator.CodeRenameSettingsFileReference, body["Context"]![0]!["code"]!.GetValue<string>(), "code in context");

                    Check.Equal("default", h.Settings.Listeners.Http[0].Id, "listener unchanged");
                    await SeedAsync(h, async client => Check.Equal("default", await ListenersOfAsync(client, "db-a"), "database endpoint unchanged")).ConfigureAwait(false);
                }),
                Case(s, "RenameValidation", "PUT /settings rejects invalid renames with 400 and the issue at the field, and a rename without Listeners", null, async h =>
                {
                    JsonObject missing = await GetSettingsAsync(h).ConfigureAwait(false);
                    missing["ListenerRenames"] = new JsonArray { new JsonObject { ["From"] = "default", ["To"] = "edge" } };
                    List<JsonNode> issues = await RejectedAsync(h, missing).ConfigureAwait(false);
                    CheckIssue(issues, ListenerValidator.CodeRenameTargetMissing, "ListenerRenames[0]");

                    JsonObject noListeners = await GetSettingsAsync(h).ConfigureAwait(false);
                    noListeners.Remove("Listeners");
                    noListeners["ListenerRenames"] = new JsonArray { new JsonObject { ["From"] = "default", ["To"] = "edge" } };
                    issues = await RejectedAsync(h, noListeners).ConfigureAwait(false);
                    CheckIssue(issues, ListenerValidator.CodeRenameWithoutListeners, "ListenerRenames");

                    JsonObject malformed = await GetSettingsAsync(h).ConfigureAwait(false);
                    malformed["ListenerRenames"] = "default";
                    Resp bad = await SendRaw(h, "PUT", Base + "/settings", malformed.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(400, bad.Status, "malformed: " + bad.Body);
                    Check.Contains(bad.Body, "ListenerRenames", "names the property");
                    Check.Equal("default", h.Settings.Listeners.Http[0].Id, "nothing applied");
                }),
                Case(s, "RenameTcpEndpointConflict", "Renaming a TCP listener onto an Id another stored TCP endpoint already names is 409", st =>
                {
                    st.Listeners.Tcp.Add(new TcpListenerSettings { Id = "resp", IpAddress = "127.0.0.1", Port = TestPorts.Next() });
                }, async h =>
                {
                    await SeedAsync(h, async client =>
                    {
                        await client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "cache", Listener = "resp", OriginServers = new List<string> { "o" } }));
                        await client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "stale", Listener = "redis", OriginServers = new List<string> { "o" } }));
                    }).ConfigureAwait(false);

                    JsonObject root = await GetSettingsAsync(h).ConfigureAwait(false);
                    root["Listeners"]!["Tcp"]![0]!["Id"] = "redis";
                    root["ListenerRenames"] = new JsonArray { new JsonObject { ["From"] = "resp", ["To"] = "redis" } };
                    Resp put = await SendRaw(h, "PUT", Base + "/settings", root.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(409, put.Status, "refused: " + put.Body);
                    Check.Contains(put.Body, ListenerValidator.CodeRenameTcpEndpointConflict, "code");
                    Check.Contains(put.Body, "stale", "names the holder");
                    Check.Equal("resp", h.Settings.Listeners.Tcp[0].Id, "listener unchanged");
                }),
                Case(s, "KeepAliveSaved", "PUT /settings stores a listener's IO.EnableKeepAlive as sent (the listener form's keep-alive switch)", null, async h =>
                {
                    JsonObject root = await GetSettingsAsync(h).ConfigureAwait(false);
                    Check.True(root["Listeners"]!["Http"]![0]!["IO"]!["EnableKeepAlive"]!.GetValue<bool>(), "default true");
                    root["Listeners"]!["Http"]![0]!["IO"]!["EnableKeepAlive"] = false;
                    Resp put = await SendRaw(h, "PUT", Base + "/settings", root.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "put: " + put.Body);
                    Check.False(h.Settings.Listeners.Http[0].IO.EnableKeepAlive, "stored false");
                    Check.False(JsonNode.Parse(put.Body)!["Listeners"]!["Http"]![0]!["IO"]!["EnableKeepAlive"]!.GetValue<bool>(), "returned false");
                }),
                Case(s, "RenameKeepsMaskedPassword", "A renamed listener keeps its stored certificate password when the mask is sent back", st =>
                {
                    HttpListenerSettings tls = new HttpListenerSettings("tls-old", "127.0.0.1", TestPorts.Next());
                    tls.Ssl.PfxCertificatePassword = "listener-pfx-secret";
                    st.Listeners.Http.Add(tls);
                }, async h =>
                {
                    JsonObject root = await GetSettingsAsync(h).ConfigureAwait(false);
                    Check.Equal("********", root["Listeners"]!["Http"]![1]!["Ssl"]!["PfxCertificatePassword"]!.GetValue<string>(), "masked");
                    root["Listeners"]!["Http"]![1]!["Id"] = "tls-new";
                    root["ListenerRenames"] = new JsonArray { new JsonObject { ["From"] = "tls-old", ["To"] = "tls-new" } };
                    Resp put = await SendRaw(h, "PUT", Base + "/settings", root.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "put: " + put.Body);
                    Check.Equal("listener-pfx-secret", h.Settings.Listeners.Http.Single(l => l.Id == "tls-new").Ssl.PfxCertificatePassword, "password kept");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Listener rename (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static ListenersSettings Listeners(string[] http, string[] tcp)
        {
            ListenersSettings listeners = new ListenersSettings();
            int port = 20000;
            foreach (string id in http) listeners.Http.Add(new HttpListenerSettings(id, "127.0.0.1", port++));
            foreach (string id in tcp) listeners.Tcp.Add(new TcpListenerSettings { Id = id, IpAddress = "127.0.0.1", Port = port++ });
            return listeners;
        }

        private static List<ListenerRename> One(string from, string to)
        {
            return new List<ListenerRename> { new ListenerRename(from, to) };
        }

        private static void CheckOnly(List<ListenerValidationIssue> issues, string code, string field)
        {
            Check.Equal(1, issues.Count, code + ": " + String.Join(" | ", issues.Select(i => i.Code + "@" + i.Field + " " + i.Message)));
            Check.Equal(code, issues[0].Code, "code");
            Check.Equal(field, issues[0].Field, code + " field");
        }

        private static async Task CreateEndpointAsync(SwitchboardClient client, string id, params string[] listeners)
        {
            ApiEndpointConfig e = new ApiEndpointConfig(id) { Name = id, LoadBalancingMode = "RoundRobin", Listeners = listeners.ToList() };
            await client.ApiEndpoints.CreateAsync(e).ConfigureAwait(false);
        }

        private static async Task<string> ListenersOfAsync(SwitchboardClient client, string id)
        {
            ApiEndpointConfig? e = await client.ApiEndpoints.GetByIdentifierAsync(id).ConfigureAwait(false);
            Check.True(e != null, "endpoint " + id + " exists");
            return String.Join(",", e!.Listeners);
        }

        private static string Join(JsonNode? array)
        {
            return String.Join(",", (array as JsonArray ?? new JsonArray()).Select(n => n!.GetValue<string>()));
        }

        // Work on the harness's database through a second driver.
        private static async Task SeedAsync(ProxyHarness h, Func<SwitchboardClient, Task> body)
        {
            IDatabaseDriver driver = await h.Database.OpenDriverAsync().ConfigureAwait(false);
            try
            {
                SwitchboardClient client = new SwitchboardClient(driver);
                await body(client).ConfigureAwait(false);
            }
            finally
            {
                await driver.DisposeAsync().ConfigureAwait(false);
            }
        }

        private static TestCaseDescriptor Db(string caseId, string displayName, Func<TempDatabase, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: UnitSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await body(db).ConfigureAwait(false);
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                });
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string name, Action<SwitchboardSettings>? configure, Func<ProxyHarness, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, async ct =>
            {
                ProxyHarness h = new ProxyHarness(V6IntKit.Names(1), enableManagement: true, configure: st =>
                {
                    foreach (OriginServer o in st.Origins)
                    {
                        o.HealthyThreshold = 1;
                        o.MaxFailures = 0;
                    }
                    configure?.Invoke(st);
                });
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

        private static async Task<JsonObject> GetSettingsAsync(ProxyHarness h)
        {
            Resp get = await SendRaw(h, "GET", Base + "/settings", null).ConfigureAwait(false);
            Check.Equal(200, get.Status, "get settings: " + get.Body);
            return JsonNode.Parse(get.Body)!.AsObject();
        }

        private static async Task<List<JsonNode>> RejectedAsync(ProxyHarness h, JsonObject root)
        {
            Resp put = await SendRaw(h, "PUT", Base + "/settings", root.ToJsonString()).ConfigureAwait(false);
            Check.Equal(400, put.Status, "rejected: " + put.Body);
            JsonArray? context = JsonNode.Parse(put.Body)!["Context"] as JsonArray;
            Check.True(context != null, "issues in Context: " + put.Body);
            return context!.Where(n => n != null).Select(n => n!).ToList();
        }

        private static void CheckIssue(List<JsonNode> issues, string code, string field)
        {
            bool found = issues.Any(i => i["code"]?.GetValue<string>() == code && i["field"]?.GetValue<string>() == field);
            Check.True(found, code + " at " + field + " in " + String.Join(" | ", issues.Select(i => i.ToJsonString())));
        }

        private static async Task<Resp> SendRaw(ProxyHarness h, string method, string path, string? body, bool withToken = true)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl(path)))
            {
                if (withToken) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + h.Settings.Management.AdminToken);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return new Resp
                    {
                        Status = (int)resp.StatusCode,
                        Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false)
                    };
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Resp
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";
        }

        #endregion
    }
}
