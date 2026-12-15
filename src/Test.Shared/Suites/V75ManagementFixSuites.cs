#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.5.0: management API answers for duplicates, unknown records, and credentials sent back as read; the read-only flag
    /// of <c>GET /me</c>; the DNS-01 check of the settings validator; and the favicon from another working directory.
    /// </summary>
    public static class V75ManagementFixSuites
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

        private const string UnitId = "V75Unit_SettingsValidator";
        private const string IntId = "V75Int_ManagementFixes";
        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(UnitId, "7.5.0 settings validator", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(UnitId, "Dns01NeedsProvider", "ACME DNS-01 without a provider is an error; with one it is not", () =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.Acme.Enable = true;
                    settings.Acme.AcceptTermsOfService = true;
                    settings.Acme.HostNames = new List<string> { "*.example.com" };
                    settings.Acme.ChallengeType = AcmeChallengeTypeEnum.Dns01;
                    Check.True(SwitchboardSettingsValidator.Validate(settings).Any(i => !i.IsWarning && i.Message.Contains("Acme.Dns.Provider", StringComparison.Ordinal)), "the missing provider is an error");
                    settings.Acme.Dns.Provider = AcmeDnsProviderEnum.Cloudflare;
                    settings.Acme.Dns.Cloudflare.ApiToken = "token";
                    Check.False(SwitchboardSettingsValidator.Validate(settings).Any(i => i.Message.Contains("Acme.Dns", StringComparison.Ordinal)), "no DNS error with a provider");
                })
            });
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            return new TestSuiteDescriptor(IntId, "7.5.0 management API fixes", new List<TestCaseDescriptor>
            {
                Case("Duplicates", "A duplicate origin, endpoint, user, or blocked header is 409 without a database message", async h =>
                {
                    Dictionary<string, JsonObject> bodies = new Dictionary<string, JsonObject>
                    {
                        ["/origins"] = new JsonObject { ["Identifier"] = "dup", ["Hostname"] = "127.0.0.1", ["Port"] = 1 },
                        ["/endpoints"] = new JsonObject { ["Identifier"] = "dup" },
                        ["/users"] = new JsonObject { ["Username"] = "dup", ["Email"] = "dup@example.com" },
                        ["/headers"] = new JsonObject { ["HeaderName"] = "x-dup" }
                    };
                    foreach (KeyValuePair<string, JsonObject> entry in bodies)
                    {
                        Check.Equal(201, (await SendAsync(h, "POST", entry.Key, entry.Value).ConfigureAwait(false)).Status, entry.Key + " first");
                        ApiReply second = await SendAsync(h, "POST", entry.Key, entry.Value).ConfigureAwait(false);
                        Check.Equal(409, second.Status, entry.Key + " duplicate");
                        Check.Equal("Conflict", (string)second.Json["Error"]!, entry.Key + " error code");
                        Check.False(second.Json.ToJsonString().Contains("constraint", StringComparison.OrdinalIgnoreCase), entry.Key + " has no database message");
                    }
                }),

                Case("UnknownRecords", "PUT on an unknown route, rewrite, or user is 404 and creates nothing", async h =>
                {
                    Check.Equal(201, (await SendAsync(h, "POST", "/endpoints", new JsonObject { ["Identifier"] = "known" }).ConfigureAwait(false)).Status, "endpoint");
                    Check.Equal(404, (await SendAsync(h, "PUT", "/routes/999999", new JsonObject { ["EndpointIdentifier"] = "known", ["HttpMethod"] = "GET", ["UrlPattern"] = "/x" }).ConfigureAwait(false)).Status, "route");
                    Check.Equal(404, (await SendAsync(h, "PUT", "/rewrites/999999", new JsonObject { ["EndpointIdentifier"] = "known", ["SourcePattern"] = "/a", ["TargetPattern"] = "/b" }).ConfigureAwait(false)).Status, "rewrite");
                    string unknown = Guid.NewGuid().ToString();
                    Check.Equal(404, (await SendAsync(h, "PUT", "/users/" + unknown, new JsonObject { ["Username"] = "ghost", ["Email"] = "ghost@example.com" }).ConfigureAwait(false)).Status, "user");
                    Check.Equal(404, (await SendAsync(h, "GET", "/users/" + unknown, null).ConfigureAwait(false)).Status, "user not created");
                }),

                Case("CredentialRoundTrip", "A credential sent back as GET returned it keeps its token; an unknown user is 400; /me says read-only", async h =>
                {
                    string user = (string)(await SendAsync(h, "POST", "/users", new JsonObject { ["Username"] = "boss", ["Email"] = "boss@example.com", ["IsAdmin"] = true }).ConfigureAwait(false)).Json["GUID"]!;
                    JsonObject created = (await SendAsync(h, "POST", "/credentials", new JsonObject { ["UserGUID"] = user, ["Name"] = "c" }).ConfigureAwait(false)).Json;
                    string token = (string)created["BearerToken"]!;
                    string path = "/credentials/" + (string)created["GUID"]!;
                    JsonObject read = (await SendAsync(h, "GET", path, null).ConfigureAwait(false)).Json;
                    read["IsReadOnly"] = true;
                    read["BearerToken"] = "";
                    Check.Equal(200, (await SendAsync(h, "PUT", path, read).ConfigureAwait(false)).Status, "round trip");
                    ApiReply me = await SendAsync(h, "GET", "/me", null, token).ConfigureAwait(false);
                    Check.Equal(200, me.Status, "the token still works");
                    Check.True((bool)me.Json["isAdmin"]!, "an administrator");
                    Check.True((bool)me.Json["isReadOnly"]!, "with a read-only credential");
                    read["UserGUID"] = Guid.NewGuid().ToString();
                    Check.Equal(400, (await SendAsync(h, "PUT", path, read).ConfigureAwait(false)).Status, "unknown user");
                }),

                Case("Favicon", "The favicon is never a 500, whatever the working directory", async h =>
                {
                    using (HttpResponseMessage response = await _Http.GetAsync(h.Url("/favicon.ico")).ConfigureAwait(false))
                    {
                        bool present = File.Exists(Constants.FaviconFilename) || File.Exists(Path.Combine(AppContext.BaseDirectory, Constants.FaviconFilename));
                        Check.Equal(present ? 200 : 404, (int)response.StatusCode, "status");
                    }
                })
            });
        }

        private static TestCaseDescriptor Case(string caseId, string name, Func<ProxyHarness, Task> run)
        {
            return PolicyTestKit.AsyncCase(IntId, caseId, name, async () =>
            {
                using (ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true))
                {
                    await harness.StartAsync().ConfigureAwait(false);
                    await run(harness).ConfigureAwait(false);
                }
            });
        }

        private static async Task<ApiReply> SendAsync(ProxyHarness harness, string method, string path, JsonObject? body, string token = "sbadmin")
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), harness.ManagementUrl("/_sb/v1.0" + path)))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await _Http.SendAsync(request).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return new ApiReply((int)response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) as JsonObject ?? new JsonObject() : new JsonObject());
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
