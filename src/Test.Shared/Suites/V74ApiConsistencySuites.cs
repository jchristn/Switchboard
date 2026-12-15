#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0: the management API agrees with the settings file. <c>Database.Type</c> is a name in both (a number is still
    /// accepted on input), and an origin created through the API gets the settings-file defaults (<c>GET</c> health
    /// check, healthy threshold 2).
    /// </summary>
    public static class V74ApiConsistencySuites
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

        private const string UnitSuiteId = "V74Unit_ApiConsistency";
        private const string IntSuiteId = "V74Int_ApiConsistency";
        private const string AdminToken = "sbadmin";
        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        #endregion

        #region Suites

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            return new TestSuiteDescriptor(s, "7.4.0 management API and settings file agree (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "DatabaseTypeByName", "Database.Type serializes as its name and reads a name or the legacy number", () =>
                {
                    DatabaseSettings db = new DatabaseSettings();
                    string json = JsonSerializer.Serialize(db);
                    Check.Contains(json, "\"Type\":\"Sqlite\"", "written as a name");
                    Check.Equal(DatabaseTypeEnum.Postgres, JsonSerializer.Deserialize<DatabaseSettings>("{\"Type\":\"Postgres\"}")!.Type, "name");
                    Check.Equal(DatabaseTypeEnum.Postgres, JsonSerializer.Deserialize<DatabaseSettings>("{\"Type\":2}")!.Type, "legacy number");
                    Check.Equal(DatabaseTypeEnum.Sqlite, JsonSerializer.Deserialize<DatabaseSettings>("{\"Type\":0}")!.Type, "legacy zero");
                }),

                PolicyTestKit.Case(s, "OriginDefaultsMatch", "An API origin (OriginServerConfig) has the same defaults as a settings-file origin (OriginServer)", () =>
                {
                    OriginServerConfig api = new OriginServerConfig();
                    OriginServer file = new OriginServer();
                    Check.Equal("GET", api.HealthCheckMethod, "API health check method");
                    Check.Equal(file.HealthCheckMethod.ToString(), api.HealthCheckMethod, "health check method");
                    Check.Equal(2, api.HealthyThreshold, "API healthy threshold");
                    Check.Equal(file.HealthyThreshold, api.HealthyThreshold, "healthy threshold");
                    Check.Equal(file.UnhealthyThreshold, api.UnhealthyThreshold, "unhealthy threshold");
                    Check.Equal(file.HealthCheckIntervalMs, api.HealthCheckIntervalMs, "interval");
                    Check.Equal(file.HealthCheckUrl, api.HealthCheckUrl, "url");
                    Check.Equal(file.MaxParallelRequests, api.MaxParallelRequests, "max parallel");
                    Check.Equal(file.RateLimitRequestsThreshold, api.RateLimitRequestsThreshold, "rate limit");
                }),
            });
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            return new TestSuiteDescriptor(s, "7.4.0 management API and settings file agree (integration)", new List<TestCaseDescriptor>
            {
                Case(s, "SettingsDatabaseType", "GET /settings returns Database.Type as a name; PUT /settings accepts the name and the number", async h =>
                {
                    JsonObject settings;
                    using (HttpResponseMessage r = await SendAsync(HttpMethod.Get, h.ManagementUrl("/_sb/v1.0/settings"), null).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)r.StatusCode, "GET /settings");
                        settings = (JsonObject)JsonNode.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false))!;
                    }
                    Check.Equal(h.Settings.Database.Type.ToString(), settings["Database"]!["Type"]!.GetValue<string>(), "name (the test provider's database type)");

                    using (HttpResponseMessage r = await SendAsync(HttpMethod.Put, h.ManagementUrl("/_sb/v1.0/settings"), settings.ToJsonString()).ConfigureAwait(false))
                        Check.Equal(200, (int)r.StatusCode, "PUT with the name: " + await r.Content.ReadAsStringAsync().ConfigureAwait(false));

                    settings["Database"]!["Type"] = (int)h.Settings.Database.Type;
                    using (HttpResponseMessage r = await SendAsync(HttpMethod.Put, h.ManagementUrl("/_sb/v1.0/settings"), settings.ToJsonString()).ConfigureAwait(false))
                        Check.Equal(200, (int)r.StatusCode, "PUT with the number: " + await r.Content.ReadAsStringAsync().ConfigureAwait(false));
                }),

                Case(s, "OriginDefaults", "An origin created through the API without health check fields gets GET and a healthy threshold of 2", async h =>
                {
                    string body = "{\"Identifier\":\"defaults-origin\",\"Hostname\":\"127.0.0.1\",\"Port\":9}";
                    using (HttpResponseMessage r = await SendAsync(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/origins"), body).ConfigureAwait(false))
                        Check.Equal(201, (int)r.StatusCode, "created: " + await r.Content.ReadAsStringAsync().ConfigureAwait(false));
                    using (HttpResponseMessage r = await SendAsync(HttpMethod.Get, h.ManagementUrl("/_sb/v1.0/origins/defaults-origin"), null).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)r.StatusCode, "read back");
                        JsonObject origin = (JsonObject)JsonNode.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false))!;
                        Check.Equal("GET", origin["HealthCheckMethod"]!.GetValue<string>(), "method");
                        Check.Equal(2, origin["HealthyThreshold"]!.GetValue<int>(), "healthy threshold");
                    }
                }),
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string suiteId, string caseId, string name, Func<ProxyHarness, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, async ct =>
            {
                ProxyHarness h = new ProxyHarness(V6IntKit.Names(1), enableManagement: true);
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

        private static async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? json)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AdminToken);
            if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return await _Http.SendAsync(request).ConfigureAwait(false);
        }

        #endregion
    }
}
