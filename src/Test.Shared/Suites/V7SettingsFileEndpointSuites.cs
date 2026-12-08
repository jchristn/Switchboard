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
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 L3.6 (D26): endpoints from the settings file stay the source of truth. The management API reports where each
    /// endpoint is defined (<see cref="ApiEndpointConfig.Source"/>) and refuses to update or delete a settings-file
    /// endpoint with 409 <see cref="ApiErrorEnum.SettingsFileEndpoint"/>, whose message never names the file.
    /// Database endpoints stay editable.
    /// </summary>
    public static class V7SettingsFileEndpointSuites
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

        /// <summary>
        /// The exact message of the refusal (D26).
        /// </summary>
        public const string ExpectedMessage = "The specified endpoint is hard-coded in the system's configuration file and cannot be edited via the API.";

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_SettingsFileEndpoints";
        private const string IntSuiteId = "V7Int_SettingsFileEndpoints";
        private const string Base = "/_sb/v1.0";
        private const string FileEndpoint = "test-endpoint";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "ErrorCode", "SettingsFileEndpoint is 409 with the exact message, which does not name the file", () =>
                {
                    ApiErrorResponse error = new ApiErrorResponse(ApiErrorEnum.SettingsFileEndpoint);
                    Check.Equal(409, error.StatusCode, "status");
                    Check.Equal(ExpectedMessage, error.Message, "message");
                    Check.False(error.Message.Contains("sb.json", StringComparison.OrdinalIgnoreCase), "file not named");
                    JsonNode json = JsonNode.Parse(JsonSerializer.Serialize(error))!;
                    Check.Equal("SettingsFileEndpoint", json["Error"]!.GetValue<string>(), "error code serialized by name");
                }),
                PolicyTestKit.Case(s, "SourceDefaultAndJson", "ApiEndpointConfig.Source defaults to Database and serializes by name", () =>
                {
                    ApiEndpointConfig config = new ApiEndpointConfig("ep");
                    Check.Equal(ConfigurationSourceEnum.Database, config.Source, "default");
                    config.Source = ConfigurationSourceEnum.SettingsFile;
                    string text = JsonSerializer.Serialize(config);
                    Check.Contains(text, "\"Source\":\"SettingsFile\"", "serialized by name");
                    ApiEndpointConfig back = JsonSerializer.Deserialize<ApiEndpointConfig>(text)!;
                    Check.Equal(ConfigurationSourceEnum.SettingsFile, back.Source, "round trip");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Settings-file endpoints (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                V6IntKit.Case(s, "SourceReported", "GET and enumerate report SettingsFile for a settings-file endpoint and Database for one created through the API", 1, null, async h =>
                {
                    V6Response created = await Mgmt(h, HttpMethod.Post, "/endpoints", NewEndpoint("db-ep")).ConfigureAwait(false);
                    V6IntKit.Status(201, created, "create");
                    Check.Equal("Database", SourceOf(created.Body), "create response");

                    V6Response list = await Mgmt(h, HttpMethod.Get, "/endpoints?maxResults=1000", null).ConfigureAwait(false);
                    V6IntKit.Status(200, list, "list");
                    JsonArray objects = JsonNode.Parse(list.Body)!["Objects"]!.AsArray();
                    Check.Equal("SettingsFile", SourceOf(objects, FileEndpoint), "listed settings-file endpoint");
                    Check.Equal("Database", SourceOf(objects, "db-ep"), "listed database endpoint");

                    V6Response enumerated = await Mgmt(h, HttpMethod.Post, "/endpoints/enumerate", "{}").ConfigureAwait(false);
                    V6IntKit.Status(200, enumerated, "enumerate");
                    Check.Equal("SettingsFile", SourceOf(JsonNode.Parse(enumerated.Body)!["Objects"]!.AsArray(), FileEndpoint), "enumerated");

                    V6Response file = await Mgmt(h, HttpMethod.Get, "/endpoints/" + DeterministicGuid.FromString(FileEndpoint), null).ConfigureAwait(false);
                    V6IntKit.Status(200, file, "get settings-file endpoint");
                    Check.Equal("SettingsFile", SourceOf(file.Body), "get settings-file endpoint");

                    V6Response db = await Mgmt(h, HttpMethod.Get, "/endpoints/" + DeterministicGuid.FromString("db-ep"), null).ConfigureAwait(false);
                    Check.Equal("Database", SourceOf(db.Body), "get database endpoint");
                }, enableManagement: true),

                V6IntKit.Case(s, "UpdateRefused", "PUT on a settings-file endpoint is 409 SettingsFileEndpoint with the exact message, and nothing is stored", 1, null, async h =>
                {
                    string url = "/endpoints/" + DeterministicGuid.FromString(FileEndpoint);
                    V6Response get = await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false);
                    V6IntKit.Status(200, get, "get");
                    JsonObject config = JsonNode.Parse(get.Body)!.AsObject();
                    string? name = config["Name"]?.GetValue<string>();
                    config["Name"] = "changed through the API";
                    config["Source"] = "Database";

                    V6Response put = await Mgmt(h, HttpMethod.Put, url, config.ToJsonString()).ConfigureAwait(false);
                    AssertRefused(put, "update");

                    V6Response after = await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false);
                    Check.Equal(name, JsonNode.Parse(after.Body)!["Name"]?.GetValue<string>(), "name unchanged");
                }, enableManagement: true),

                V6IntKit.Case(s, "DeleteRefused", "DELETE on a settings-file endpoint is 409 SettingsFileEndpoint with the exact message; the endpoint stays stored and serving", 1, null, async h =>
                {
                    string url = "/endpoints/" + DeterministicGuid.FromString(FileEndpoint);
                    V6Response del = await Mgmt(h, HttpMethod.Delete, url, null).ConfigureAwait(false);
                    AssertRefused(del, "delete");
                    V6IntKit.Status(200, await Mgmt(h, HttpMethod.Get, url, null).ConfigureAwait(false), "still stored");
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/unauthenticated").ConfigureAwait(false), "still serving");
                }, enableManagement: true),

                V6IntKit.Case(s, "DatabaseEndpointEditable", "An endpoint created through the API can still be updated and deleted", 1, null, async h =>
                {
                    ApiEndpointConfig e = NewEndpoint("db-edit");
                    V6IntKit.Status(201, await Mgmt(h, HttpMethod.Post, "/endpoints", e).ConfigureAwait(false), "create");
                    e.Name = "edited";
                    V6Response put = await Mgmt(h, HttpMethod.Put, "/endpoints/" + e.GUID, e).ConfigureAwait(false);
                    V6IntKit.Status(200, put, "update");
                    Check.Equal("edited", JsonNode.Parse(put.Body)!["Name"]!.GetValue<string>(), "updated name returned");
                    Check.Equal("Database", SourceOf(put.Body), "update response source");
                    V6IntKit.Status(204, await Mgmt(h, HttpMethod.Delete, "/endpoints/" + e.GUID, null).ConfigureAwait(false), "delete");
                    V6IntKit.Status(404, await Mgmt(h, HttpMethod.Get, "/endpoints/" + e.GUID, null).ConfigureAwait(false), "gone");
                }, enableManagement: true),

                V6IntKit.Case(s, "OpenApiDocumented", "The OpenAPI document lists Source on ApiEndpointConfig and 409 on endpoint PUT and DELETE", 1, null, async h =>
                {
                    V6Response doc = await V6IntKit.SendUrlAsync(h.ManagementUrl(Base + "/openapi.json"), HttpMethod.Get, null, null).ConfigureAwait(false);
                    V6IntKit.Status(200, doc, "openapi");
                    JsonNode root = JsonNode.Parse(doc.Body)!;
                    JsonNode? properties = root["components"]?["schemas"]?["ApiEndpointConfig"]?["properties"];
                    Check.True(properties != null, "ApiEndpointConfig schema");
                    JsonNode? source = properties!["Source"];
                    Check.True(source != null, "Source property: " + properties.ToJsonString());
                    Check.Equal("Database,SettingsFile", String.Join(",", source!["enum"]!.AsArray().Select(x => x!.GetValue<string>())), "source values");
                    JsonNode? item = root["paths"]?[Base + "/endpoints/{guid}"];
                    Check.True(item != null, "endpoint item path");
                    Check.True(item!["put"]?["responses"]?["409"] != null, "PUT 409: " + item.ToJsonString());
                    Check.True(item["delete"]?["responses"]?["409"] != null, "DELETE 409");
                    Check.False(item.ToJsonString().Contains("sb.json", StringComparison.OrdinalIgnoreCase), "file not named");
                }, enableManagement: true)
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Settings-file endpoints (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static ApiEndpointConfig NewEndpoint(string id)
        {
            return new ApiEndpointConfig(id) { Name = id, LoadBalancingMode = "RoundRobin" };
        }

        private static void AssertRefused(V6Response resp, string label)
        {
            V6IntKit.Status(409, resp, label);
            JsonNode body = JsonNode.Parse(resp.Body)!;
            Check.Equal("SettingsFileEndpoint", body["Error"]!.GetValue<string>(), label + " error code");
            Check.Equal(ExpectedMessage, body["Message"]!.GetValue<string>(), label + " message");
            Check.Equal(409, body["StatusCode"]!.GetValue<int>(), label + " status in body");
            Check.False(resp.Body.Contains("sb.json", StringComparison.OrdinalIgnoreCase), label + " does not name the file");
        }

        private static string? SourceOf(string body)
        {
            return JsonNode.Parse(body)!["Source"]?.GetValue<string>();
        }

        private static string? SourceOf(JsonArray objects, string identifier)
        {
            JsonNode? match = objects.FirstOrDefault(o => o!["Identifier"]?.GetValue<string>() == identifier);
            Check.True(match != null, "endpoint listed: " + identifier);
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
