#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.1: a caller who is not an administrator cannot become one through users, credentials, or settings, and a
    /// <c>PUT /settings</c> body that leaves out the admin token or the database keeps the current ones.
    /// </summary>
    public static class V741AdminProtectionSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { Suite() };

        #endregion

        #region Private-Members

        private const string SuiteId = "V741Int_AdminProtection";
        private const string Base = "/_sb/v1.0";
        private const string AdminToken = "sbadmin";
        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor Suite()
        {
            return new TestSuiteDescriptor(SuiteId, "7.4.1 only administrators can grant or use administrator rights", new List<TestCaseDescriptor>
            {
                Case("Users", "A non-admin writer cannot create, promote to, change, or delete an administrator, and still manages other users", async (h, writer, ownGuid) =>
                {
                    Check.Equal(403, (await SendAsync(h, writer, "POST", "/users", User("evil", true)).ConfigureAwait(false)).Status, "create an administrator");
                    ApiReply promote = await SendAsync(h, writer, "PUT", "/users/" + ownGuid, User("writer", true)).ConfigureAwait(false);
                    Check.Equal(403, promote.Status, "promote self");
                    Check.Equal(403, (int)promote.Json["StatusCode"]!, "the body's StatusCode matches the response");
                    Check.False((bool)(await SendAsync(h, AdminToken, "GET", "/users/" + ownGuid, null).ConfigureAwait(false)).Json["IsAdmin"]!, "still not an administrator");

                    string admin = Guid(await SendAsync(h, AdminToken, "POST", "/users", User("boss", true)).ConfigureAwait(false));
                    Check.Equal(403, (await SendAsync(h, writer, "PUT", "/users/" + admin, User("boss", false)).ConfigureAwait(false)).Status, "demote an administrator");
                    Check.Equal(403, (await SendAsync(h, writer, "DELETE", "/users/" + admin, null).ConfigureAwait(false)).Status, "delete an administrator");
                    Check.True((bool)(await SendAsync(h, AdminToken, "GET", "/users/" + admin, null).ConfigureAwait(false)).Json["IsAdmin"]!, "the administrator is unchanged");

                    string other = Guid(await SendAsync(h, writer, "POST", "/users", User("plain", false)).ConfigureAwait(false));
                    Check.Equal(200, (await SendAsync(h, writer, "PUT", "/users/" + other, User("plain2", false)).ConfigureAwait(false)).Status, "update a plain user");
                    Check.Equal(204, (await SendAsync(h, writer, "DELETE", "/users/" + other, null).ConfigureAwait(false)).Status, "delete a plain user");
                    Check.Equal(200, (await SendAsync(h, AdminToken, "PUT", "/users/" + ownGuid, User("writer", true)).ConfigureAwait(false)).Status, "an administrator can promote");
                }),

                Case("Credentials", "A non-admin writer cannot create, take over, regenerate, or delete an administrator's credentials, and still manages others", async (h, writer, ownGuid) =>
                {
                    string admin = Guid(await SendAsync(h, AdminToken, "POST", "/users", User("boss", true)).ConfigureAwait(false));
                    string adminCredential = Guid(await SendAsync(h, AdminToken, "POST", "/credentials", Credential(admin, true)).ConfigureAwait(false));

                    Check.Equal(403, (await SendAsync(h, writer, "POST", "/credentials", Credential(admin, false)).ConfigureAwait(false)).Status, "create for an administrator");
                    ApiReply regenerate = await SendAsync(h, writer, "POST", "/credentials/" + adminCredential + "/regenerate", null).ConfigureAwait(false);
                    Check.Equal(403, regenerate.Status, "regenerate an administrator's token");
                    Check.True(regenerate.Json["BearerToken"] == null, "no token in the refusal");
                    Check.Equal(403, (await SendAsync(h, writer, "PUT", "/credentials/" + adminCredential, Credential(admin, false)).ConfigureAwait(false)).Status, "make it writable");
                    Check.Equal(403, (await SendAsync(h, writer, "DELETE", "/credentials/" + adminCredential, null).ConfigureAwait(false)).Status, "delete it");

                    string own = Guid(await SendAsync(h, writer, "POST", "/credentials", Credential(ownGuid, false)).ConfigureAwait(false));
                    Check.Equal(403, (await SendAsync(h, writer, "PUT", "/credentials/" + own, Credential(admin, false)).ConfigureAwait(false)).Status, "hand an own credential to an administrator");
                    Check.Equal(200, (await SendAsync(h, writer, "POST", "/credentials/" + own + "/regenerate", null).ConfigureAwait(false)).Status, "regenerate an own credential");
                    Check.Equal(204, (await SendAsync(h, writer, "DELETE", "/credentials/" + own, null).ConfigureAwait(false)).Status, "delete an own credential");
                }),

                Case("Settings", "Only an administrator can update settings", async (h, writer, ownGuid) =>
                {
                    JsonObject settings = (await SendAsync(h, writer, "GET", "/settings", null).ConfigureAwait(false)).Json;
                    settings["Management"]!["AdminToken"] = "chosen-by-the-writer";
                    Check.Equal(403, (await SendAsync(h, writer, "PUT", "/settings", settings).ConfigureAwait(false)).Status, "non-admin update");
                    Check.Equal(401, (await SendAsync(h, "chosen-by-the-writer", "GET", "/me", null).ConfigureAwait(false)).Status, "the token was not changed");
                    Check.Equal(200, (await SendAsync(h, AdminToken, "GET", "/me", null).ConfigureAwait(false)).Status, "the admin token still works");
                }),

                Case("PartialSettingsKeepSecrets", "A settings body without the admin token, the database, or the TCP session history keeps the current ones", async (h, writer, ownGuid) =>
                {
                    JsonObject full = (await SendAsync(h, AdminToken, "GET", "/settings", null).ConfigureAwait(false)).Json;
                    full["Management"]!["AdminToken"] = "a-private-admin-token";
                    full["TcpSessionHistory"]!["RetentionDays"] = 99;
                    Check.Equal(200, (await SendAsync(h, AdminToken, "PUT", "/settings", full).ConfigureAwait(false)).Status, "set a private token");
                    string database = h.Settings.Database.Filename ?? "";
                    string type = h.Settings.Database.Type.ToString();

                    Check.Equal(200, (await SendAsync(h, "a-private-admin-token", "PUT", "/settings", new JsonObject { ["_note"] = "nothing else" }).ConfigureAwait(false)).Status, "a body with no section");
                    Check.Equal(200, (await SendAsync(h, "a-private-admin-token", "PUT", "/settings", new JsonObject { ["Management"] = new JsonObject { ["SessionLifetimeMinutes"] = 60 } }).ConfigureAwait(false)).Status, "a management section with no token");
                    Check.Equal("a-private-admin-token", h.Settings.Management.AdminToken, "the token is kept");
                    Check.Equal(database, h.Settings.Database.Filename ?? "", "the database file is kept");
                    Check.Equal(type, h.Settings.Database.Type.ToString(), "the database type is kept");
                    Check.Equal(99, h.Settings.TcpSessionHistory.RetentionDays, "the TCP session retention is kept");
                })
            });
        }

        private static TestCaseDescriptor Case(string caseId, string name, Func<ProxyHarness, string, string, Task> run)
        {
            return PolicyTestKit.AsyncCase(SuiteId, caseId, name, async () =>
            {
                using (ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true))
                {
                    await harness.StartAsync().ConfigureAwait(false);
                    string user = Guid(await SendAsync(harness, AdminToken, "POST", "/users", User("writer", false)).ConfigureAwait(false));
                    ApiReply credential = await SendAsync(harness, AdminToken, "POST", "/credentials", Credential(user, false)).ConfigureAwait(false);
                    await run(harness, (string)credential.Json["BearerToken"]!, user).ConfigureAwait(false);
                }
            });
        }

        private static JsonObject User(string name, bool isAdmin)
        {
            return new JsonObject { ["Username"] = name, ["Email"] = name + "@example.com", ["FirstName"] = "F", ["LastName"] = "L", ["Active"] = true, ["IsAdmin"] = isAdmin };
        }

        private static JsonObject Credential(string userGuid, bool readOnly)
        {
            return new JsonObject { ["UserGUID"] = userGuid, ["Name"] = "test", ["Active"] = true, ["IsReadOnly"] = readOnly };
        }

        private static string Guid(ApiReply created)
        {
            Check.Equal(201, created.Status, "created");
            return (string)created.Json["GUID"]!;
        }

        private static async Task<ApiReply> SendAsync(ProxyHarness harness, string token, string method, string path, JsonObject? body)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), harness.ManagementUrl(Base + path)))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await _Http.SendAsync(request).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    JsonObject json = text.Length > 0 ? JsonNode.Parse(text) as JsonObject ?? new JsonObject() : new JsonObject();
                    return new ApiReply((int)response.StatusCode, json);
                }
            }
        }

        private sealed class ApiReply
        {
            internal int Status { get; }
            internal JsonObject Json { get; }

            internal ApiReply(int status, JsonObject json)
            {
                Status = status;
                Json = json;
            }
        }

        #endregion
    }
}
