#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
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
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 item C2: enumeration compliance. Every list in a single-object response is capped and reports its full count:
    /// drain followers, ACME names, the cache endpoint list, the <c>/config/validate</c> errors and warnings, and the
    /// error template count; <c>GET /settings</c> leaves out the entity lists and a PUT round trip keeps them; and
    /// <c>/tcp-endpoints/status</c> pages in the database. Follow-ups C2.7 to C2.9: an ACME order takes at most 100
    /// names and <c>Acme.HostNames</c> is validated; DNS <c>Instances</c> lists are capped with <c>InstanceCount</c>;
    /// <c>DELETE /origins/{id}</c> conflicts name at most 10 origins or TCP endpoints.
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
                PolicyTestKit.AsyncCase(s, "AcmeNamesCap", "GET /acme lists at most 100 host names, skipped names, excluded names, and certificate DNS names, with the full counts", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync();
                    try
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        for (int i = 0; i < 250; i++) settings.Acme.HostNames.Add("h" + i.ToString("D3") + ".sbtest.example");
                        for (int i = 0; i < 120; i++) settings.Acme.HostNames.Add("*.w" + i.ToString("D3") + ".sbtest.example");
                        using AcmeCertificateService svc = new AcmeCertificateService(settings, new AcmeStore(db.Client.AcmeRecords, Cipher()), null);
                        await svc.InitializeAsync();

                        AcmeStatus status = svc.Status();
                        Check.Equal(AcmeSettings.MaxHostNames, status.HostNameCount, "one order takes 100 names");
                        Check.Equal(AcmeStatus.MaxListedNames, status.HostNames.Count, "host names listed");
                        Check.Equal("h000.sbtest.example", status.HostNames[0], "sorted");
                        Check.Equal("h099.sbtest.example", status.HostNames[99], "the first 100 in name order");
                        Check.Equal(150, status.ExcludedHostNameCount, "excluded count");
                        Check.Equal(AcmeStatus.MaxListedNames, status.ExcludedHostNames.Count, "excluded capped");
                        Check.Equal("h100.sbtest.example", status.ExcludedHostNames[0], "excluded sorted");
                        Check.Equal(120, status.SkippedHostNameCount, "skipped count");
                        Check.Equal(AcmeStatus.MaxListedNames, status.SkippedHostNames.Count, "skipped capped");
                        Check.True(status.Certificate != null && status.Certificate.Placeholder, "placeholder served");
                        Check.Equal(AcmeSettings.MaxHostNames, status.Certificate!.DnsNameCount, "the placeholder covers the names in the order");
                        Check.Equal(AcmeStatus.MaxListedNames, status.Certificate.DnsNames.Count, "certificate DNS names listed");

                        Check.Equal(AcmeSettings.MaxHostNames, svc.DesiredHostNames().Count, "the order holds 100 names");
                        Check.Equal(150, svc.ExcludedHostNames().Count, "the service sees every excluded name");
                    }
                    finally
                    {
                        await db.DisposeAsync();
                    }
                }),
                PolicyTestKit.AsyncCase(s, "AcmeOrderConfiguredFirst", "An ACME order takes Acme.HostNames first, then endpoint hosts in name order, up to 100, and warns once per change about the rest", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync();
                    try
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        for (int i = 0; i < 5; i++) settings.Acme.HostNames.Add("z" + i + ".sbtest.example");
                        // Endpoint hosts added in reverse order, with one name repeating a configured one.
                        for (int i = 119; i >= 0; i--)
                            settings.Endpoints.Add(new ApiEndpoint { Identifier = "e" + i.ToString("D3"), Hosts = new List<string> { "a" + i.ToString("D3") + ".sbtest.example" } });
                        settings.Endpoints.Add(new ApiEndpoint { Identifier = "dup", Hosts = new List<string> { "Z0.sbtest.example." } });

                        ConcurrentQueue<string> warnings = new ConcurrentQueue<string>();
                        LoggingModule logging = new LoggingModule();
                        logging.Settings.EnableConsole = false;
                        logging.Settings.MinimumSeverity = Severity.Debug;
                        logging.MessageLogged += entry =>
                        {
                            if (entry?.Message != null && entry.Message.Contains("out of the certificate", StringComparison.Ordinal)) warnings.Enqueue(entry.Message);
                        };

                        using AcmeCertificateService svc = new AcmeCertificateService(settings, new AcmeStore(db.Client.AcmeRecords, Cipher()), logging);
                        List<string> desired = svc.DesiredHostNames();
                        Check.Equal(AcmeSettings.MaxHostNames, desired.Count, "100 names");
                        for (int i = 0; i < 5; i++) Check.True(desired.Contains("z" + i + ".sbtest.example"), "configured name z" + i + " kept although it sorts last");
                        Check.True(desired.Contains("a094.sbtest.example") && !desired.Contains("a095.sbtest.example"), "endpoint hosts in name order fill the rest");
                        Check.Equal(String.Join(",", desired.OrderBy(n => n, StringComparer.Ordinal)), String.Join(",", desired), "the order's names are sorted");
                        List<string> excluded = svc.ExcludedHostNames();
                        Check.Equal(25, excluded.Count, "25 left out");
                        Check.Equal("a095.sbtest.example", excluded[0], "first left out");
                        Check.Equal("a119.sbtest.example", excluded[24], "last left out");

                        settings.Endpoints.Reverse();
                        Check.Equal(String.Join(",", desired), String.Join(",", svc.DesiredHostNames()), "endpoint order does not matter");

                        svc.Status();
                        svc.SkippedHostNames();
                        await WaitForCount(warnings, 1, "first warning");
                        await Task.Delay(200);
                        Check.Equal(1, warnings.Count, "warned once for the same set");
                        Check.Contains(warnings.First(), "leaving 25 host name(s)", "the warning names the count");

                        settings.Endpoints.Add(new ApiEndpoint { Identifier = "more", Hosts = new List<string> { "b000.sbtest.example" } });
                        Check.Equal(26, svc.ExcludedHostNames().Count, "one more left out");
                        svc.DesiredHostNames();
                        await WaitForCount(warnings, 2, "warning after the change");
                        await Task.Delay(200);
                        Check.Equal(2, warnings.Count, "warned once for the new set");

                        settings.Endpoints.RemoveAll(e => e.Identifier.StartsWith("e", StringComparison.Ordinal) && String.CompareOrdinal(e.Identifier, "e050") >= 0);
                        Check.Equal(0, svc.ExcludedHostNames().Count, "everything fits again");
                        Check.Equal(0, svc.Status().ExcludedHostNameCount, "status reports none");
                        await Task.Delay(200);
                        Check.Equal(2, warnings.Count, "no warning when nothing is left out");
                    }
                    finally
                    {
                        await db.DisposeAsync();
                    }
                }),
                PolicyTestKit.Case(s, "AcmeHostNamesValidation", "Acme.HostNames holds at most 100 names", () =>
                {
                    AcmeSettings acme = new AcmeSettings();
                    for (int i = 0; i < AcmeSettings.MaxHostNames; i++) acme.HostNames.Add("n" + i + ".sbtest.example");
                    Check.Equal(0, PolicyValidator.ValidateAcme(acme).Count, "100 names are valid");
                    Check.Equal(0, PolicyValidator.ValidateAcme(null).Count, "null is valid");
                    acme.HostNames.Add("one-more.sbtest.example");
                    List<string> problems = PolicyValidator.ValidateAcme(acme);
                    Check.True(problems.Count == 1 && problems[0].Contains("Acme.HostNames has 101 entries; the maximum is 100", StringComparison.Ordinal), "count reported: " + String.Join("; ", problems));
                }),
                PolicyTestKit.Case(s, "InstancesCap", "Drain and health status list at most 100 DNS instances in identifier order, with InstanceCount and totals over every instance", () =>
                {
                    OriginServer web = new OriginServer { Identifier = "web", Name = "web", Hostname = "web.sbtest.example", Port = 9 };
                    web.Connection.ExpandAddresses = true;
                    List<OriginServer> instances = new List<OriginServer>();
                    for (int i = 0; i < 130; i++) instances.Add(OriginAddressExpansionService.CreateInstance(web, IPAddress.Parse("10.0." + (i / 100) + "." + (i % 100))));
                    instances.Sort((a, b) => String.CompareOrdinal(a.Identifier, b.Identifier));
                    web.Instances = instances;
                    OriginServer last = instances[instances.Count - 1];
                    last.TcpConnectionOpened();
                    try
                    {
                        OriginDrainStatus drain = OriginDrainStatus.FromOrigin(web, new List<OriginServer> { web });
                        Check.Equal(130, drain.InstanceCount, "drain: full count");
                        Check.Equal(OriginDrainStatus.MaxInstances, drain.Instances!.Count, "drain: capped list");
                        Check.Equal(instances[0].Identifier, drain.Instances[0].Identifier, "drain: identifier order");
                        Check.Equal(instances[99].Identifier, drain.Instances[99].Identifier, "drain: first 100");
                        Check.Equal(1L, drain.TcpConnections, "drain: totals include unlisted instances");

                        OriginServerHealthStatus health = OriginServerHealthStatus.FromOrigin(web);
                        Check.Equal(130, health.InstanceCount, "health: full count");
                        Check.Equal(OriginServerHealthStatus.MaxInstances, health.Instances!.Count, "health: capped list");
                        Check.Equal(instances[99].Identifier, health.Instances[99].Identifier, "health: first 100");
                        Check.Equal(1L, health.TcpConnections, "health: totals include unlisted instances");

                        OriginServer plain = new OriginServer { Identifier = "plain", Name = "plain", Hostname = "127.0.0.1", Port = 9 };
                        OriginServerHealthStatus plainHealth = OriginServerHealthStatus.FromOrigin(plain);
                        Check.True(plainHealth.Instances == null && plainHealth.InstanceCount == 0, "health: none for a plain origin");
                        Check.Equal(0, OriginDrainStatus.FromOrigin(plain, new List<OriginServer> { plain }).InstanceCount, "drain: none for a plain origin");
                    }
                    finally
                    {
                        last.TcpConnectionClosed();
                    }
                }),
                PolicyTestKit.Case(s, "ConflictMessageNamesTen", "Origin conflict messages name at most 10 identifiers, then the count of the rest", () =>
                {
                    Check.Equal("", OriginValidator.NameSome(new List<string>()), "empty");
                    List<string> ten = Enumerable.Range(0, 10).Select(i => "f" + i.ToString("D2")).ToList();
                    Check.Equal(String.Join(", ", ten), OriginValidator.NameSome(ten), "ten named");
                    List<string> twelve = Enumerable.Range(0, 12).Select(i => "f" + i.ToString("D2")).ToList();
                    Check.Equal(String.Join(", ", ten) + " and 2 more", OriginValidator.NameSome(twelve), "two counted");

                    Dictionary<string, string?> healthFrom = new Dictionary<string, string?>(StringComparer.Ordinal) { { "src", null }, { "other", null } };
                    foreach (string f in Enumerable.Range(0, 15).Select(i => "f" + i.ToString("D2"))) healthFrom[f] = "src";
                    List<string> problems = OriginValidator.ValidateHealthFrom("src", "other", healthFrom);
                    Check.True(problems.Any(p => p.Contains("f09 and 5 more,", StringComparison.Ordinal) && !p.Contains("f10", StringComparison.Ordinal)), "HealthFrom validation: " + String.Join("; ", problems));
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
                Case(s, "SettingsRejectsAcmeHostNames", "PUT /settings rejects more than 100 Acme.HostNames and applies nothing", null, async h =>
                {
                    Resp get = await Mgmt(h, "GET", "/settings", null).ConfigureAwait(false);
                    Check.Equal(200, get.Status, "get settings");
                    JsonObject view = JsonNode.Parse(get.Body)!.AsObject();
                    JsonArray names = new JsonArray();
                    for (int i = 0; i < 101; i++) names.Add("n" + i.ToString("D3") + ".sbtest.example");
                    view["Acme"]!["HostNames"] = names;
                    Resp put = await SendRaw(h, "PUT", Base + "/settings", view.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(400, put.Status, "rejected: " + put.Body);
                    Check.Contains(put.Body, "Acme.HostNames has 101 entries; the maximum is 100", "names the limit");
                    Check.Equal(0, h.Settings.Acme.HostNames.Count, "nothing applied");

                    names.RemoveAt(100);
                    Resp ok = await SendRaw(h, "PUT", Base + "/settings", view.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, ok.Status, "100 names accepted: " + ok.Body);
                    Check.Equal(100, h.Settings.Acme.HostNames.Count, "applied");
                }),
                Case(s, "DeleteOriginConflictNamesTen", "DELETE /origins/{id} conflicts name at most 10 HealthFrom followers or TCP endpoints, then the count", null, async h =>
                {
                    await h.Daemon!.Client.OriginServers.CreateAsync(new OriginServerConfig("c2src") { Hostname = "127.0.0.1", Port = 1 }).ConfigureAwait(false);
                    for (int i = 0; i < 12; i++)
                        await h.Daemon.Client.OriginServers.CreateAsync(new OriginServerConfig("c2f" + i.ToString("D2")) { Hostname = "127.0.0.1", Port = 1, HealthFrom = "c2src" }).ConfigureAwait(false);
                    Resp followers = await Mgmt(h, "DELETE", "/origins/" + new OriginServerConfig("c2src").GUID, null).ConfigureAwait(false);
                    Check.Equal(409, followers.Status, "followers: " + followers.Body);
                    Check.Contains(followers.Body, OriginValidator.OriginHasHealthFollowersCode, "code");
                    Check.Contains(followers.Body, "c2f09 and 2 more;", "ten named, the rest counted");
                    Check.False(followers.Body.Contains("c2f10", StringComparison.Ordinal), "the eleventh is not named");

                    await h.Daemon.Client.OriginServers.CreateAsync(new OriginServerConfig("c2tcp") { Hostname = "127.0.0.1", Port = 1, Type = OriginTypeEnum.Tcp }).ConfigureAwait(false);
                    for (int i = 0; i < 13; i++)
                    {
                        string id = "c2t" + i.ToString("D2");
                        await h.Daemon.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = id, Name = id, Listener = "c2l" + i, OriginServers = new List<string> { "c2tcp" } })).ConfigureAwait(false);
                    }
                    Resp users = await Mgmt(h, "DELETE", "/origins/" + new OriginServerConfig("c2tcp").GUID, null).ConfigureAwait(false);
                    Check.Equal(409, users.Status, "TCP users: " + users.Body);
                    Check.Contains(users.Body, TcpEndpointValidator.CodeOriginInUse, "code");
                    Check.Contains(users.Body, "c2t09 and 3 more;", "ten named, the rest counted");
                    Check.False(users.Body.Contains("c2t10", StringComparison.Ordinal), "the eleventh is not named");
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

        private static TokenCipher Cipher()
        {
            byte[] key = new byte[32];
            Array.Fill(key, (byte)0x22);
            return new TokenCipher(key);
        }

        private static async Task WaitForCount(ConcurrentQueue<string> lines, int count, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (lines.Count < count)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(20).ConfigureAwait(false);
            }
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
