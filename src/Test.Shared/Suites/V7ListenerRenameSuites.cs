#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 L4.4c: renaming a listener through <c>PUT /settings</c> (<c>ListenerRenames</c>) renames every stored
    /// reference to it (HTTP endpoints' <c>Listeners</c>, TCP endpoints' <c>Listener</c>) in one transaction and the
    /// settings file's own endpoints in the same write, refuses with 409 when a settings-file endpoint names it and there
    /// is no settings file to rename it in, and <c>GET /listeners/{id}/references</c> previews the change.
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
                PolicyTestKit.Case(s, "AliasMap", "A running listener answers to the Id it was renamed to: chained renames follow, a swap applies at once, a rename back removes the alias", () =>
                {
                    ListenerAliasMap map = new ListenerAliasMap();
                    Check.True(map.AliasFor("rest") == null, "no alias at first");
                    Check.True(map.Answers("rest", "REST"), "own Id, any case");
                    map.Apply(One("rest", "api"));
                    Check.Equal("api", map.AliasFor("REST"), "renamed");
                    Check.True(map.Answers("rest", "API") && map.Answers("rest", "rest"), "answers to both");
                    map.Apply(One("api", "edge"));
                    Check.Equal("edge", map.AliasFor("rest"), "a second rename follows the first");
                    Check.False(map.Answers("rest", "api"), "the intermediate Id is gone");
                    map.Apply(new List<ListenerRename> { new ListenerRename("edge", "s3"), new ListenerRename("s3", "edge") });
                    Check.Equal("s3", map.AliasFor("rest"), "swap: rest's current Id edge becomes s3");
                    Check.Equal("edge", map.AliasFor("s3"), "swap: the running s3 becomes edge");
                    map.Apply(One("s3", "rest"));
                    Check.True(map.AliasFor("rest") == null, "renamed back: no alias");
                    Check.Equal(1, map.Count, "only s3 is still renamed");
                    map.Apply(null);
                    Check.Equal(1, map.Count, "null does nothing");
                }),
                PolicyTestKit.Case(s, "AliasRunningId", "The running listener a configured Id refers to: the one renamed to it, itself when not renamed, none when renamed away", () =>
                {
                    ListenerAliasMap map = new ListenerAliasMap();
                    Check.Equal("rest", map.RunningIdFor("rest"), "no rename: itself");
                    map.Apply(One("rest", "api"));
                    Check.Equal("rest", map.RunningIdFor("api"), "renamed to api");
                    Check.Equal("rest", map.RunningIdFor("API"), "without regard to case");
                    Check.True(map.RunningIdFor("rest") == null, "renamed away");
                    Check.Equal("other", map.RunningIdFor("other"), "another listener: itself");
                    Check.True(map.RunningIdFor(null) == null, "null");
                }),
                PolicyTestKit.Case(s, "DescribeRenamed", "A renamed listener is described through the running listener it was renamed from, with RenamedFrom, the endpoints that name either Id, and keep-alive", () =>
                {
                    SwitchboardSettings st = new SwitchboardSettings();
                    HttpListenerSettings edge = new HttpListenerSettings("edge", "127.0.0.1", 8000);
                    edge.IO.EnableKeepAlive = false;
                    st.Listeners.Http.Add(edge);
                    st.Listeners.Http.Add(new HttpListenerSettings("admin", "127.0.0.1", 8001));
                    st.Listeners.Tcp.Add(new TcpListenerSettings { Id = "redis", IpAddress = "127.0.0.1", Port = 6379, KeepAlive = false });
                    st.Endpoints.Add(new ApiEndpoint { Identifier = "old-name", Listeners = new List<string> { "public" } });
                    st.Endpoints.Add(new ApiEndpoint { Identifier = "new-name", Listeners = new List<string> { "edge" } });
                    st.Endpoints.Add(new ApiEndpoint { Identifier = "admin-only", Listeners = new List<string> { "admin" } });

                    ListenerAliasMap aliases = new ListenerAliasMap();
                    aliases.Apply(new List<ListenerRename> { new ListenerRename("public", "edge"), new ListenerRename("resp", "redis") });
                    DrainableRegistry registry = new DrainableRegistry();
                    registry.Register(new FakeListenerHost("resp") { Bound = true, Active = 2, Endpoints = 1 });

                    List<ListenerInfo> list = ManagementService.DescribeListeners(st, null, registry, aliases);
                    ListenerInfo http = list.Single(l => l.Id == "edge");
                    Check.Equal("public", http.RenamedFrom, "renamed from");
                    Check.Equal("old-name,new-name", String.Join(",", http.Endpoints), "endpoints naming either Id");
                    Check.False(http.KeepAlive, "keep-alive off");
                    ListenerInfo admin = list.Single(l => l.Id == "admin");
                    Check.True(admin.RenamedFrom == null, "not renamed");
                    Check.True(admin.KeepAlive, "keep-alive on by default");
                    ListenerInfo tcp = list.Single(l => l.Id == "redis");
                    Check.Equal("resp", tcp.RenamedFrom, "TCP renamed from");
                    Check.True(tcp.Bound, "bound through the running host");
                    Check.Equal(2, tcp.InFlight, "connections of the running host");
                    Check.False(tcp.KeepAlive, "TCP keepalive off");

                    List<ListenerInfo> plain = ManagementService.DescribeListeners(st, null, registry);
                    Check.False(plain.Single(l => l.Id == "redis").Bound, "without the alias map the new Id has no host");
                    string json = System.Text.Json.JsonSerializer.Serialize(http);
                    Check.Contains(json, "\"RenamedFrom\":\"public\"", "RenamedFrom serialized");
                    Check.Contains(json, "\"KeepAlive\":false", "KeepAlive serialized");
                }),
                PolicyTestKit.Case(s, "ComposeSettingsFile", "A settings save takes Origins, Endpoints, TcpEndpoints, and BlockedHeaders from the file as it is, and renames the references inside them", () =>
                {
                    string file = "{\n"
                        + "  \"Logging\": { \"MinimumSeverity\": 1 },\n"
                        + "  \"origins\": [ { \"Identifier\": \"file-o\", \"Hostname\": \"a.example\", \"Port\": 81 } ],\n"
                        + "  \"Endpoints\": [\n"
                        + "    { \"Identifier\": \"file-ep\", \"Listeners\": [ \"Public\", \"admin\", \"EDGE\" ] },\n"
                        + "    { \"Identifier\": \"admin-ep\", \"Listeners\": [ \"admin\" ] },\n"
                        + "    { \"Identifier\": \"all-ep\" }\n"
                        + "  ],\n"
                        + "  \"TcpEndpoints\": [ { \"Identifier\": \"file-tcp\", \"Listener\": \"RESP\", \"OriginServers\": [ \"t\" ] } ]\n"
                        + "}";

                    SwitchboardSettings live = new SwitchboardSettings();
                    live.Logging.MinimumSeverity = 3;
                    live.Origins.Add(new OriginServer { Identifier = "file-o", Hostname = "a.example", Port = 81 });
                    live.Origins.Add(new OriginServer { Identifier = "db-o", Hostname = "b.example", Port = 82 });
                    live.Endpoints.Add(new ApiEndpoint { Identifier = "db-ep", Listeners = new List<string> { "public" } });
                    live.TcpEndpoints.Add(new TcpEndpoint { Identifier = "db-tcp", Listener = "resp", OriginServers = new List<string> { "t" } });
                    live.BlockedHeaders.Add("x-db-header");
                    string settingsJson = new SerializationHelper.Serializer().SerializeJson(live, true);

                    string composed = SettingsFileComposer.Compose(settingsJson, file, new List<ListenerRename> { new ListenerRename("public", "edge"), new ListenerRename("resp", "redis") });
                    JsonObject root = JsonNode.Parse(composed)!.AsObject();
                    Check.Equal(3, root["Logging"]!["MinimumSeverity"]!.GetValue<int>(), "owned section from the live settings");
                    Check.Equal("file-o", String.Join(",", root["Origins"]!.AsArray().Select(o => o!["Identifier"]!.GetValue<string>())), "origins as in the file");
                    Check.Equal("a.example", root["Origins"]![0]!["Hostname"]!.GetValue<string>(), "origin fields as in the file");
                    Check.False(root.Any(p => p.Key == "origins"), "one origins section");
                    JsonArray endpoints = root["Endpoints"]!.AsArray();
                    Check.Equal(3, endpoints.Count, "the file's endpoints only");
                    Check.Equal("edge,admin", Join(endpoints[0]!["Listeners"]), "renamed once, in place, without regard to case");
                    Check.Equal("admin", Join(endpoints[1]!["Listeners"]), "other listener untouched");
                    Check.True(endpoints[2]!["Listeners"] == null, "no list stays no list");
                    Check.Equal("redis", root["TcpEndpoints"]![0]!["Listener"]!.GetValue<string>(), "TCP endpoint renamed");
                    Check.True(root["BlockedHeaders"] == null, "the file has no BlockedHeaders, so none is written");
                    Check.False(composed.Contains("db-o") || composed.Contains("db-ep") || composed.Contains("db-tcp") || composed.Contains("x-db-header"), "no database resource written");

                    string unchanged = SettingsFileComposer.Compose(settingsJson, file, null);
                    Check.Equal("public,admin,edge", Join(JsonNode.Parse(unchanged)!["Endpoints"]![0]!["Listeners"]).ToLowerInvariant(), "no renames: the file's lists as they were");

                    bool threw = false;
                    try { SettingsFileComposer.Compose(settingsJson, "[ 1 ]", null); }
                    catch (System.Text.Json.JsonException) { threw = true; }
                    Check.True(threw, "a settings file that is not a JSON object is not overwritten");
                }),
                PolicyTestKit.Case(s, "AliasMatchesRoutes", "Route matching serves an endpoint that names the request's listener or the Id it was renamed to", () =>
                {
                    ApiEndpoint renamed = V6IntKit.Endpoint("renamed", "o1", "/a");
                    renamed.Listeners = new List<string> { "edge" };
                    ApiEndpoint old = V6IntKit.Endpoint("old", "o1", "/b");
                    old.Listeners = new List<string> { "public" };
                    List<ApiEndpoint> eps = new List<ApiEndpoint> { renamed, old };
                    RequestFacts facts = PolicyTestKit.Facts();
                    facts.ListenerId = "public";
                    Check.True(RouteMatcher.FindEndpoint(eps, "GET", "/a", facts) == null, "no alias: the new Id is not served");
                    facts.ListenerAlias = "edge";
                    Check.Equal("renamed", RouteMatcher.FindEndpoint(eps, "GET", "/a", facts)?.Endpoint.Identifier, "the new Id is served");
                    Check.Equal("old", RouteMatcher.FindEndpoint(eps, "GET", "/b", facts)?.Endpoint.Identifier, "the running Id still is");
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
                Case(s, "RenameRefusedForSettingsFileEndpoint", "Without a settings file on disk (settings given in code), a settings-file endpoint naming the listener makes PUT /settings 409 with the endpoint named, the preview says so, and nothing changes", st =>
                {
                    st.Endpoints[0].Listeners = new List<string> { "default" };
                }, async h =>
                {
                    await SeedAsync(h, client => CreateEndpointAsync(client, "db-a", "default")).ConfigureAwait(false);

                    Resp preview = await SendRaw(h, "GET", Base + "/listeners/default/references", null).ConfigureAwait(false);
                    JsonNode refs = JsonNode.Parse(preview.Body)!;
                    Check.Equal("test-endpoint", Join(refs["SettingsFileEndpoints"]), "settings-file endpoint listed: " + preview.Body);
                    Check.Equal("db-a", Join(refs["Endpoints"]), "database endpoint listed");
                    Check.Contains(Join(refs["RenameConflicts"]), ListenerValidator.CodeRenameSettingsFileReference, "preview names the refusal");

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
                    Resp preview = await SendRaw(h, "GET", Base + "/listeners/resp/references?to=redis", null).ConfigureAwait(false);
                    Check.Contains(Join(JsonNode.Parse(preview.Body)!["RenameConflicts"]), ListenerValidator.CodeRenameTcpEndpointConflict, "preview with ?to= names the conflict");
                    Resp noTarget = await SendRaw(h, "GET", Base + "/listeners/resp/references", null).ConfigureAwait(false);
                    Check.Equal(0, JsonNode.Parse(noTarget.Body)!["RenameConflicts"]!.AsArray().Count, "without ?to= the conflict is not checked");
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
                }),
                new TestCaseDescriptor(s, "RenameKeepsServing", "Right after a rename, and after the endpoints reload with the new Ids, the running listeners still serve the renamed HTTP endpoint and relay the renamed TCP endpoint", RenameKeepsServingAsync),
                new TestCaseDescriptor(s, "RenameReachesSettingsFile", "With a settings file, renaming a listener a settings-file endpoint and a database endpoint name updates both (the file's endpoint in the same write); after a restart both serve on the new name", RenameReachesSettingsFileAsync)
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Listener rename (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static async Task RenameKeepsServingAsync(CancellationToken ct)
        {
            using (TcpTestOrigin tcpOrigin = new TcpTestOrigin(IPAddress.Loopback))
            {
                int publicPort = TestPorts.Next();
                ProxyHarness h = new ProxyHarness(V6IntKit.Names(1), enableManagement: true, configure: st =>
                {
                    foreach (OriginServer o in st.Origins)
                    {
                        o.HealthyThreshold = 1;
                        o.MaxFailures = 0;
                    }
                    st.Origins.Add(new OriginServer
                    {
                        Identifier = "tcp-o",
                        Name = "tcp-o",
                        Hostname = tcpOrigin.Address.ToString(),
                        Port = tcpOrigin.Port,
                        Type = OriginTypeEnum.Tcp,
                        HealthCheckIntervalMs = 1000,
                        HealthyThreshold = 1,
                        UnhealthyThreshold = 1
                    });
                    st.Listeners.Http.Add(new HttpListenerSettings("public", "127.0.0.1", publicPort));
                    st.Listeners.Tcp.Add(new TcpListenerSettings { Id = "resp", IpAddress = "127.0.0.1", Port = TestPorts.Next() });
                });
                try
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    int tcpPort = h.Settings.Listeners.Tcp[0].Port;
                    string publicUrl = "http://127.0.0.1:" + publicPort + "/api/renamed";

                    await SeedAsync(h, async client =>
                    {
                        OriginServerConfig? origin = await client.OriginServers.GetByIdentifierAsync("o1").ConfigureAwait(false);
                        Check.True(origin != null, "origin imported");
                        ApiEndpointConfig ep = await client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("db-pub") { Name = "db-pub", Listeners = new List<string> { "public" } }).ConfigureAwait(false);
                        await client.EndpointRoutes.CreateAsync(new EndpointRoute("db-pub", "GET", "/api/renamed", requiresAuthentication: false) { EndpointGUID = ep.GUID }).ConfigureAwait(false);
                        await client.EndpointOriginMappings.CreateAsync(new EndpointOriginMapping("db-pub", "o1", 0) { EndpointGUID = ep.GUID, OriginGUID = origin!.GUID }).ConfigureAwait(false);
                        await client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "cache", Listener = "resp", OriginServers = new List<string> { "tcp-o" } })).ConfigureAwait(false);
                    }).ConfigureAwait(false);

                    // Served before the rename (once the reload has picked the endpoints up).
                    await WaitForAsync(async () => (await V6IntKit.SendUrlAsync(publicUrl, HttpMethod.Get, null, null).ConfigureAwait(false)).Status == 200, "HTTP endpoint served before the rename").ConfigureAwait(false);
                    await WaitForAsync(() => EchoAsync(tcpPort, ct), "TCP endpoint relayed before the rename").ConfigureAwait(false);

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

                    // Immediately after the save: no gap.
                    V6Response first = await V6IntKit.SendUrlAsync(publicUrl, HttpMethod.Get, null, null).ConfigureAwait(false);
                    V6IntKit.Status(200, first, "HTTP endpoint right after the rename");
                    Check.True(await EchoAsync(tcpPort, ct).ConfigureAwait(false), "TCP round trip right after the rename");

                    // The renamed listeners are described as listening under their new Ids, with the Id they run under.
                    JsonNode redis = JsonNode.Parse((await SendRaw(h, "GET", Base + "/listeners/redis", null).ConfigureAwait(false)).Body)!;
                    Check.True(redis["Bound"]!.GetValue<bool>(), "TCP listener listening under the new Id");
                    Check.Equal("resp", redis["RenamedFrom"]!.GetValue<string>(), "TCP renamed from");
                    Resp byOld = await SendRaw(h, "GET", Base + "/listeners/RESP", null).ConfigureAwait(false);
                    Check.Equal(200, byOld.Status, "old TCP Id still answers");
                    Check.Equal("redis", JsonNode.Parse(byOld.Body)!["Id"]!.GetValue<string>(), "old Id finds the renamed listener");

                    // Once the reload has the new Ids in the runtime endpoints, the running listeners still serve them.
                    await WaitForAsync(() => Task.FromResult(
                        h.Settings.Endpoints.Any(e => e != null && e.Identifier == "db-pub" && e.Listeners.Contains("edge"))
                        && h.Settings.TcpEndpoints.Any(e => e != null && e.Identifier == "cache" && e.Listener == "redis")), "runtime endpoints reloaded with the new Ids").ConfigureAwait(false);
                    V6IntKit.Status(200, await V6IntKit.SendUrlAsync(publicUrl, HttpMethod.Get, null, null).ConfigureAwait(false), "HTTP endpoint after the reload");
                    Check.True(await EchoAsync(tcpPort, ct).ConfigureAwait(false), "TCP round trip after the reload");
                    V6IntKit.Status(400, await V6IntKit.GetAsync(h, "/api/renamed").ConfigureAwait(false), "still not served on the default listener");
                }
                finally
                {
                    h.Dispose();
                }
            }
        }

        private static async Task RenameReachesSettingsFileAsync(CancellationToken ct)
        {
            using (SettingsFileFixture file = new SettingsFileFixture())
            {
                TestDatabaseLease db = await TestDatabaseLease.CreateAsync().ConfigureAwait(false);
                try
                {
                    int publicPort = TestPorts.Next();
                    ProxyHarness a = new ProxyHarness(V6IntKit.Names(1), enableManagement: true, configure: st =>
                    {
                        foreach (OriginServer o in st.Origins)
                        {
                            o.HealthyThreshold = 1;
                            o.MaxFailures = 0;
                        }
                        st.Listeners.Http.Add(new HttpListenerSettings("public", "127.0.0.1", publicPort));
                        ApiEndpoint fileEndpoint = V6IntKit.Endpoint("file-ep", "o1", "/api/file");
                        fileEndpoint.Listeners = new List<string> { "public" };
                        st.Endpoints.Clear();
                        st.Endpoints.Add(fileEndpoint);
                        file.Write(st);
                    }, database: db);
                    string fileEndpointsBefore;
                    try
                    {
                        await file.StartAsync(a, ct).ConfigureAwait(false);
                        fileEndpointsBefore = file.Section("Endpoints");

                        await SeedAsync(a, async client =>
                        {
                            OriginServerConfig? origin = await client.OriginServers.GetByIdentifierAsync("o1").ConfigureAwait(false);
                            ApiEndpointConfig ep = await client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("db-ep") { Name = "db-ep", Listeners = new List<string> { "public" } }).ConfigureAwait(false);
                            await client.EndpointRoutes.CreateAsync(new EndpointRoute("db-ep", "GET", "/api/db", requiresAuthentication: false) { EndpointGUID = ep.GUID }).ConfigureAwait(false);
                            await client.EndpointOriginMappings.CreateAsync(new EndpointOriginMapping("db-ep", "o1", 0) { EndpointGUID = ep.GUID, OriginGUID = origin!.GUID }).ConfigureAwait(false);
                        }).ConfigureAwait(false);
                        string dbUrl = "http://127.0.0.1:" + publicPort + "/api/db";
                        await WaitForAsync(async () => (await V6IntKit.SendUrlAsync(dbUrl, HttpMethod.Get, null, null).ConfigureAwait(false)).Status == 200, "database endpoint served before the rename").ConfigureAwait(false);

                        Resp preview = await SendRaw(a, "GET", Base + "/listeners/public/references?to=edge", null).ConfigureAwait(false);
                        Check.Equal(200, preview.Status, "preview: " + preview.Body);
                        JsonNode refs = JsonNode.Parse(preview.Body)!;
                        Check.Equal("file-ep", Join(refs["SettingsFileEndpoints"]), "settings-file endpoint listed");
                        Check.Equal("db-ep", Join(refs["Endpoints"]), "database endpoint listed");
                        Check.Equal(0, refs["RenameConflicts"]!.AsArray().Count, "nothing blocks the rename: " + preview.Body);

                        JsonObject root = await GetSettingsAsync(a).ConfigureAwait(false);
                        root["Listeners"]!["Http"]![1]!["Id"] = "edge";
                        root["ListenerRenames"] = new JsonArray { new JsonObject { ["From"] = "public", ["To"] = "edge" } };
                        Resp put = await SendRaw(a, "PUT", Base + "/settings", root.ToJsonString()).ConfigureAwait(false);
                        Check.Equal(200, put.Status, "put: " + put.Body);
                        JsonArray results = JsonNode.Parse(put.Body)!["listenerRenames"]!.AsArray();
                        Check.Equal("db-ep,file-ep", Join(results[0]!["Endpoints"]), "both stored endpoints updated");

                        // The settings file: the listener and the file's own endpoint renamed, the database endpoint not written.
                        JsonObject saved = file.Read();
                        Check.True(saved["Listeners"]!["Http"]!.AsArray().Any(l => l!["Id"]!.GetValue<string>() == "edge"), "listener renamed in the file");
                        JsonArray savedEndpoints = saved["Endpoints"]!.AsArray();
                        Check.Equal(1, savedEndpoints.Count, "only the file's endpoint");
                        Check.Equal("edge", Join(savedEndpoints[0]!["Listeners"]), "file endpoint renamed");
                        Check.Equal(fileEndpointsBefore.Replace("\"public\"", "\"edge\""), file.Section("Endpoints"), "file endpoint otherwise as it was");

                        // Until the restart the running listener is described under its new name.
                        Resp listener = await SendRaw(a, "GET", Base + "/listeners/edge", null).ConfigureAwait(false);
                        Check.Equal(200, listener.Status, "new name: " + listener.Body);
                        JsonNode info = JsonNode.Parse(listener.Body)!;
                        Check.True(info["Bound"]!.GetValue<bool>(), "listening under the new name");
                        Check.Equal("public", info["RenamedFrom"]!.GetValue<string>(), "renamed from");
                        Check.Equal("db-ep,file-ep", String.Join(",", info["Endpoints"]!.AsArray().Select(n => n!.GetValue<string>()).OrderBy(x => x, StringComparer.Ordinal)), "serves the endpoints naming either Id");
                        Resp old = await SendRaw(a, "GET", Base + "/listeners/public", null).ConfigureAwait(false);
                        Check.Equal(200, old.Status, "old name still answers until the restart");
                        Check.Equal("edge", JsonNode.Parse(old.Body)!["Id"]!.GetValue<string>(), "old name finds the renamed listener");

                        V6IntKit.Status(200, await V6IntKit.SendUrlAsync("http://127.0.0.1:" + publicPort + "/api/file", HttpMethod.Get, null, null).ConfigureAwait(false), "file endpoint right after the rename");
                        V6IntKit.Status(200, await V6IntKit.SendUrlAsync(dbUrl, HttpMethod.Get, null, null).ConfigureAwait(false), "database endpoint right after the rename");
                    }
                    finally
                    {
                        a.Dispose();
                    }

                    // Restart from the saved file: listener "edge" is bound under its new name and serves both endpoints.
                    int edgePort = TestPorts.Next();
                    ProxyHarness b = new ProxyHarness(V6IntKit.Names(1), enableManagement: true, configure: st =>
                    {
                        foreach (OriginServer o in st.Origins)
                        {
                            o.HealthyThreshold = 1;
                            o.MaxFailures = 0;
                        }
                        SwitchboardSettings saved = file.Load();
                        int defaultPort = st.Listeners.Http[0].Port;
                        st.Listeners = saved.Listeners;
                        foreach (HttpListenerSettings l in st.Listeners.Http)
                            l.Port = l.Id == "edge" ? edgePort : defaultPort;
                        st.Endpoints = saved.Endpoints;
                    }, database: db);
                    try
                    {
                        await file.StartAsync(b, ct).ConfigureAwait(false);
                        Check.Equal("edge", b.Settings.Endpoints.Single(e => e.Identifier == "file-ep").Listeners.Single(), "settings-file endpoint names the new Id after the restart");
                        await WaitForAsync(async () => (await V6IntKit.SendUrlAsync("http://127.0.0.1:" + edgePort + "/api/db", HttpMethod.Get, null, null).ConfigureAwait(false)).Status == 200, "database endpoint served on the new name after the restart").ConfigureAwait(false);
                        V6IntKit.Status(200, await V6IntKit.SendUrlAsync("http://127.0.0.1:" + edgePort + "/api/file", HttpMethod.Get, null, null).ConfigureAwait(false), "settings-file endpoint served on the new name after the restart");

                        Resp listener = await SendRaw(b, "GET", Base + "/listeners/edge", null).ConfigureAwait(false);
                        JsonNode info = JsonNode.Parse(listener.Body)!;
                        Check.True(info["Bound"]!.GetValue<bool>(), "bound after the restart");
                        Check.True(info["RenamedFrom"] == null, "no rename pending after the restart");
                        Check.Equal(404, (await SendRaw(b, "GET", Base + "/listeners/public", null).ConfigureAwait(false)).Status, "old name gone after the restart");
                        await SeedAsync(b, async client => Check.Equal("edge", await ListenersOfAsync(client, "db-ep"), "database endpoint")).ConfigureAwait(false);
                    }
                    finally
                    {
                        b.Dispose();
                    }
                }
                finally
                {
                    TestDatabaseLease.ClearPools();
                    db.Dispose();
                }
            }
        }

        // One byte out and back through the TCP listener; false when the connection fails or no echo comes back.
        private static async Task<bool> EchoAsync(int port, CancellationToken token)
        {
            try
            {
                using (Socket c = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(5));
                    await c.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), cts.Token).ConfigureAwait(false);
                    byte[] data = Encoding.ASCII.GetBytes("r");
                    await c.SendAsync(new ArraySegment<byte>(data), SocketFlags.None, cts.Token).ConfigureAwait(false);
                    byte[] back = new byte[1];
                    int got = await TcpTestOrigin.ReadAtMostAsync(c, back, 1, cts.Token).ConfigureAwait(false);
                    return got == 1 && back[0] == data[0];
                }
            }
            catch (Exception e) when (e is SocketException || e is OperationCanceledException || e is System.IO.IOException)
            {
                return false;
            }
        }

        private static async Task WaitForAsync(Func<Task<bool>> condition, string label)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!await condition().ConfigureAwait(false))
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException(label + ": not within 30 seconds");
                await Task.Delay(250).ConfigureAwait(false);
            }
        }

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
