#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 L3.7 (D26 extended): origins, TCP endpoints, and blocked headers from the settings file, and the routes,
    /// origin mappings, and URL rewrites of settings-file endpoints, stay the source of truth. The management API reports
    /// where each is defined (<c>Source</c>) and refuses to change or delete them with 409 and a code and message of
    /// their own, which never name the file. Drain and undrain of a settings-file origin still work, and database
    /// resources stay editable.
    /// </summary>
    public static class V7SettingsFileResourceSuites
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

        private const string UnitSuiteId = "V7Unit_SettingsFileResources";
        private const string IntSuiteId = "V7Int_SettingsFileResources";
        private const string Base = "/_sb/v1.0";
        private const string FileEndpoint = "test-endpoint";
        private const string FileOrigin = "o1";
        private const string FileHeader = "x-blocked-secret";
        private const string FileTcpEndpoint = "file-tcp";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "ErrorCodes", "Each settings-file code is 409 with the D26 message naming the resource, never the file", () =>
                {
                    Dictionary<ApiErrorEnum, string> expected = new Dictionary<ApiErrorEnum, string>
                    {
                        [ApiErrorEnum.SettingsFileOrigin] = "origin",
                        [ApiErrorEnum.SettingsFileTcpEndpoint] = "TCP endpoint",
                        [ApiErrorEnum.SettingsFileRoute] = "route",
                        [ApiErrorEnum.SettingsFileMapping] = "origin mapping",
                        [ApiErrorEnum.SettingsFileRewrite] = "URL rewrite",
                        [ApiErrorEnum.SettingsFileBlockedHeader] = "blocked header"
                    };
                    foreach (KeyValuePair<ApiErrorEnum, string> pair in expected)
                    {
                        ApiErrorResponse error = new ApiErrorResponse(pair.Key);
                        Check.Equal(409, error.StatusCode, pair.Key + " status");
                        Check.Equal(MessageFor(pair.Value), error.Message, pair.Key + " message");
                        Check.False(error.Message.Contains("sb.json", StringComparison.OrdinalIgnoreCase), pair.Key + " file not named");
                        JsonNode json = JsonNode.Parse(JsonSerializer.Serialize(error))!;
                        Check.Equal(pair.Key.ToString(), json["Error"]!.GetValue<string>(), pair.Key + " serialized by name");
                    }
                }),
                PolicyTestKit.Case(s, "SourceDefaultAndJson", "Source defaults to Database on every resource model and serializes by name", () =>
                {
                    CheckSource(new OriginServerConfig("o"), o => o.Source, (o, v) => o.Source = v, "OriginServerConfig");
                    CheckSource(new TcpEndpointConfig { Identifier = "t", Listener = "l" }, o => o.Source, (o, v) => o.Source = v, "TcpEndpointConfig");
                    CheckSource(new EndpointRoute("e", "GET", "/a", false), o => o.Source, (o, v) => o.Source = v, "EndpointRoute");
                    CheckSource(new EndpointOriginMapping("e", "o", 0), o => o.Source, (o, v) => o.Source = v, "EndpointOriginMapping");
                    CheckSource(new UrlRewrite("e", "GET", "/a", "/b"), o => o.Source, (o, v) => o.Source = v, "UrlRewrite");
                    CheckSource(new BlockedHeader("x-h"), o => o.Source, (o, v) => o.Source = v, "BlockedHeader");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Settings-file resources (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                V6IntKit.Case(s, "OriginRefused", "A settings-file origin reports SettingsFile; PUT and DELETE are 409 SettingsFileOrigin and change nothing; drain and undrain still work", 1, null, async h =>
                {
                    string url = "/origins/" + DeterministicGuid.FromString(FileOrigin);
                    V6Response get = await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false);
                    V6IntKit.Status(200, get, "get");
                    Check.Equal("SettingsFile", SourceOf(get.Body), "get source");
                    V6Response list = await Mgmt(h, HttpMethod.Post, "/origins/enumerate", "{}").ConfigureAwait(false);
                    Check.Equal("SettingsFile", SourceOf(Objects(list), "Identifier", FileOrigin), "enumerated source");

                    JsonObject body = JsonNode.Parse(get.Body)!.AsObject();
                    string? name = body["Name"]?.GetValue<string>();
                    body["Name"] = "changed through the API";
                    AssertRefused(await Mgmt(h, HttpMethod.Put, url, body.ToJsonString()).ConfigureAwait(false), "SettingsFileOrigin", "origin", "update");
                    AssertRefused(await Mgmt(h, HttpMethod.Delete, url, null).ConfigureAwait(false), "SettingsFileOrigin", "origin", "delete");
                    V6Response after = await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false);
                    V6IntKit.Status(200, after, "still stored");
                    Check.Equal(name, JsonNode.Parse(after.Body)!["Name"]?.GetValue<string>(), "name unchanged");

                    V6IntKit.Status(200, await Mgmt(h, HttpMethod.Post, url + "/drain", null).ConfigureAwait(false), "drain");
                    V6IntKit.Status(200, await Mgmt(h, HttpMethod.Post, url + "/undrain", null).ConfigureAwait(false), "undrain");
                }, enableManagement: true),

                V6IntKit.Case(s, "DatabaseOriginEditable", "An origin created through the API reports Database and can be updated and deleted", 1, null, async h =>
                {
                    OriginServerConfig o = new OriginServerConfig("db-origin") { Name = "db", Hostname = "127.0.0.1", Port = 1 };
                    V6Response created = await Mgmt(h, HttpMethod.Post, "/origins", o).ConfigureAwait(false);
                    V6IntKit.Status(201, created, "create");
                    Check.Equal("Database", SourceOf(created.Body), "create source");
                    o.Name = "edited";
                    V6Response put = await Mgmt(h, HttpMethod.Put, "/origins/" + o.GUID, o).ConfigureAwait(false);
                    V6IntKit.Status(200, put, "update");
                    Check.Equal("Database", SourceOf(put.Body), "update source");
                    V6IntKit.Status(204, await Mgmt(h, HttpMethod.Delete, "/origins/" + o.GUID, null).ConfigureAwait(false), "delete");
                }, enableManagement: true),

                V6IntKit.Case(s, "RoutesRefused", "Routes of a settings-file endpoint report SettingsFile; create, update, move, and delete are 409 SettingsFileRoute; database routes stay editable", 1, null, async h =>
                {
                    JsonArray routes = Objects(await Mgmt(h, HttpMethod.Post, "/routes/enumerate", "{\"EndpointIdentifier\":\"" + FileEndpoint + "\"}").ConfigureAwait(false));
                    Check.True(routes.Count > 0, "settings-file routes listed");
                    JsonObject route = routes[0]!.AsObject();
                    Check.Equal("SettingsFile", route["Source"]?.GetValue<string>(), "listed source");
                    string url = "/routes/" + route["Id"]!.GetValue<int>();
                    Check.Equal("SettingsFile", SourceOf((await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false)).Body), "get source");

                    AssertRefused(await Mgmt(h, HttpMethod.Put, url, route.ToJsonString()).ConfigureAwait(false), "SettingsFileRoute", "route", "update");
                    AssertRefused(await Mgmt(h, HttpMethod.Delete, url, null).ConfigureAwait(false), "SettingsFileRoute", "route", "delete");
                    AssertRefused(await Mgmt(h, HttpMethod.Post, "/routes", new EndpointRoute(FileEndpoint, "GET", "/added", false)).ConfigureAwait(false), "SettingsFileRoute", "route", "create");
                    V6IntKit.Status(200, await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false), "still stored");

                    await CreateDatabaseEndpointAsync(h, "db-ep").ConfigureAwait(false);
                    V6Response created = await Mgmt(h, HttpMethod.Post, "/routes", new EndpointRoute("db-ep", "GET", "/db", false)).ConfigureAwait(false);
                    V6IntKit.Status(201, created, "create database route");
                    Check.Equal("Database", SourceOf(created.Body), "database route source");
                    JsonObject dbRoute = JsonNode.Parse(created.Body)!.AsObject();
                    string dbUrl = "/routes/" + dbRoute["Id"]!.GetValue<int>();
                    dbRoute["EndpointIdentifier"] = FileEndpoint;
                    AssertRefused(await Mgmt(h, HttpMethod.Put, dbUrl, dbRoute.ToJsonString()).ConfigureAwait(false), "SettingsFileRoute", "route", "move to a settings-file endpoint");
                    dbRoute["EndpointIdentifier"] = "db-ep";
                    dbRoute["UrlPattern"] = "/db2";
                    V6IntKit.Status(200, await Mgmt(h, HttpMethod.Put, dbUrl, dbRoute.ToJsonString()).ConfigureAwait(false), "update database route");
                    V6IntKit.Status(204, await Mgmt(h, HttpMethod.Delete, dbUrl, null).ConfigureAwait(false), "delete database route");
                }, enableManagement: true),

                V6IntKit.Case(s, "MappingsRefused", "Mappings of a settings-file endpoint report SettingsFile; create and delete are 409 SettingsFileMapping; database mappings stay editable", 1, null, async h =>
                {
                    JsonArray mappings = Objects(await Mgmt(h, HttpMethod.Post, "/mappings/enumerate", "{\"EndpointIdentifier\":\"" + FileEndpoint + "\"}").ConfigureAwait(false));
                    Check.True(mappings.Count > 0, "settings-file mappings listed");
                    Check.Equal("SettingsFile", mappings[0]!["Source"]?.GetValue<string>(), "listed source");
                    string url = "/mappings/" + mappings[0]!["Id"]!.GetValue<int>();
                    Check.Equal("SettingsFile", SourceOf((await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false)).Body), "get source");

                    AssertRefused(await Mgmt(h, HttpMethod.Delete, url, null).ConfigureAwait(false), "SettingsFileMapping", "origin mapping", "delete");
                    V6IntKit.Status(201, await Mgmt(h, HttpMethod.Post, "/origins", new OriginServerConfig("o-extra") { Hostname = "127.0.0.1", Port = 1 }).ConfigureAwait(false), "extra origin");
                    AssertRefused(await Mgmt(h, HttpMethod.Post, "/mappings", new EndpointOriginMapping(FileEndpoint, "o-extra", 5)).ConfigureAwait(false), "SettingsFileMapping", "origin mapping", "create");
                    V6IntKit.Status(200, await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false), "still stored");

                    await CreateDatabaseEndpointAsync(h, "db-ep").ConfigureAwait(false);
                    V6Response created = await Mgmt(h, HttpMethod.Post, "/mappings", new EndpointOriginMapping("db-ep", FileOrigin, 0)).ConfigureAwait(false);
                    V6IntKit.Status(201, created, "create database mapping (to a settings-file origin)");
                    Check.Equal("Database", SourceOf(created.Body), "database mapping source");
                    V6IntKit.Status(204, await Mgmt(h, HttpMethod.Delete, "/mappings/" + JsonNode.Parse(created.Body)!["Id"]!.GetValue<int>(), null).ConfigureAwait(false), "delete database mapping");
                }, enableManagement: true),

                V6IntKit.Case(s, "RewritesRefused", "Rewrites of a settings-file endpoint report SettingsFile; create, update, move, and delete are 409 SettingsFileRewrite; database rewrites stay editable", 1, null, async h =>
                {
                    JsonArray rewrites = Objects(await Mgmt(h, HttpMethod.Post, "/rewrites/enumerate", "{\"EndpointIdentifier\":\"" + FileEndpoint + "\"}").ConfigureAwait(false));
                    Check.True(rewrites.Count > 0, "settings-file rewrites listed");
                    JsonObject rewrite = rewrites[0]!.AsObject();
                    Check.Equal("SettingsFile", rewrite["Source"]?.GetValue<string>(), "listed source");
                    string url = "/rewrites/" + rewrite["Id"]!.GetValue<int>();
                    Check.Equal("SettingsFile", SourceOf((await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false)).Body), "get source");

                    AssertRefused(await Mgmt(h, HttpMethod.Put, url, rewrite.ToJsonString()).ConfigureAwait(false), "SettingsFileRewrite", "URL rewrite", "update");
                    AssertRefused(await Mgmt(h, HttpMethod.Delete, url, null).ConfigureAwait(false), "SettingsFileRewrite", "URL rewrite", "delete");
                    AssertRefused(await Mgmt(h, HttpMethod.Post, "/rewrites", new UrlRewrite(FileEndpoint, "GET", "/a", "/b")).ConfigureAwait(false), "SettingsFileRewrite", "URL rewrite", "create");
                    V6IntKit.Status(200, await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false), "still stored");

                    await CreateDatabaseEndpointAsync(h, "db-ep").ConfigureAwait(false);
                    V6Response created = await Mgmt(h, HttpMethod.Post, "/rewrites", new UrlRewrite("db-ep", "GET", "/a", "/b")).ConfigureAwait(false);
                    V6IntKit.Status(201, created, "create database rewrite");
                    Check.Equal("Database", SourceOf(created.Body), "database rewrite source");
                    JsonObject dbRewrite = JsonNode.Parse(created.Body)!.AsObject();
                    string dbUrl = "/rewrites/" + dbRewrite["Id"]!.GetValue<int>();
                    dbRewrite["EndpointIdentifier"] = FileEndpoint;
                    AssertRefused(await Mgmt(h, HttpMethod.Put, dbUrl, dbRewrite.ToJsonString()).ConfigureAwait(false), "SettingsFileRewrite", "URL rewrite", "move to a settings-file endpoint");
                    dbRewrite["EndpointIdentifier"] = "db-ep";
                    dbRewrite["TargetPattern"] = "/c";
                    V6IntKit.Status(200, await Mgmt(h, HttpMethod.Put, dbUrl, dbRewrite.ToJsonString()).ConfigureAwait(false), "update database rewrite");
                    V6IntKit.Status(204, await Mgmt(h, HttpMethod.Delete, dbUrl, null).ConfigureAwait(false), "delete database rewrite");
                }, enableManagement: true),

                V6IntKit.Case(s, "BlockedHeaderRefused", "A settings-file blocked header reports SettingsFile and DELETE is 409 SettingsFileBlockedHeader; a database header can be deleted", 1, null, async h =>
                {
                    JsonArray headers = Objects(await Mgmt(h, HttpMethod.Post, "/headers/enumerate", "{\"MaxResults\":1000}").ConfigureAwait(false));
                    Check.Equal("SettingsFile", SourceOf(headers, "HeaderName", FileHeader), "listed source");
                    JsonNode file = headers.First(x => x!["HeaderName"]?.GetValue<string>() == FileHeader)!;
                    string url = "/headers/" + file["Id"]!.GetValue<int>();
                    Check.Equal("SettingsFile", SourceOf((await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false)).Body), "get source");
                    AssertRefused(await Mgmt(h, HttpMethod.Delete, url, null).ConfigureAwait(false), "SettingsFileBlockedHeader", "blocked header", "delete");
                    V6IntKit.Status(200, await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false), "still stored");

                    V6Response created = await Mgmt(h, HttpMethod.Post, "/headers", new BlockedHeader("x-db-header")).ConfigureAwait(false);
                    V6IntKit.Status(201, created, "create database header");
                    Check.Equal("Database", SourceOf(created.Body), "database header source");
                    V6IntKit.Status(204, await Mgmt(h, HttpMethod.Delete, "/headers/" + JsonNode.Parse(created.Body)!["Id"]!.GetValue<int>(), null).ConfigureAwait(false), "delete database header");
                }, enableManagement: true),

                V6IntKit.Case(s, "TcpEndpointRefused", "A settings-file TCP endpoint reports SettingsFile; PUT and DELETE are 409 SettingsFileTcpEndpoint and change nothing", 1, AddFileTcpEndpoint, async h =>
                {
                    string url = "/tcp-endpoints/" + FileTcpEndpoint;
                    V6Response get = await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false);
                    V6IntKit.Status(200, get, "get");
                    Check.Equal("SettingsFile", SourceOf(get.Body), "get source");
                    V6Response list = await Mgmt(h, HttpMethod.Post, "/tcp-endpoints/enumerate", "{}").ConfigureAwait(false);
                    Check.Equal("SettingsFile", SourceOf(Objects(list), "Identifier", FileTcpEndpoint), "enumerated source");

                    JsonObject body = JsonNode.Parse(get.Body)!.AsObject();
                    body["Name"] = "changed through the API";
                    AssertRefused(await Mgmt(h, HttpMethod.Put, url, body.ToJsonString()).ConfigureAwait(false), "SettingsFileTcpEndpoint", "TCP endpoint", "update");
                    AssertRefused(await Mgmt(h, HttpMethod.Delete, url, null).ConfigureAwait(false), "SettingsFileTcpEndpoint", "TCP endpoint", "delete");
                    V6Response after = await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false);
                    V6IntKit.Status(200, after, "still stored");
                    Check.Equal("file tcp", JsonNode.Parse(after.Body)!["Name"]?.GetValue<string>(), "name unchanged");
                }, enableManagement: true),

                V6IntKit.Case(s, "OpenApiDocumented", "The OpenAPI document lists Source on each resource schema and the 409 responses", 1, null, async h =>
                {
                    V6Response doc = await V6IntKit.SendUrlAsync(h.ManagementUrl(Base + "/openapi.json"), HttpMethod.Get, null, null).ConfigureAwait(false);
                    V6IntKit.Status(200, doc, "openapi");
                    JsonNode root = JsonNode.Parse(doc.Body)!;
                    foreach (string schema in new[] { "OriginServerConfig", "TcpEndpointConfig", "EndpointRoute", "EndpointOriginMapping", "UrlRewrite", "BlockedHeader" })
                    {
                        JsonNode? source = root["components"]?["schemas"]?[schema]?["properties"]?["Source"];
                        Check.True(source != null, schema + " Source");
                        Check.Equal("Database,SettingsFile", String.Join(",", source!["enum"]!.AsArray().Select(x => x!.GetValue<string>())), schema + " values");
                    }
                    JsonNode paths = root["paths"]!;
                    Check.True(paths[Base + "/origins/{guid}"]?["put"]?["responses"]?["409"] != null, "origin PUT 409");
                    Check.True(paths[Base + "/origins/{guid}"]?["delete"]?["responses"]?["409"] != null, "origin DELETE 409");
                    Check.True(paths[Base + "/tcp-endpoints/{guid}"]?["put"]?["responses"]?["409"] != null, "TCP endpoint PUT 409");
                    Check.True(paths[Base + "/tcp-endpoints/{guid}"]?["delete"]?["responses"]?["409"] != null, "TCP endpoint DELETE 409");
                    foreach (string child in new[] { "/routes", "/rewrites" })
                    {
                        Check.True(paths[Base + child]?["post"]?["responses"]?["409"] != null, child + " POST 409");
                        Check.True(paths[Base + child + "/{id}"]?["put"]?["responses"]?["409"] != null, child + " PUT 409");
                        Check.True(paths[Base + child + "/{id}"]?["delete"]?["responses"]?["409"] != null, child + " DELETE 409");
                    }
                    Check.True(paths[Base + "/mappings"]?["post"]?["responses"]?["409"] != null, "mapping POST 409");
                    Check.True(paths[Base + "/mappings/{id}"]?["delete"]?["responses"]?["409"] != null, "mapping DELETE 409");
                    Check.True(paths[Base + "/headers/{id}"]?["delete"]?["responses"]?["409"] != null, "header DELETE 409");
                    Check.False(paths.ToJsonString().Contains("sb.json", StringComparison.OrdinalIgnoreCase), "file not named");
                }, enableManagement: true)
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Settings-file resources (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static string MessageFor(string resource)
        {
            return "The specified " + resource + " is hard-coded in the system's configuration file and cannot be edited via the API.";
        }

        private static void CheckSource<T>(T model, Func<T, ConfigurationSourceEnum> get, Action<T, ConfigurationSourceEnum> set, string label)
        {
            Check.Equal(ConfigurationSourceEnum.Database, get(model), label + " default");
            set(model, ConfigurationSourceEnum.SettingsFile);
            string text = JsonSerializer.Serialize(model);
            Check.Contains(text, "\"Source\":\"SettingsFile\"", label + " serialized by name");
            T back = JsonSerializer.Deserialize<T>(text)!;
            Check.Equal(ConfigurationSourceEnum.SettingsFile, get(back), label + " round trip");
        }

        // A TCP listener, a TCP origin (the harness origin's port, so its connect check passes), and a TCP endpoint, all
        // in the settings file.
        private static void AddFileTcpEndpoint(SwitchboardSettings settings)
        {
            OriginServer http = settings.Origins.First();
            settings.Origins.Add(new OriginServer { Identifier = "file-tcp-origin", Hostname = "127.0.0.1", Port = http.Port, Type = OriginTypeEnum.Tcp, HealthCheckIntervalMs = 1000, HealthyThreshold = 1 });
            settings.Listeners.Tcp.Add(new TcpListenerSettings { Id = "file-tcp-listener", IpAddress = "127.0.0.1", Port = TestPorts.Next() });
            settings.TcpEndpoints.Add(new TcpEndpoint { Identifier = FileTcpEndpoint, Name = "file tcp", Listener = "file-tcp-listener", OriginServers = new List<string> { "file-tcp-origin" } });
        }

        private static async Task CreateDatabaseEndpointAsync(ProxyHarness h, string id)
        {
            ApiEndpointConfig e = new ApiEndpointConfig(id) { Name = id, LoadBalancingMode = "RoundRobin" };
            V6IntKit.Status(201, await Mgmt(h, HttpMethod.Post, "/endpoints", e).ConfigureAwait(false), "create endpoint " + id);
        }

        private static void AssertRefused(V6Response resp, string code, string resource, string label)
        {
            V6IntKit.Status(409, resp, label);
            JsonNode body = JsonNode.Parse(resp.Body)!;
            Check.Equal(code, body["Error"]!.GetValue<string>(), label + " error code");
            Check.Equal(MessageFor(resource), body["Message"]!.GetValue<string>(), label + " message");
            Check.Equal(409, body["StatusCode"]!.GetValue<int>(), label + " status in body");
            Check.False(resp.Body.Contains("sb.json", StringComparison.OrdinalIgnoreCase), label + " does not name the file");
        }

        private static JsonArray Objects(V6Response resp)
        {
            V6IntKit.Status(200, resp, "enumerate");
            return JsonNode.Parse(resp.Body)!["Objects"]!.AsArray();
        }

        private static string? SourceOf(string body)
        {
            return JsonNode.Parse(body)!["Source"]?.GetValue<string>();
        }

        private static string? SourceOf(JsonArray objects, string key, string value)
        {
            JsonNode? match = objects.FirstOrDefault(o => o![key]?.GetValue<string>() == value);
            Check.True(match != null, "listed: " + value);
            return match!["Source"]?.GetValue<string>();
        }

        private static Task<V6Response> Mgmt(ProxyHarness h, HttpMethod method, string path, object? body)
        {
            string? payload = body == null ? null : body as string ?? JsonSerializer.Serialize(body, body.GetType());
            return V6IntKit.SendUrlAsync(h.ManagementUrl(Base + path), method, null, payload, "Authorization", "Bearer " + h.Settings.Management.AdminToken);
        }

        #endregion
    }
}
