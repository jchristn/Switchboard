#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Acme;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
    using Switchboard.Core.Services;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 item C2: enumeration compliance. Every list in a single-object response is capped and reports its full count:
    /// drain followers, ACME names, the cache endpoint list, the <c>/config/validate</c> errors and warnings, and the
    /// error template count; <c>GET /settings</c> leaves out the entity lists and a PUT round trip keeps them; and
    /// <c>/tcp-endpoints/status</c> pages in the database.
    /// </summary>
    public static class V7EnumerationCapSuites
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

        private const string UnitSuiteId = "V7Unit_EnumerationCaps";
        private const string IntSuiteId = "V7Int_EnumerationCaps";
        private const string Base = "/_sb/v1.0";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromSeconds(5),
            UseProxy = false
        })
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "DrainFollowersCap", "Followers lists at most 100 HealthFrom followers in ordinal order while FollowerCount is the full count", () =>
                {
                    OriginServer src = new OriginServer { Identifier = "src", Name = "src", Hostname = "127.0.0.1", Port = 9 };
                    List<OriginServer> origins = new List<OriginServer> { src };
                    for (int i = 0; i < 130; i++)
                    {
                        string id = "f" + i.ToString("D3");
                        origins.Add(new OriginServer { Identifier = id, Name = id, Hostname = "127.0.0.1", Port = 9, HealthFrom = "src" });
                    }
                    OriginStateResolver.Resolve(origins);

                    OriginDrainStatus st = OriginDrainStatus.FromOrigin(src, origins);
                    Check.Equal(130, st.FollowerCount, "full count");
                    Check.Equal(OriginDrainStatus.MaxFollowers, st.Followers.Count, "capped list");
                    Check.Equal("f000", st.Followers[0], "ordinal order");
                    Check.Equal("f099", st.Followers[99], "first 100");

                    OriginDrainStatus few = OriginDrainStatus.FromOrigin(origins[1], origins);
                    Check.Equal(0, few.FollowerCount, "a follower has no followers");
                    Check.Equal(0, few.Followers.Count, "empty list");
                }),
                PolicyTestKit.AsyncCase(s, "AcmeNamesCap", "GET /acme lists at most 100 host names, skipped names, and certificate DNS names, with the full counts", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync();
                    try
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        for (int i = 0; i < 150; i++) settings.Acme.HostNames.Add("h" + i.ToString("D3") + ".sbtest.example");
                        for (int i = 0; i < 120; i++) settings.Acme.HostNames.Add("*.w" + i.ToString("D3") + ".sbtest.example");
                        byte[] key = new byte[32];
                        Array.Fill(key, (byte)0x22);
                        using AcmeCertificateService svc = new AcmeCertificateService(settings, new AcmeStore(db.Client.AcmeRecords, new TokenCipher(key)), null);
                        await svc.InitializeAsync();

                        AcmeStatus status = svc.Status();
                        Check.Equal(150, status.HostNameCount, "host name count");
                        Check.Equal(AcmeStatus.MaxListedNames, status.HostNames.Count, "host names capped");
                        Check.Equal("h000.sbtest.example", status.HostNames[0], "sorted");
                        Check.Equal(120, status.SkippedHostNameCount, "skipped count");
                        Check.Equal(AcmeStatus.MaxListedNames, status.SkippedHostNames.Count, "skipped capped");
                        Check.True(status.Certificate != null && status.Certificate.Placeholder, "placeholder served");
                        Check.Equal(150, status.Certificate!.DnsNameCount, "certificate DNS name count");
                        Check.Equal(AcmeStatus.MaxListedNames, status.Certificate.DnsNames.Count, "certificate DNS names capped");

                        Check.Equal(150, svc.DesiredHostNames().Count, "the service itself still sees every name");
                    }
                    finally
                    {
                        await db.DisposeAsync();
                    }
                }),
                PolicyTestKit.Case(s, "ErrorResponsesCap", "ErrorResponses holds at most 200 templates (one per status 400 to 599)", () =>
                {
                    List<ErrorResponseTemplate> ok = Enumerable.Range(400, 200).Select(c => new ErrorResponseTemplate { StatusCode = c, Body = "x" }).ToList();
                    Check.Equal(0, PolicyValidator.ValidateGlobal(null, null, ok).Count, "200 distinct templates are valid");
                    ok.Add(new ErrorResponseTemplate { StatusCode = 404, Body = "y" });
                    List<string> problems = PolicyValidator.ValidateGlobal(null, null, ok);
                    Check.True(problems.Any(p => p.Contains("ErrorResponses has 201 entries")), "count reported: " + String.Join("; ", problems));
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 enumeration caps (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(s, "ConfigValidateCaps", "POST /config/validate returns at most 1000 errors and 1000 warnings with full counts and a truncated flag", null, async h =>
                {
                    Resp small = await Mgmt(h, "POST", "/config/validate", null).ConfigureAwait(false);
                    Check.Equal(200, small.Status, "stored configuration: " + small.Body);
                    JsonNode sn = JsonNode.Parse(small.Body)!;
                    Check.False(sn["truncated"]!.GetValue<bool>(), "not truncated");
                    Check.Equal(sn["errors"]!.AsArray().Count, sn["errorCount"]!.GetValue<int>(), "error count matches the list");
                    Check.Equal(sn["warnings"]!.AsArray().Count, sn["warningCount"]!.GetValue<int>(), "warning count matches the list");

                    // Each endpoint has no routes (an error) and names a listener this instance does not run (a warning).
                    List<object> endpoints = new List<object>();
                    for (int i = 0; i < 1100; i++) endpoints.Add(new { Identifier = "cap" + i.ToString("D4"), Listeners = new List<string> { "absent" } });
                    Resp big = await Mgmt(h, "POST", "/config/validate", new { Endpoints = endpoints }).ConfigureAwait(false);
                    Check.Equal(200, big.Status, "posted configuration: " + big.Body.Substring(0, Math.Min(400, big.Body.Length)));
                    JsonNode bn = JsonNode.Parse(big.Body)!;
                    Check.False(bn["valid"]!.GetValue<bool>(), "invalid");
                    Check.True(bn["truncated"]!.GetValue<bool>(), "truncated");
                    Check.True(bn["errorCount"]!.GetValue<int>() >= 1100, "full error count: " + bn["errorCount"]);
                    Check.True(bn["warningCount"]!.GetValue<int>() >= 1100, "full warning count: " + bn["warningCount"]);
                    Check.Equal(ManagementService.MaxValidationIssues, bn["errors"]!.AsArray().Count, "errors capped");
                    Check.Equal(ManagementService.MaxValidationIssues, bn["warnings"]!.AsArray().Count, "warnings capped");

                    // One DuplicateOriginAddress warning naming 105 origins lists 100 of them.
                    List<object> origins = new List<object>();
                    for (int i = 0; i < 105; i++) origins.Add(new { Identifier = "dup" + i.ToString("D3"), Hostname = "dup.sbtest.example", Port = 8080 });
                    Resp dup = await Mgmt(h, "POST", "/config/validate", new { Origins = origins }).ConfigureAwait(false);
                    Check.Equal(200, dup.Status, "duplicate origins: " + dup.Body.Substring(0, Math.Min(400, dup.Body.Length)));
                    JsonNode warning = JsonNode.Parse(dup.Body)!["warnings"]!.AsArray().First(w => w!["code"]!.GetValue<string>() == "DuplicateOriginAddress")!;
                    Check.Equal(105, warning["originCount"]!.GetValue<int>(), "origin count");
                    Check.Equal(ManagementService.MaxValidationIssueOrigins, warning["origins"]!.AsArray().Count, "origins capped");
                    Check.Contains(warning["message"]!.GetValue<string>(), "and 5 more", "message names the rest by count");
                }),
                Case(s, "TcpStatusPagesInDatabase", "/tcp-endpoints/status pages in the database: counts, skip and token paging without gaps, search, and GET/POST parity", null, async h =>
                {
                    for (int i = 0; i < 7; i++)
                    {
                        string id = "st" + i.ToString("D2");
                        await h.Daemon!.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = id, Name = "status " + id, Listener = "lst" + i, OriginServers = new List<string> { "o1" } })).ConfigureAwait(false);
                    }

                    Resp first = await Mgmt(h, "GET", "/tcp-endpoints/status?maxResults=3&ordering=NameAscending", null).ConfigureAwait(false);
                    Check.Equal(200, first.Status, "status: " + first.Body);
                    EnumerationResult<TcpEndpointStatus> p1 = Parse<TcpEndpointStatus>(first.Body);
                    Check.Equal(7L, p1.TotalRecords, "total");
                    Check.Equal(3, p1.Objects.Count, "page size");
                    Check.Equal(4L, p1.RecordsRemaining, "remaining");
                    Check.False(p1.EndOfResults, "more");
                    Check.Equal("st00", p1.Objects[0].Identifier, "name order");
                    Check.False(p1.Objects[0].ListenerActive, "listener not on this instance");

                    List<string> seen = p1.Objects.Select(o => o.Identifier).ToList();
                    string? token = p1.ContinuationToken;
                    int pages = 1;
                    while (token != null)
                    {
                        Resp next = await Mgmt(h, "GET", "/tcp-endpoints/status?maxResults=3&ordering=NameAscending&continuationToken=" + Uri.EscapeDataString(token), null).ConfigureAwait(false);
                        EnumerationResult<TcpEndpointStatus> p = Parse<TcpEndpointStatus>(next.Body);
                        seen.AddRange(p.Objects.Select(o => o.Identifier));
                        token = p.ContinuationToken;
                        pages++;
                        Check.True(pages < 10, "terminates");
                    }
                    Check.Equal(3, pages, "three pages");
                    Check.Equal(String.Join(",", Enumerable.Range(0, 7).Select(i => "st" + i.ToString("D2"))), String.Join(",", seen), "no gaps, no duplicates");

                    Resp skipped = await Mgmt(h, "GET", "/tcp-endpoints/status?maxResults=3&skip=6&ordering=NameAscending", null).ConfigureAwait(false);
                    EnumerationResult<TcpEndpointStatus> last = Parse<TcpEndpointStatus>(skipped.Body);
                    Check.Equal(1, last.Objects.Count, "last page by skip");
                    Check.True(last.EndOfResults && last.ContinuationToken == null, "end");

                    Resp search = await Mgmt(h, "GET", "/tcp-endpoints/status?search=lst4", null).ConfigureAwait(false);
                    EnumerationResult<TcpEndpointStatus> found = Parse<TcpEndpointStatus>(search.Body);
                    Check.Equal(1L, found.TotalRecords, "search matches the listener");
                    Check.Equal("st04", found.Objects.Single().Identifier, "found");

                    Resp get = await Mgmt(h, "GET", "/tcp-endpoints/status?maxResults=2&skip=1&ordering=NameDescending", null).ConfigureAwait(false);
                    Resp post = await Mgmt(h, "POST", "/tcp-endpoints/status/enumerate", new { MaxResults = 2, Skip = 1, Ordering = "NameDescending" }).ConfigureAwait(false);
                    Check.Equal(Ids(get.Body), Ids(post.Body), "GET and POST agree");

                    Resp clamp = await Mgmt(h, "POST", "/tcp-endpoints/status/enumerate", new { MaxResults = 5000 }).ConfigureAwait(false);
                    Check.Equal(EnumerationQuery.MaximumMaxResults, Parse<TcpEndpointStatus>(clamp.Body).MaxResults, "clamped to 1000");
                }),
                Case(s, "CacheEndpointsCap", "GET /cache lists at most 100 cache-enabled endpoints with endpointCount the full count", st =>
                {
                    for (int i = 0; i < 105; i++)
                    {
                        ApiEndpoint e = V6IntKit.Endpoint("cache" + i.ToString("D3"), "o1", "/cache" + i.ToString("D3"));
                        e.Cache = new CachePolicy { Enabled = true };
                        st.Endpoints.Add(e);
                    }
                }, async h =>
                {
                    Resp r = await Mgmt(h, "GET", "/cache", null).ConfigureAwait(false);
                    Check.Equal(200, r.Status, "cache: " + r.Body);
                    JsonNode n = JsonNode.Parse(r.Body)!;
                    Check.Equal(105, n["endpointCount"]!.GetValue<int>(), "full count");
                    Check.Equal(ManagementService.MaxCacheEndpointsListed, n["endpoints"]!.AsArray().Count, "capped list");
                    Check.Equal("cache000", n["endpoints"]![0]!.GetValue<string>(), "configuration order");
                }),
                Case(s, "SettingsOmitsEntityLists", "GET /settings leaves out Endpoints, Origins, TcpEndpoints, and BlockedHeaders, and posting the view back keeps them", null, async h =>
                {
                    int endpoints = h.Settings.Endpoints.Count;
                    int origins = h.Settings.Origins.Count;
                    h.Settings.BlockedHeaders.Add("x-c2-keep");
                    h.Settings.TcpEndpoints.Add(new TcpEndpoint { Identifier = "c2-tcp", Listener = "absent", OriginServers = new List<string> { "o1" } });
                    h.Settings.ErrorResponses.Add(new ErrorResponseTemplate { StatusCode = 503, Body = "{\"down\":true}" });

                    Resp get = await Mgmt(h, "GET", "/settings", null).ConfigureAwait(false);
                    Check.Equal(200, get.Status, "get settings");
                    JsonObject obj = JsonNode.Parse(get.Body)!.AsObject();
                    foreach (string name in new[] { "Endpoints", "Origins", "TcpEndpoints", "BlockedHeaders" })
                        Check.False(obj.ContainsKey(name), "no " + name);
                    Check.Equal(1, obj["ErrorResponses"]!.AsArray().Count, "error templates stay (at most 200 by validation)");

                    Resp put = await SendRaw(h, "PUT", Base + "/settings", get.Body).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "put round trip: " + put.Body);
                    JsonObject after = JsonNode.Parse(put.Body)!.AsObject();
                    Check.False(after.ContainsKey("Endpoints") || after.ContainsKey("TcpEndpoints"), "PUT response leaves them out too");
                    Check.Equal(endpoints, h.Settings.Endpoints.Count, "endpoints kept");
                    Check.Equal(origins, h.Settings.Origins.Count, "origins kept");
                    Check.True(h.Settings.TcpEndpoints.Any(t => t.Identifier == "c2-tcp"), "TCP endpoints kept");
                    Check.True(h.Settings.BlockedHeaders.Contains("x-c2-keep"), "blocked headers kept");
                    Check.Equal(1, h.Settings.ErrorResponses.Count, "error templates kept");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 enumeration caps (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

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

        private static EnumerationResult<T> Parse<T>(string body)
        {
            return JsonSerializer.Deserialize<EnumerationResult<T>>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        }

        private static string Ids(string body)
        {
            return String.Join(",", Parse<TcpEndpointStatus>(body).Objects.Select(o => o.Identifier));
        }

        private static Task<Resp> Mgmt(ProxyHarness h, string method, string path, object? body)
        {
            string? payload = body == null ? null : JsonSerializer.Serialize(body, body.GetType());
            return SendRaw(h, method, Base + path, payload);
        }

        private static async Task<Resp> SendRaw(ProxyHarness h, string method, string path, string? body)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl(path)))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + h.Settings.Management.AdminToken);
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
