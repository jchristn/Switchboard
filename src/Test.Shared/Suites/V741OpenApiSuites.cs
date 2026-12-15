#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using SerializationHelper;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Server;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.1: the gateway OpenAPI document. Endpoint documentation is stored with the policies, so the management API
    /// keeps it; the document follows the running configuration; a media type or parameter carries a full JSON schema;
    /// <c>OpenApi.Schemas</c> holds reusable schemas; documentation that matches no route and references to missing schemas
    /// draw the warnings <c>OpenApiRouteNotFound</c> and <c>OpenApiSchemaNotFound</c>.
    /// </summary>
    public static class V741OpenApiSuites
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

        private const string UnitSuiteId = "V741Unit_OpenApi";
        private const string IntSuiteId = "V741Int_OpenApi";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";
        private const string RouteNotFound = "OpenApiRouteNotFound";
        private const string SchemaNotFound = "OpenApiSchemaNotFound";

        // Numbers in several spellings, explicit nulls, an unknown keyword, and a date that must stay text.
        private const string ExactSchema = "{\"type\":\"object\",\"required\":[\"id\"],\"properties\":{\"id\":{\"type\":\"string\",\"format\":\"uuid\"},"
            + "\"total\":{\"type\":\"number\",\"minimum\":0.10,\"maximum\":1e3,\"default\":null},"
            + "\"state\":{\"type\":\"string\",\"nullable\":true,\"enum\":[\"new\",\"paid\",null]},"
            + "\"when\":{\"type\":\"string\",\"default\":\"2026-01-01T00:00:00Z\"},"
            + "\"lines\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"sku\":{\"type\":\"string\"}}}}},"
            + "\"x-custom\":{\"Keep\":[1,{\"a\":false}]}}";

        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        #endregion

        #region Helpers

        private static JsonObject Schema(string json)
        {
            return JsonNode.Parse(json)!.AsObject();
        }

        private static OpenApiRouteDocumentation Route(string summary, string? responseSchema = null)
        {
            OpenApiRouteDocumentation doc = new OpenApiRouteDocumentation { Summary = summary };
            if (responseSchema != null)
            {
                doc.Responses["200"] = new OpenApiResponseDocumentation { Description = "OK" };
                doc.Responses["200"].Content["application/json"] = new OpenApiMediaTypeDocumentation { Schema = Schema(responseSchema) };
            }
            return doc;
        }

        private static OpenApiEndpointMetadata Documented(string method, string pattern, OpenApiRouteDocumentation doc)
        {
            OpenApiEndpointMetadata metadata = new OpenApiEndpointMetadata();
            metadata.Routes[method] = new Dictionary<string, OpenApiRouteDocumentation> { [pattern] = doc };
            return metadata;
        }

        private static ApiEndpoint Endpoint(string id, string method, string pattern, OpenApiEndpointMetadata? metadata = null)
        {
            ApiEndpoint ep = new ApiEndpoint { Identifier = id, Name = id };
            ep.Unauthenticated.ParameterizedUrls = new Dictionary<string, List<string>> { [method] = new List<string> { pattern } };
            if (metadata != null) ep.OpenApiDocumentation = metadata;
            return ep;
        }

        private static string Generate(SwitchboardSettings settings)
        {
            return new SwitchboardOpenApiDocumentGenerator { SerializerOptions = new JsonSerializerOptions() }.Generate(settings);
        }

        private static List<ConfigurationIssue> Validate(List<ApiEndpoint> endpoints, Dictionary<string, JsonObject>? schemas = null)
        {
            SwitchboardSettings settings = new SwitchboardSettings();
            settings.Listeners.Http.Add(new HttpListenerSettings { Id = "default", Port = 18000 });
            settings.Endpoints = endpoints;
            if (schemas != null) settings.OpenApi.Schemas = schemas;
            return SwitchboardSettingsValidator.Validate(settings)
                .Where(i => i.Code == RouteNotFound || i.Code == SchemaNotFound)
                .ToList();
        }

        private static string Codes(IEnumerable<ConfigurationIssue> issues)
        {
            return String.Join(",", issues.Select(i => i.Code));
        }

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            return new TestSuiteDescriptor(s, "7.4.1 OpenAPI documentation (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "SchemaVerbatim", "A full schema on a request body, response, or parameter is written exactly as given; SchemaType, SchemaFormat, and Example keep working without one", () =>
                {
                    OpenApiRouteDocumentation doc = Route("create", ExactSchema);
                    doc.RequestBody = new OpenApiRequestBodyDocumentation { Required = true };
                    doc.RequestBody.Content["application/json"] = new OpenApiMediaTypeDocumentation { Schema = Schema(ExactSchema), SchemaType = "string", SchemaFormat = "ignored" };
                    doc.RequestBody.Content["text/plain"] = new OpenApiMediaTypeDocumentation { SchemaType = "string", SchemaFormat = "date", Example = "2026-01-01" };
                    doc.Parameters.Add(new OpenApiParameterDocumentation { Name = "sort", Schema = Schema("{\"type\":\"string\",\"enum\":[\"asc\",\"desc\"]}") });
                    doc.Parameters.Add(new OpenApiParameterDocumentation { Name = "limit", SchemaType = "integer", SchemaFormat = "int32", Example = 10 });
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.Endpoints.Add(Endpoint("e", "POST", "/orders", Documented("POST", "/orders", doc)));
                    string text = Generate(settings);
                    Check.Contains(text, "\"requestBody\":{\"required\":true,\"content\":{\"application/json\":{\"schema\":" + ExactSchema + "}", "request body schema");
                    Check.Contains(text, "\"200\":{\"description\":\"OK\",\"content\":{\"application/json\":{\"schema\":" + ExactSchema + "}", "response schema");
                    Check.Contains(text, "\"text/plain\":{\"schema\":{\"type\":\"string\",\"format\":\"date\"},\"example\":\"2026-01-01\"}", "type and format as before");
                    Check.Contains(text, "{\"name\":\"sort\",\"in\":\"query\",\"schema\":{\"type\":\"string\",\"enum\":[\"asc\",\"desc\"]}}", "parameter schema");
                    Check.Contains(text, "{\"name\":\"limit\",\"in\":\"query\",\"schema\":{\"type\":\"integer\",\"format\":\"int32\"},\"example\":10}", "parameter type as before");
                    Check.False(text.Contains("ignored"), "SchemaFormat is not used beside Schema");
                }),

                PolicyTestKit.Case(s, "ComponentSchemas", "OpenApi.Schemas is written to components.schemas, and components is absent without schemas or security schemes", () =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    Check.False(Generate(settings).Contains("\"components\""), "no components by default");
                    settings.OpenApi.Schemas["Order"] = Schema(ExactSchema);
                    settings.OpenApi.Schemas["Empty"] = null!;
                    Check.Contains(Generate(settings), "\"components\":{\"schemas\":{\"Order\":" + ExactSchema + "}}", "schema under components, null entry left out");
                    settings.OpenApi.Schemas = null!;
                    Check.Equal(0, settings.OpenApi.Schemas.Count, "null is an empty map");
                }),

                PolicyTestKit.Case(s, "NullEntries", "Null documentation entries leave the rest of the document intact", () =>
                {
                    OpenApiEndpointMetadata metadata = JsonSerializer.Deserialize<OpenApiEndpointMetadata>(
                        "{\"Routes\":{\"PUT\":null,\"GET\":{\"/a\":null,\"/b\":{\"Summary\":\"b\",\"Parameters\":[null,{\"In\":\"query\"}],"
                        + "\"Responses\":{\"200\":null,\"404\":{\"Content\":{\"application/json\":null}}}}}}}")!;
                    ApiEndpoint ep = Endpoint("e", "GET", "/a", metadata);
                    ep.Unauthenticated.ParameterizedUrls["GET"].Add("/b");
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.Endpoints.Add(ep);
                    string text = Generate(settings);
                    Check.Contains(text, "\"summary\":\"GET /a\"", "generated summary for the null entry");
                    Check.Contains(text, "\"200\":{\"description\":\"Response\"}", "null response");
                    Check.Equal(0, Validate(new List<ApiEndpoint> { ep }).Count, "nothing to warn about");
                }),

                PolicyTestKit.Case(s, "Serializers", "The settings file and management API serializers and the stored policies keep a schema exactly", () =>
                {
                    ApiEndpoint ep = Endpoint("e", "GET", "/a", Documented("GET", "/a", Route("a", ExactSchema)));
                    Serializer file = SettingsFileLoader.CreateSerializer();
                    ApiEndpoint fromFile = file.DeserializeJson<ApiEndpoint>(file.SerializeJson(ep, true));
                    Check.Equal(ExactSchema, fromFile.OpenApiDocumentation.GetDocumentation("GET", "/a")!.Responses["200"].Content["application/json"].Schema!.ToJsonString(), "settings file");

                    ApiEndpointConfig stored = new ApiEndpointConfig("e");
                    EndpointPolicySet.ApplyJson(EndpointPolicySet.ToJson(ep), stored);
                    Check.Equal(ExactSchema, stored.OpenApiDocumentation.GetDocumentation("GET", "/a")!.Responses["200"].Content["application/json"].Schema!.ToJsonString(), "policies_json");

                    System.Reflection.FieldInfo field = typeof(ManagementService).GetField("_JsonOptions", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                    JsonSerializerOptions api = (JsonSerializerOptions)field.GetValue(null)!;
                    ApiEndpointConfig fromApi = JsonSerializer.Deserialize<ApiEndpointConfig>(JsonSerializer.Serialize(stored, api), api)!;
                    Check.Equal(PolicyCloner.EndpointSignature(stored), PolicyCloner.EndpointSignature(fromApi), "management API");
                    Check.Equal(ExactSchema, fromApi.OpenApiDocumentation.GetDocumentation("GET", "/a")!.Responses["200"].Content["application/json"].Schema!.ToJsonString(), "management API schema");

                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.OpenApi.Schemas["Order"] = Schema(ExactSchema);
                    SwitchboardSettings back = file.DeserializeJson<SwitchboardSettings>(file.SerializeJson(settings, true));
                    Check.Equal(ExactSchema, back.OpenApi.Schemas["Order"].ToJsonString(), "OpenApi.Schemas in the settings file");
                }),

                PolicyTestKit.Case(s, "CopiedAndSigned", "Documentation is copied with the policies as an independent copy, and any change to it changes the reload signature", () =>
                {
                    ApiEndpoint ep = Endpoint("e", "GET", "/a", Documented("GET", "/a", Route("a", ExactSchema)));
                    ApiEndpointConfig config = SettingsImportService.MapEndpointToConfig(ep);
                    string before = PolicyCloner.EndpointSignature(config);
                    Check.Equal(before, PolicyCloner.EndpointSignature(ep), "same content");
                    ep.OpenApiDocumentation.GetDocumentation("GET", "/a")!.Responses["200"].Content["application/json"].Schema!["title"] = "changed";
                    Check.Equal(before, PolicyCloner.EndpointSignature(config), "the copy is independent");
                    Check.False(before == PolicyCloner.EndpointSignature(ep), "a change inside a schema changes the signature");
                    config.OpenApiDocumentation = null!;
                    Check.Equal(0, config.OpenApiDocumentation.Routes.Count, "null is empty documentation");
                    EndpointPolicySet set = new EndpointPolicySet { OpenApiDocumentation = null! };
                    Check.True(set.OpenApiDocumentation != null, "policy set never null");
                }),

                PolicyTestKit.Case(s, "RepeatedProperty", "A schema with a repeated property is refused when it is read, not later during a configuration reload", () =>
                {
                    string repeated = "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\",\"type\":\"integer\"}}}";
                    Check.Throws<ArgumentException>(() => new OpenApiMediaTypeDocumentation().Schema = Schema(repeated), "media type");
                    Check.Throws<ArgumentException>(() => new OpenApiParameterDocumentation().Schema = Schema(repeated), "parameter");
                    Check.Throws<ArgumentException>(() => new OpenApiDocumentSettings().Schemas = new Dictionary<string, JsonObject> { ["A"] = Schema(repeated) }, "reusable schema");
                    Check.Throws<ArgumentException>(() => JsonSerializer.Deserialize<OpenApiMediaTypeDocumentation>("{\"Schema\":" + repeated + "}"), "deserialized");
                    Check.Throws<ArgumentException>(() => JsonSerializer.Deserialize<OpenApiDocumentSettings>("{\"Schemas\":{\"A\":" + repeated + "}}"), "deserialized settings");
                }),

                PolicyTestKit.Case(s, "MethodCase", "A documented method is matched to its route without regard to case; the pattern must be equal", () =>
                {
                    OpenApiEndpointMetadata metadata = Documented("get", "/a", Route("lower"));
                    Check.Equal("lower", metadata.GetDocumentation("GET", "/a")?.Summary, "GET finds get");
                    Check.True(metadata.GetDocumentation("GET", "/A") == null, "pattern is exact");
                    Check.True(metadata.GetDocumentation("POST", "/a") == null, "other method");
                    Check.Equal(0, Validate(new List<ApiEndpoint> { Endpoint("e", "GET", "/a", metadata) }).Count, "no warning");
                }),

                PolicyTestKit.Case(s, "RouteNotFound", "OpenApiRouteNotFound names each documented method and pattern without a route, for either route group, and is not raised for an endpoint with no routes yet", () =>
                {
                    OpenApiEndpointMetadata metadata = Documented("GET", "/a", Route("a"));
                    metadata.Routes["GET"]["/typo"] = Route("typo");
                    metadata.Routes["POST"] = new Dictionary<string, OpenApiRouteDocumentation> { ["/a"] = Route("post"), ["/secure"] = Route("secure") };
                    ApiEndpoint ep = Endpoint("e", "GET", "/a", metadata);
                    ep.Authenticated.ParameterizedUrls["POST"] = new List<string> { "/secure" };
                    List<ConfigurationIssue> issues = Validate(new List<ApiEndpoint> { ep });
                    Check.Equal(RouteNotFound + "," + RouteNotFound, Codes(issues), "GET /typo and POST /a");
                    Check.True(issues.All(i => i.IsWarning && i.Endpoint == "e"), "warnings on the endpoint");
                    Check.Contains(issues[0].Message, "GET '/typo'", "names the entry");
                    Check.Contains(issues[1].Message, "POST '/a'", "names the entry");

                    ApiEndpoint bare = new ApiEndpoint { Identifier = "bare", OpenApiDocumentation = metadata };
                    Check.Equal("", Codes(Validate(new List<ApiEndpoint> { bare })), "no routes, no documentation warning");
                }),

                PolicyTestKit.Case(s, "SchemaNotFound", "OpenApiSchemaNotFound finds references at any depth of a schema, and only references", () =>
                {
                    Dictionary<string, JsonObject> schemas = new Dictionary<string, JsonObject>
                    {
                        ["Order"] = Schema("{\"type\":\"object\",\"properties\":{\"line\":{\"$ref\":\"#/components/schemas/Line\"}}}"),
                        ["Line.v1"] = Schema("{\"type\":\"object\"}")
                    };
                    Func<string, List<ConfigurationIssue>> check = schema =>
                        Validate(new List<ApiEndpoint> { Endpoint("e", "GET", "/a", Documented("GET", "/a", Route("a", schema))) }, schemas)
                            .Where(i => i.Endpoint != null).ToList();

                    Check.Equal("", Codes(check("{\"$ref\":\"#/components/schemas/Order\"}")), "present");
                    Check.Equal("", Codes(check("{\"$ref\":\"#/components/schemas/Line.v1/properties/x\"}")), "part of a present schema");
                    Check.Equal("", Codes(check("{\"$ref\":\"#/components/schemas/Line%2Ev1\"}")), "escaped name");
                    Check.Equal("", Codes(check("{\"$ref\":\"https://example.com/order.json\"}")), "another document is not checked");
                    Check.Equal("", Codes(check("{\"example\":{\"$ref\":\"#/components/schemas/No\"},\"enum\":[{\"$ref\":\"#/no\"}],\"properties\":{\"$ref\":{\"type\":\"string\"}}}")), "examples and a property named $ref");
                    Check.Equal(SchemaNotFound, Codes(check("{\"$ref\":\"#/components/schemas/order\"}")), "names are case sensitive");
                    Check.Equal(SchemaNotFound, Codes(check("{\"$ref\":\"#/definitions/Order\"}")), "wrong local path");
                    foreach (string nested in new string[]
                    {
                        "{\"items\":{\"$ref\":\"#/components/schemas/No\"}}",
                        "{\"properties\":{\"a\":{\"additionalProperties\":{\"$ref\":\"#/components/schemas/No\"}}}}",
                        "{\"allOf\":[{\"$ref\":\"#/components/schemas/Order\"},{\"not\":{\"$ref\":\"#/components/schemas/No\"}}]}",
                        "{\"oneOf\":[{\"$ref\":\"#/components/schemas/No\"},{\"items\":{\"$ref\":\"#/components/schemas/No\"}}]}"
                    })
                    {
                        List<ConfigurationIssue> issues = check(nested);
                        Check.Equal(SchemaNotFound, Codes(issues), "one warning for " + nested);
                        Check.Contains(issues[0].Message, "#/components/schemas/No", "names the reference");
                    }

                    List<ConfigurationIssue> own = Validate(new List<ApiEndpoint>(), schemas);
                    Check.Equal(SchemaNotFound, Codes(own), "reference between schemas");
                    Check.Contains(own[0].Message, "OpenApi.Schemas.Order", "names the schema");
                }),

                PolicyTestKit.Case(s, "ValidateCommand", "switchboard validate prints the warnings and the file stays valid (exit code 0)", () =>
                {
                    string path = Path.Combine(Path.GetTempPath(), "sb741_" + Guid.NewGuid().ToString("N") + ".json");
                    File.WriteAllText(path, "{\"Listeners\":{\"Http\":[{\"Id\":\"default\",\"Hostname\":\"127.0.0.1\",\"Port\":18000}]},"
                        + "\"Management\":{\"Hostname\":\"127.0.0.1\",\"Port\":19000},"
                        + "\"OpenApi\":{\"Enable\":true,\"Schemas\":{\"Order\":" + ExactSchema + "}},"
                        + "\"Origins\":[{\"Identifier\":\"o1\",\"Hostname\":\"127.0.0.1\",\"Port\":8001}],"
                        + "\"Endpoints\":[{\"Identifier\":\"api\",\"Unauthenticated\":{\"ParameterizedUrls\":{\"GET\":[\"/a\"]}},\"OriginServers\":[\"o1\"],"
                        + "\"OpenApiDocumentation\":{\"Routes\":{\"GET\":{\"/b\":{\"Responses\":{\"200\":{\"Content\":{\"application/json\":{\"Schema\":{\"$ref\":\"#/components/schemas/Nope\"}}}}}}}}}}]}");
                    try
                    {
                        using StringWriter o = new StringWriter();
                        using StringWriter e = new StringWriter();
                        int code = ValidateCommand.Run(path, false, o, e);
                        Check.Equal(0, code, "exit code; " + o + e);
                        Check.Contains(o.ToString(), "warning " + RouteNotFound, "route warning");
                        Check.Contains(o.ToString(), "warning " + SchemaNotFound, "schema warning");
                    }
                    finally
                    {
                        File.Delete(path);
                    }
                }),

                PolicyTestKit.Case(s, "ManagementSchema", "The management OpenAPI document describes OpenApiDocumentation, with a schema as an object and an example as any value", () =>
                {
                    JsonObject document = JsonNode.Parse(new SwitchboardOpenApiDocumentGenerator().GenerateManagementApiDocument())!.AsObject();
                    JsonNode schemas = document["components"]!["schemas"]!;
                    Check.Equal("#/components/schemas/OpenApiEndpointMetadata", (string?)schemas["ApiEndpointConfig"]!["properties"]!["OpenApiDocumentation"]!["$ref"], "endpoint property");
                    JsonNode media = schemas["OpenApiMediaTypeDocumentation"]!["properties"]!;
                    Check.Equal("object", (string?)media["Schema"]!["type"], "Schema is an object");
                    Check.True(media["Example"]!["type"] == null, "Example is any JSON value");
                    Check.Equal("#/components/schemas/OpenApiRouteDocumentation",
                        (string?)schemas["OpenApiEndpointMetadata"]!["properties"]!["Routes"]!["additionalProperties"]!["additionalProperties"]!["$ref"], "routes by method and pattern");
                }),
            });
        }

        #endregion

        #region Integration

        private static async Task<V6Response> MgmtAsync(ProxyHarness h, string method, string path, string? body = null)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl(Base + path)))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AdminToken);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return new V6Response { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false) };
                }
            }
        }

        private static async Task<JsonObject> DocumentAsync(ProxyHarness h)
        {
            return JsonNode.Parse(await _Http.GetStringAsync(h.ManagementUrl("/openapi.json")).ConfigureAwait(false))!.AsObject();
        }

        private static string? Summary(JsonObject document, string path, string method)
        {
            return (string?)document["paths"]![path]?[method]?["summary"];
        }

        private static string Body(string identifier, string summary)
        {
            return "{\"Identifier\":\"" + identifier + "\",\"Name\":\"" + identifier + "\",\"OpenApiDocumentation\":{\"Routes\":{\"GET\":{\"/v741/orders/{id}\":{\"OperationId\":\"getOrder\",\"Summary\":\""
                + summary + "\",\"Tags\":[\"Orders\"],\"Responses\":{\"200\":{\"Description\":\"The order\",\"Content\":{\"application/json\":{\"Schema\":" + ExactSchema + "}}}}}}}}}";
        }

        private static List<string> IssueCodes(V6Response validation, string endpoint)
        {
            JsonNode result = JsonNode.Parse(validation.Body)!;
            return result["warnings"]!.AsArray()
                .Where(w => (string?)w!["endpoint"] == endpoint)
                .Select(w => (string)w!["code"]!)
                .ToList();
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            return new TestSuiteDescriptor(s, "7.4.1 OpenAPI documentation (integration)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.AsyncCase(s, "ApiLifecycle", "Documentation created through the API is returned, stored, live in /openapi.json, updated, removed with its route, and still there after a restart", async () =>
                {
                    ProxyHarness first = new ProxyHarness(new string[] { "o1" }, enableManagement: true);
                    TestDatabaseLease? database = null;
                    ProxyHarness? second = null;
                    try
                    {
                        await first.StartAsync().ConfigureAwait(false);
                        database = first.Database;
                        V6Response created = await MgmtAsync(first, "POST", "/endpoints", Body("orders", "one")).ConfigureAwait(false);
                        Check.Equal(201, created.Status, "create: " + created.Body);
                        Check.Equal(ExactSchema, JsonNode.Parse(created.Body)!["OpenApiDocumentation"]!["Routes"]!["GET"]!["/v741/orders/{id}"]!["Responses"]!["200"]!["Content"]!["application/json"]!["Schema"]!.ToJsonString(), "returned exactly");

                        V6Response validation = await MgmtAsync(first, "POST", "/config/validate").ConfigureAwait(false);
                        Check.False(IssueCodes(validation, "orders").Contains(RouteNotFound), "no warning before the endpoint has routes");

                        Check.Equal(201, (await MgmtAsync(first, "POST", "/routes", "{\"EndpointIdentifier\":\"orders\",\"HttpMethod\":\"GET\",\"UrlPattern\":\"/v741/orders/{id}\"}").ConfigureAwait(false)).Status, "route");
                        await first.Daemon!.ReloadConfigurationAsync().ConfigureAwait(false);
                        JsonObject document = await DocumentAsync(first).ConfigureAwait(false);
                        Check.Equal("one", Summary(document, "/v741/orders/{id}", "get"), "live without a restart");
                        Check.Equal(ExactSchema, document["paths"]!["/v741/orders/{id}"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!.ToJsonString(), "schema in the document");

                        Check.Equal(200, (await MgmtAsync(first, "PUT", "/endpoints/orders", Body("orders", "two")).ConfigureAwait(false)).Status, "update");
                        await first.Daemon!.ReloadConfigurationAsync().ConfigureAwait(false);
                        Check.Equal("two", Summary(await DocumentAsync(first).ConfigureAwait(false), "/v741/orders/{id}", "get"), "only the documentation changed, and the document followed");

                        second = new ProxyHarness(new string[] { "o2" }, enableManagement: true, database: database);
                        await second.StartAsync().ConfigureAwait(false);
                        Check.Equal("two", Summary(await DocumentAsync(second).ConfigureAwait(false), "/v741/orders/{id}", "get"), "a new process reads it from the database");

                        Check.Equal(204, (await MgmtAsync(first, "DELETE", "/endpoints/orders").ConfigureAwait(false)).Status, "delete");
                        await first.Daemon!.ReloadConfigurationAsync().ConfigureAwait(false);
                        await second.Daemon!.ReloadConfigurationAsync().ConfigureAwait(false);
                        Check.True(Summary(await DocumentAsync(first).ConfigureAwait(false), "/v741/orders/{id}", "get") == null, "gone here");
                        Check.True(Summary(await DocumentAsync(second).ConfigureAwait(false), "/v741/orders/{id}", "get") == null, "gone on the instance that did not make the change");
                    }
                    finally
                    {
                        if (second != null) second.Dispose();
                        first.Dispose();
                    }
                }),

                PolicyTestKit.AsyncCase(s, "PollMakesItLive", "The background reload alone brings a new route into the document", async () =>
                {
                    ProxyHarness h = new ProxyHarness(new string[] { "o1" }, enableManagement: true);
                    try
                    {
                        await h.StartAsync().ConfigureAwait(false);
                        Check.Equal(201, (await MgmtAsync(h, "POST", "/endpoints", Body("orders", "polled")).ConfigureAwait(false)).Status, "create");
                        Check.Equal(201, (await MgmtAsync(h, "POST", "/routes", "{\"EndpointIdentifier\":\"orders\",\"HttpMethod\":\"GET\",\"UrlPattern\":\"/v741/orders/{id}\"}").ConfigureAwait(false)).Status, "route");
                        DateTime deadline = DateTime.UtcNow.AddSeconds(60);
                        string? summary = null;
                        while (summary != "polled" && DateTime.UtcNow < deadline)
                        {
                            await Task.Delay(250).ConfigureAwait(false);
                            summary = Summary(await DocumentAsync(h).ConfigureAwait(false), "/v741/orders/{id}", "get");
                        }
                        Check.Equal("polled", summary, "in the document after a poll");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),

                PolicyTestKit.AsyncCase(s, "SettingsAndValidation", "PUT /settings makes OpenApi.Schemas and the title live at once and keeps them in GET /settings; POST /config/validate reports both warnings with their fields", async () =>
                {
                    ProxyHarness h = new ProxyHarness(new string[] { "o1" }, enableManagement: true);
                    try
                    {
                        await h.StartAsync().ConfigureAwait(false);
                        JsonObject posted = new JsonObject
                        {
                            ["Endpoints"] = new JsonArray(JsonNode.Parse("{\"Identifier\":\"e\",\"OpenApiDocumentation\":{\"Routes\":{\"GET\":{\"/a\":{\"Parameters\":[{\"Name\":\"q\",\"Schema\":{\"$ref\":\"#/components/schemas/Order\"}}]}},\"PUT\":{\"/a\":{}}}}}")),
                            ["Routes"] = new JsonArray(JsonNode.Parse("{\"EndpointIdentifier\":\"e\",\"HttpMethod\":\"GET\",\"UrlPattern\":\"/a\"}"))
                        };
                        V6Response before = await MgmtAsync(h, "POST", "/config/validate", posted.ToJsonString()).ConfigureAwait(false);
                        Check.Equal(200, before.Status, before.Body);
                        JsonArray warnings = JsonNode.Parse(before.Body)!["warnings"]!.AsArray();
                        JsonNode? route = warnings.FirstOrDefault(w => (string?)w!["code"] == RouteNotFound);
                        JsonNode? schema = warnings.FirstOrDefault(w => (string?)w!["code"] == SchemaNotFound);
                        Check.Equal("e PUT /a", (string?)route?["endpoint"] + " " + (string?)route?["method"] + " " + (string?)route?["pattern"], "route warning");
                        Check.Equal("#/components/schemas/Order", (string?)schema?["reference"], "schema warning");
                        Check.Equal("OpenApiDocumentation.Routes[GET][/a].Parameters[0].Schema", (string?)schema?["field"], "schema field");
                        Check.True((bool)JsonNode.Parse(before.Body)!["valid"]!, "warnings leave the configuration valid");

                        JsonObject settings = JsonNode.Parse((await MgmtAsync(h, "GET", "/settings").ConfigureAwait(false)).Body)!.AsObject();
                        settings["OpenApi"]!["Title"] = "Renamed";
                        settings["OpenApi"]!["DocumentPath"] = "/elsewhere.json";
                        settings["OpenApi"]!["Schemas"] = new JsonObject { ["Order"] = JsonNode.Parse(ExactSchema) };
                        V6Response put = await MgmtAsync(h, "PUT", "/settings", settings.ToJsonString()).ConfigureAwait(false);
                        Check.Equal(200, put.Status, put.Body);
                        Check.Equal(ExactSchema, JsonNode.Parse(put.Body)!["OpenApi"]!["Schemas"]!["Order"]!.ToJsonString(), "settings response");

                        JsonObject document = await DocumentAsync(h).ConfigureAwait(false);
                        Check.Equal(ExactSchema, document["components"]!["schemas"]!["Order"]!.ToJsonString(), "components.schemas");
                        Check.Equal("Renamed", (string?)document["info"]!["title"], "title");
                        Check.True(document["paths"]!["/openapi.json"] != null && document["paths"]!["/elsewhere.json"] == null, "the served path, which needs a restart to change");

                        V6Response after = await MgmtAsync(h, "POST", "/config/validate", posted.ToJsonString()).ConfigureAwait(false);
                        Check.Equal(RouteNotFound, String.Join(",", IssueCodes(after, "e")), "the schema exists now");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),

                PolicyTestKit.AsyncCase(s, "ApplyWhileReading", "ApplyConfigurationAsync makes its documentation live before it returns, while other requests read the document, and returns the warnings", async () =>
                {
                    ProxyHarness h = new ProxyHarness(new string[] { "o1" }, enableManagement: true);
                    try
                    {
                        await h.StartAsync().ConfigureAwait(false);
                        using CancellationTokenSource stop = new CancellationTokenSource();
                        List<Task<int>> readers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
                        {
                            int read = 0;
                            while (!stop.IsCancellationRequested)
                            {
                                JsonObject document = await DocumentAsync(h).ConfigureAwait(false);
                                if ((string?)document["openapi"] != "3.0.3") throw new InvalidOperationException("broken document");
                                read++;
                            }
                            return read;
                        })).ToList();

                        for (int i = 0; i < 10; i++)
                        {
                            SwitchboardConfiguration c = SwitchboardConfiguration.FromSettings(h.Settings);
                            OpenApiEndpointMetadata metadata = Documented("GET", "/v741/apply", Route("round " + i, ExactSchema));
                            metadata.Routes["GET"]["/v741/none"] = Route("none");
                            c.Endpoints = new List<ApiEndpoint> { Endpoint("applied", "GET", "/v741/apply", metadata) };
                            c.Endpoints[0].OriginServers = new List<string> { "o1" };
                            List<ConfigurationIssue> warnings = await h.Daemon!.ApplyConfigurationAsync(c).ConfigureAwait(false);
                            Check.Equal(1, warnings.Count(w => w.Code == RouteNotFound), "warning returned");
                            Check.Equal("round " + i, Summary(await DocumentAsync(h).ConfigureAwait(false), "/v741/apply", "get"), "live when the apply returns");
                        }

                        stop.Cancel();
                        int[] counts = await Task.WhenAll(readers).ConfigureAwait(false);
                        Check.True(counts.All(n => n > 0), "every reader read documents");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),
            });
        }

        #endregion
    }
}
