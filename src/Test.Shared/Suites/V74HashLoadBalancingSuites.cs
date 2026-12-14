namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0 item 5: hash-based load balancing (<c>LoadBalancing</c> <c>Hash</c> with <c>LoadBalancingKey</c>) and
    /// <c>FirstAvailable</c>, on HTTP and TCP endpoints. The unit suite drives <see cref="OriginSelector"/> and
    /// <see cref="TcpOriginSelector"/> directly: stability, distribution, keys moving only from a removed origin, weights,
    /// the fallback mode, every key source including the request path, FirstAvailable order, and the interaction with
    /// pinning, sticky affinity, canary, and priority tiers. The integration suite proxies through a daemon and uses the
    /// management API.
    /// </summary>
    public static class V74HashLoadBalancingSuites
    {
        #region Private-Members

        private const string UnitSuiteId = "V74Unit_HashLoadBalancing";
        private const string IntegrationSuiteId = "V74Int_HashLoadBalancing";
        private const string Base = "/_sb/v1.0";
        private const string AdminToken = "sbadmin";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get { return new List<TestSuiteDescriptor> { UnitSuite() }; }
        }

        /// <summary>
        /// Integration suites (bind loopback ports).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get { return new List<TestSuiteDescriptor> { IntegrationSuite() }; }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("Defaults", "LoadBalancingKey defaults to the client IP with RoundRobin as the fallback, and is never null", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint();
                    Check.Equal(RequestKeySourceEnum.ClientIp, ep.LoadBalancingKey.KeySource, "key source");
                    Check.True(ep.LoadBalancingKey.KeyName == null, "no key name");
                    Check.Equal(LoadBalancingMode.RoundRobin, ep.LoadBalancingKey.Fallback, "fallback");
                    ep.LoadBalancingKey = null!;
                    Check.True(ep.LoadBalancingKey != null, "null sets the default");
                    ApiEndpointConfig cfg = new ApiEndpointConfig();
                    cfg.LoadBalancingKey = null!;
                    Check.True(cfg.LoadBalancingKey != null, "config never null");
                    Check.True(new LoadBalancingKeyPolicy { KeyName = "  " }.KeyName == null, "blank key name is null");
                    Check.Equal("x-tenant", new LoadBalancingKeyPolicy { KeyName = " x-tenant " }.KeyName, "trimmed");
                }),

                Case("Validation", "Validation rejects the Global source, a missing or invalid key name, and Hash as the fallback", () =>
                {
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(new EndpointPolicySet()).Count, "defaults are valid");
                    Check.True(Errors(new LoadBalancingKeyPolicy { KeySource = RequestKeySourceEnum.Global }).Any(e => e.Contains("Global")), "global");
                    Check.True(Errors(new LoadBalancingKeyPolicy { KeySource = RequestKeySourceEnum.Header }).Any(e => e.Contains("requires KeyName")), "header needs a name");
                    Check.True(Errors(new LoadBalancingKeyPolicy { KeySource = RequestKeySourceEnum.Cookie, KeyName = "bad name" }).Any(e => e.Contains("not a valid cookie name")), "cookie name");
                    Check.True(Errors(new LoadBalancingKeyPolicy { Fallback = LoadBalancingMode.Hash }).Any(e => e.Contains("Fallback cannot be Hash")), "fallback");
                    Check.Equal(0, Errors(new LoadBalancingKeyPolicy { KeySource = RequestKeySourceEnum.Path }).Count, "path needs no name");
                    Check.Equal(0, Errors(new LoadBalancingKeyPolicy { KeySource = RequestKeySourceEnum.Query, KeyName = "tenant", Fallback = LoadBalancingMode.FirstAvailable }).Count, "query with a fallback");
                }),

                Case("PersistenceAndClone", "LoadBalancingKey survives the policies_json round trip, cloning, and changes the policy signature", () =>
                {
                    ApiEndpointConfig cfg = new ApiEndpointConfig("hash-ep");
                    cfg.LoadBalancingKey = new LoadBalancingKeyPolicy { KeySource = RequestKeySourceEnum.Header, KeyName = "x-tenant", Fallback = LoadBalancingMode.Random };
                    string json = EndpointPolicySet.ToJson(cfg);
                    Check.Contains(json, "\"LoadBalancingKey\":{\"KeySource\":\"Header\",\"KeyName\":\"x-tenant\",\"Fallback\":\"Random\"}", "stored as strings");
                    ApiEndpoint runtime = new ApiEndpoint();
                    EndpointPolicySet.ApplyJson(json, runtime);
                    Check.Equal(RequestKeySourceEnum.Header, runtime.LoadBalancingKey.KeySource, "source");
                    Check.Equal("x-tenant", runtime.LoadBalancingKey.KeyName, "name");
                    Check.Equal(LoadBalancingMode.Random, runtime.LoadBalancingKey.Fallback, "fallback");
                    Check.False(ReferenceEquals(runtime.LoadBalancingKey, cfg.LoadBalancingKey), "independent copy");

                    ApiEndpoint fromOld = new ApiEndpoint();
                    EndpointPolicySet.ApplyJson("{\"Hosts\":[]}", fromOld);
                    Check.Equal(RequestKeySourceEnum.ClientIp, fromOld.LoadBalancingKey.KeySource, "7.3 row gets the default");

                    string before = PolicyCloner.EndpointSignature(runtime);
                    runtime.LoadBalancingKey.KeyName = "x-other";
                    Check.True(before != PolicyCloner.EndpointSignature(runtime), "signature changes");
                    Check.True(PolicySchemaBuilder.PolicyTypes.Contains(typeof(LoadBalancingKeyPolicy)), "published in the OpenAPI document");
                    Check.True(PolicySchemaBuilder.EnumNames(typeof(LoadBalancingMode)).Contains("Hash")
                        && PolicySchemaBuilder.EnumNames(typeof(LoadBalancingMode)).Contains("FirstAvailable"), "mode names");
                    Check.True(PolicySchemaBuilder.EnumNames(typeof(RequestKeySourceEnum)).Contains("Path"), "Path key source");
                }),

                Case("StableAndDistributed", "The same key always picks the same origin, and many keys spread over every origin", () =>
                {
                    List<OriginServer> origins = Origins("a", "b", "c");
                    ApiEndpoint ep = HashEndpoint(RequestKeySourceEnum.Header, "x-tenant", "a", "b", "c");
                    Dictionary<string, int> counts = new Dictionary<string, int>();
                    for (int i = 0; i < 3000; i++)
                    {
                        string key = "tenant-" + i;
                        OriginSelection first = Select(ep, origins, HeaderFacts("x-tenant", key));
                        OriginSelection again = Select(ep, origins, HeaderFacts("x-tenant", key), new Random(i));
                        Check.Equal(first.Origin!.Identifier, again.Origin!.Identifier, "stable for " + key);
                        Check.Equal(SelectionReasonEnum.LoadBalancer, first.Reason, "reason");
                        counts[first.Origin.Identifier] = counts.TryGetValue(first.Origin.Identifier, out int n) ? n + 1 : 1;
                    }
                    foreach (string id in new[] { "a", "b", "c" })
                        Check.True(counts.TryGetValue(id, out int c) && c > 700 && c < 1300, id + " share " + (counts.TryGetValue(id, out int x) ? x : 0));
                }),

                Case("KeysMoveOnlyFromRemovedOrigin", "When an origin leaves (unhealthy, ejected, or draining), only its keys move, each to the next-ranked origin; when it returns they come back", () =>
                {
                    List<OriginServer> origins = Origins("a", "b", "c", "d");
                    ApiEndpoint ep = HashEndpoint(RequestKeySourceEnum.Header, "x-key", "a", "b", "c", "d");
                    Dictionary<string, string> before = Map(ep, origins, 2000);

                    foreach (string how in new[] { "unhealthy", "ejected", "draining" })
                    {
                        OriginServer b = origins.Single(o => o.Identifier == "b");
                        if (how == "unhealthy") b.Healthy = false;
                        else if (how == "ejected") b.EjectedUntilUtc = DateTime.UtcNow.AddMinutes(5);
                        else b.ApplyDrain(true, DateTime.UtcNow);

                        Dictionary<string, string> after = Map(ep, origins, 2000);
                        int moved = 0;
                        foreach (KeyValuePair<string, string> kvp in before)
                        {
                            if (kvp.Value != "b") Check.Equal(kvp.Value, after[kvp.Key], how + ": key " + kvp.Key + " stays");
                            else
                            {
                                moved++;
                                Check.True(after[kvp.Key] != "b", how + ": moved off b");
                                List<int> rank = RendezvousHasher.Rank(kvp.Key, new List<string> { "a", "b", "c", "d" }, new List<double> { 100, 100, 100, 100 });
                                Check.Equal(new[] { "a", "b", "c", "d" }[rank[1]], after[kvp.Key], how + ": next-ranked origin");
                            }
                        }
                        Check.True(moved > 300, how + ": b owned some keys (" + moved + ")");

                        b.Healthy = true;
                        b.EjectedUntilUtc = null;
                        b.ApplyDrain(false, null);
                        Dictionary<string, string> restored = Map(ep, origins, 2000);
                        Check.True(before.All(kvp => restored[kvp.Key] == kvp.Value), how + ": every key back after the origin returns");
                    }

                    // A new origin takes only keys from the others, never moves keys between them.
                    origins.Add(Origin("e"));
                    ep.OriginServers.Add("e");
                    Dictionary<string, string> grown = Map(ep, origins, 2000);
                    Check.True(before.All(kvp => grown[kvp.Key] == kvp.Value || grown[kvp.Key] == "e"), "adding an origin only moves keys to it");
                }),

                Case("WeightsHonored", "Mapping weights set each origin's share of keys", () =>
                {
                    List<OriginServer> origins = Origins("light", "heavy");
                    ApiEndpoint ep = HashEndpoint(RequestKeySourceEnum.Header, "x-key");
                    ep.OriginBindings = new List<OriginBinding>
                    {
                        new OriginBinding("light") { Weight = 100 },
                        new OriginBinding("heavy") { Weight = 300 }
                    };
                    int heavy = Map(ep, origins, 4000).Values.Count(v => v == "heavy");
                    Check.True(heavy > 2700 && heavy < 3300, "heavy gets about 75%: " + heavy);
                    ep.OriginBindings[0].Weight = 0;
                    Check.True(Map(ep, origins, 200).Values.All(v => v == "heavy"), "weight 0 takes an origin out");
                }),

                Case("FallbackWithoutKey", "A request without the key is balanced by the fallback mode (RoundRobin by default)", () =>
                {
                    List<OriginServer> origins = Origins("a", "b", "c");
                    ApiEndpoint ep = HashEndpoint(RequestKeySourceEnum.Header, "x-tenant", "a", "b", "c");
                    List<string> picks = Enumerable.Range(0, 6).Select(_ => Select(ep, origins, HeaderFacts("x-other", "1")).Origin!.Identifier).ToList();
                    Check.Equal("a,b,c,a,b,c", String.Join(",", picks), "round robin");
                    Check.True(Select(ep, origins, HeaderFacts("x-tenant", "")).Origin != null, "empty value falls back");

                    ep.LoadBalancingKey.Fallback = LoadBalancingMode.FirstAvailable;
                    Check.True(Enumerable.Range(0, 5).All(_ => Select(ep, origins, HeaderFacts("x-other", "1")).Origin!.Identifier == "a"), "first available");

                    ep.LoadBalancingKey.Fallback = LoadBalancingMode.Hash;
                    Check.True(Select(ep, origins, HeaderFacts("x-other", "1")).Origin != null, "an invalid Hash fallback still selects (as RoundRobin)");

                    ep.LoadBalancingKey.KeySource = RequestKeySourceEnum.Global;
                    ep.LoadBalancingKey.Fallback = LoadBalancingMode.RoundRobin;
                    Check.Equal(3, Enumerable.Range(0, 6).Select(_ => Select(ep, origins, HeaderFacts()).Origin!.Identifier).Distinct().Count(), "Global (rejected by validation) never hashes");
                }),

                Case("KeySources", "Every key source feeds the hash: client IP, header, cookie, query, route parameter, identity, and the request path", () =>
                {
                    List<OriginServer> origins = Origins("a", "b", "c", "d", "e");
                    RequestFacts facts = PolicyTestKit.Facts(PolicyTestKit.Nvc("x-tenant", "acme", "Cookie", "sid=s-42"), PolicyTestKit.Nvc("shard", "7"), "198.51.100.9");
                    facts.RouteParameters = PolicyTestKit.Nvc("tenant", "globex");
                    facts.Identity = "carol";
                    facts.Path = "/files/report.pdf";

                    Check.Equal("198.51.100.9", Key(RequestKeySourceEnum.ClientIp, null, facts), "client ip");
                    Check.Equal("acme", Key(RequestKeySourceEnum.Header, "x-tenant", facts), "header");
                    Check.Equal("s-42", Key(RequestKeySourceEnum.Cookie, "sid", facts), "cookie");
                    Check.Equal("7", Key(RequestKeySourceEnum.Query, "shard", facts), "query");
                    Check.Equal("globex", Key(RequestKeySourceEnum.RouteParameter, "tenant", facts), "route parameter");
                    Check.Equal("carol", Key(RequestKeySourceEnum.AuthIdentity, null, facts), "identity");
                    Check.Equal("/files/report.pdf", Key(RequestKeySourceEnum.Path, null, facts), "path");
                    Check.Equal("/files/report.pdf", RequestKeyResolver.Resolve(facts, RequestKeySourceEnum.Path, null), "resolver path");

                    // The hash follows the key: two requests with the same path pick one origin whatever the client.
                    ApiEndpoint byPath = HashEndpoint(RequestKeySourceEnum.Path, null, "a", "b", "c", "d", "e");
                    RequestFacts other = PolicyTestKit.Facts(clientIp: "192.0.2.200");
                    other.Path = "/files/report.pdf";
                    Check.Equal(Select(byPath, origins, facts).Origin!.Identifier, Select(byPath, origins, other).Origin!.Identifier, "same path, same origin");
                    HashSet<string> spread = new HashSet<string>();
                    for (int i = 0; i < 100; i++)
                    {
                        RequestFacts f = PolicyTestKit.Facts();
                        f.Path = "/files/" + i;
                        spread.Add(Select(byPath, origins, f).Origin!.Identifier);
                    }
                    Check.True(spread.Count >= 4, "paths spread: " + spread.Count);
                }),

                Case("FirstAvailable", "FirstAvailable takes the first available origin in list order, within the active priority tier", () =>
                {
                    List<OriginServer> origins = Origins("a", "b", "c");
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "fa", LoadBalancing = LoadBalancingMode.FirstAvailable, OriginServers = new List<string> { "b", "a", "c" } };
                    Check.True(Enumerable.Range(0, 5).All(_ => Select(ep, origins, HeaderFacts()).Origin!.Identifier == "b"), "first listed");
                    origins.Single(o => o.Identifier == "b").Healthy = false;
                    Check.Equal("a", Select(ep, origins, HeaderFacts()).Origin!.Identifier, "next when the first is down");
                    origins.Single(o => o.Identifier == "a").ApplyDrain(true, DateTime.UtcNow);
                    Check.Equal("c", Select(ep, origins, HeaderFacts()).Origin!.Identifier, "draining skipped");
                    Check.Equal("c", Select(ep, origins, HeaderFacts(), exclude: new HashSet<string> { "x" }).Origin!.Identifier, "exclusions apply");
                    Check.True(Select(ep, origins, HeaderFacts(), exclude: new HashSet<string> { "c" }).Origin == null, "retry excludes the tried origin");

                    List<OriginServer> tiers = Origins("p1", "p2", "backup");
                    ApiEndpoint tiered = new ApiEndpoint
                    {
                        Identifier = "tiered",
                        LoadBalancing = LoadBalancingMode.FirstAvailable,
                        OriginBindings = new List<OriginBinding>
                        {
                            new OriginBinding("backup") { Priority = 1 },
                            new OriginBinding("p2"),
                            new OriginBinding("p1")
                        }
                    };
                    Check.Equal("p2", Select(tiered, tiers, HeaderFacts()).Origin!.Identifier, "first in the lowest tier, not the first listed");
                    tiers[0].Healthy = false;
                    tiers[1].Healthy = false;
                    Check.Equal("backup", Select(tiered, tiers, HeaderFacts()).Origin!.Identifier, "backup tier");
                }),

                Case("PipelineOrder", "Pinning, sticky affinity, canary, and priority tiers all run before the hash", () =>
                {
                    List<OriginServer> origins = Origins("a", "b", "c", "canary");
                    ApiEndpoint ep = HashEndpoint(RequestKeySourceEnum.Header, "x-tenant", "a", "b", "c");
                    ep.OriginBindings = new List<OriginBinding>
                    {
                        new OriginBinding("a"), new OriginBinding("b"), new OriginBinding("c"),
                        new OriginBinding("canary") { CanaryHeader = "x-canary", CanaryValue = "1" }
                    };
                    string hashed = Select(ep, origins, HeaderFacts("x-tenant", "acme")).Origin!.Identifier;
                    string other = new[] { "a", "b", "c" }.First(id => id != hashed);

                    ep.PinningRules = new List<PinningRule> { new PinningRule { KeySource = RequestKeySourceEnum.Header, KeyName = "x-tenant", Values = new List<string> { "acme" }, Origin = other } };
                    OriginSelection pinned = Select(ep, origins, HeaderFacts("x-tenant", "acme"));
                    Check.Equal(other, pinned.Origin!.Identifier, "pinning wins");
                    Check.Equal(SelectionReasonEnum.Pinned, pinned.Reason, "pinned reason");
                    ep.PinningRules.Clear();

                    Check.Equal(SelectionReasonEnum.Canary, Select(ep, origins, HeaderFacts("x-tenant", "acme", "x-canary", "1")).Reason, "canary");
                    Check.Equal("canary", Select(ep, origins, HeaderFacts("x-tenant", "acme", "x-canary", "1")).Origin!.Identifier, "canary origin");

                    ep.StickySessionEnabled = true;
                    ep.Affinity.KeySource = RequestKeySourceEnum.Header;
                    ep.Affinity.KeyName = "x-user";
                    OriginSelection sticky = Select(ep, origins, HeaderFacts("x-tenant", "acme", "x-user", "u1"));
                    Check.Equal(SelectionReasonEnum.Sticky, sticky.Reason, "sticky runs before the mode");
                    ep.StickySessionEnabled = false;

                    ep.OriginBindings[0].Priority = 0;
                    ep.OriginBindings[1].Priority = 1;
                    ep.OriginBindings[2].Priority = 1;
                    Check.Equal("a", Select(ep, origins, HeaderFacts("x-tenant", "acme")).Origin!.Identifier, "only the active tier is hashed");
                }),

                Case("TcpModes", "TCP endpoints accept FirstAvailable and Hash (on the client address); other new rules are unchanged", () =>
                {
                    Check.True(TcpEndpointValidator.SupportedModes.Contains(LoadBalancingMode.FirstAvailable), "first available supported");
                    Check.True(TcpEndpointValidator.SupportedModes.Contains(LoadBalancingMode.Hash), "hash supported");
                    TcpEndpoint weighted = TcpEp(LoadBalancingMode.Weighted, "t1");
                    Check.True(TcpEndpointValidator.Validate(weighted, TcpListeners(), TcpTypes(), null, false).Any(i => i.Code == TcpEndpointValidator.CodeLoadBalancingUnsupported), "weighted still rejected");
                    foreach (LoadBalancingMode mode in new[] { LoadBalancingMode.FirstAvailable, LoadBalancingMode.Hash })
                        Check.False(TcpEndpointValidator.Validate(TcpEp(mode, "t1"), TcpListeners(), TcpTypes(), null, false).Any(i => i.Code == TcpEndpointValidator.CodeLoadBalancingUnsupported), mode + " accepted");

                    List<OriginServer> tcp = new List<OriginServer> { TcpOrigin("t1"), TcpOrigin("t2"), TcpOrigin("t3") };
                    TcpEndpoint first = TcpEp(LoadBalancingMode.FirstAvailable, "t2", "t1", "t3");
                    for (int i = 0; i < 3; i++)
                        Check.Equal("t2,t1,t3", Ids(TcpOriginSelector.Candidates(first, tcp, DateTime.UtcNow)), "list order every time");
                    tcp[1].Healthy = false;
                    Check.Equal("t1,t3", Ids(TcpOriginSelector.Candidates(first, tcp, DateTime.UtcNow)), "unavailable skipped");
                    tcp[1].Healthy = true;

                    TcpEndpoint hash = TcpEp(LoadBalancingMode.Hash, "t1", "t2", "t3");
                    string order = Ids(TcpOriginSelector.Candidates(hash, tcp, DateTime.UtcNow, null, "203.0.113.5"));
                    for (int i = 0; i < 5; i++)
                        Check.Equal(order, Ids(TcpOriginSelector.Candidates(hash, tcp, DateTime.UtcNow, null, "203.0.113.5")), "same client, same order");
                    List<int> rank = RendezvousHasher.Rank("203.0.113.5", new List<string> { "t1", "t2", "t3" }, new List<double> { 1, 1, 1 });
                    Check.Equal(String.Join(",", rank.Select(i => "t" + (i + 1))), order, "rendezvous rank is the failover order");
                    HashSet<string> firsts = new HashSet<string>();
                    for (int i = 0; i < 60; i++) firsts.Add(TcpOriginSelector.Candidates(hash, tcp, DateTime.UtcNow, null, "10.1.0." + i)[0].Identifier);
                    Check.Equal(3, firsts.Count, "clients spread over every origin");
                    Check.Equal(3, TcpOriginSelector.Candidates(hash, tcp, DateTime.UtcNow).Count, "no key: still every origin (round robin)");
                }),

                Case("RendezvousRank", "RendezvousHasher.Rank starts with the Pick result and lists every candidate once", () =>
                {
                    List<string> ids = new List<string> { "w", "x", "y", "z" };
                    List<double> weights = new List<double> { 1, 2, 0, 3 };
                    for (int i = 0; i < 200; i++)
                    {
                        string key = "k" + i;
                        List<int> rank = RendezvousHasher.Rank(key, ids, weights);
                        Check.Equal(RendezvousHasher.Pick(key, ids, weights), rank[0], "first is Pick for " + key);
                        Check.Equal(4, rank.Distinct().Count(), "every candidate");
                        Check.Equal(2, rank[3], "weight 0 is last");
                    }
                    Check.Equal(0, RendezvousHasher.Rank("k", new List<string>()).Count, "empty");
                })
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v7.4 unit: hash and first-available load balancing", cases: cases);
        }

        /// <summary>
        /// Build the integration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                IntCase("HashByHeader", "Requests with the same header value reach the same origin; different values spread; no header falls back to round robin", async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2", "Server 3" }, configure: s =>
                    {
                        s.Endpoints[0].LoadBalancing = LoadBalancingMode.Hash;
                        s.Endpoints[0].LoadBalancingKey = new LoadBalancingKeyPolicy { KeySource = RequestKeySourceEnum.Header, KeyName = "x-tenant" };
                    }))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        HashSet<string> owners = new HashSet<string>();
                        for (int t = 0; t < 12; t++)
                        {
                            string tenant = "tenant-" + t;
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < 4; i++)
                            {
                                Resp r = await Send(h, "GET", "/api/users", "x-tenant", tenant).ConfigureAwait(false);
                                Check.Equal(200, r.Status, "status");
                                seen.Add(r.Header("x-sb-origin-id") ?? "");
                            }
                            Check.Equal(1, seen.Count, tenant + " always on one origin: " + String.Join(",", seen));
                            owners.Add(seen.First());
                        }
                        Check.True(owners.Count >= 2, "tenants spread: " + String.Join(",", owners));

                        HashSet<string> fallback = new HashSet<string>();
                        for (int i = 0; i < 6; i++) fallback.Add((await Send(h, "GET", "/api/users").ConfigureAwait(false)).Header("x-sb-origin-id") ?? "");
                        Check.Equal(3, fallback.Count, "no header: round robin over every origin");
                    }
                }),

                IntCase("HashFailsOverAndReturns", "When a tenant's origin goes down its requests move to one other origin, and come back when it is healthy again", async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2", "Server 3" }, configure: s =>
                    {
                        s.Endpoints[0].LoadBalancing = LoadBalancingMode.Hash;
                        s.Endpoints[0].LoadBalancingKey = new LoadBalancingKeyPolicy { KeySource = RequestKeySourceEnum.Query, KeyName = "account" };
                    }))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        string owner = (await Send(h, "GET", "/api/users?account=42").ConfigureAwait(false)).Header("x-sb-origin-id")!;
                        OriginHost host = h.Origins.Single(o => o.ServerName == owner);
                        host.HealthStatusCode = 500;
                        await WaitFor(() => !h.Settings.Origins.Single(o => o.Identifier == owner).Healthy, owner + " unhealthy").ConfigureAwait(false);

                        HashSet<string> during = new HashSet<string>();
                        for (int i = 0; i < 4; i++) during.Add((await Send(h, "GET", "/api/users?account=42").ConfigureAwait(false)).Header("x-sb-origin-id") ?? "");
                        Check.Equal(1, during.Count, "one fallback origin: " + String.Join(",", during));
                        Check.False(during.Contains(owner), "moved off the unhealthy origin");

                        host.HealthStatusCode = 200;
                        await WaitFor(() => h.Settings.Origins.Single(o => o.Identifier == owner).Healthy, owner + " healthy").ConfigureAwait(false);
                        Check.Equal(owner, (await Send(h, "GET", "/api/users?account=42").ConfigureAwait(false)).Header("x-sb-origin-id"), "back on its origin");
                    }
                }),

                IntCase("FirstAvailable", "FirstAvailable sends every request to the first listed origin until it is unhealthy", async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, configure: s =>
                    {
                        s.Endpoints[0].LoadBalancing = LoadBalancingMode.FirstAvailable;
                        s.Endpoints[0].OriginServers = new List<string> { "Server 2", "Server 1" };
                    }))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        for (int i = 0; i < 5; i++)
                            Check.Equal("Server 2", (await Send(h, "GET", "/api/users").ConfigureAwait(false)).Header("x-sb-origin-id"), "first listed");
                        h.Origins.Single(o => o.ServerName == "Server 2").HealthStatusCode = 500;
                        await WaitFor(() => !h.Settings.Origins.Single(o => o.Identifier == "Server 2").Healthy, "Server 2 unhealthy").ConfigureAwait(false);
                        Check.Equal("Server 1", (await Send(h, "GET", "/api/users").ConfigureAwait(false)).Header("x-sb-origin-id"), "passive takes over");
                    }
                }),

                IntCase("ManagementApi", "The management API stores LoadBalancingKey, rejects an invalid one with 400, and the OpenAPI document lists it", async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        string body = "{\"Identifier\":\"hash-api\",\"Name\":\"Hash API\",\"LoadBalancingMode\":\"Hash\",\"LoadBalancingKey\":{\"KeySource\":\"Cookie\",\"KeyName\":\"session\",\"Fallback\":\"FirstAvailable\"}}";
                        Resp created = await Mgmt(h, "POST", "/endpoints", body).ConfigureAwait(false);
                        Check.Equal(201, created.Status, "created: " + created.Body);
                        Resp got = await Mgmt(h, "GET", "/endpoints/hash-api", null).ConfigureAwait(false);
                        JsonNode node = JsonNode.Parse(got.Body)!;
                        Check.Equal("Hash", node["LoadBalancingMode"]!.GetValue<string>(), "mode");
                        Check.Equal("Cookie", node["LoadBalancingKey"]!["KeySource"]!.GetValue<string>(), "source");
                        Check.Equal("session", node["LoadBalancingKey"]!["KeyName"]!.GetValue<string>(), "name");
                        Check.Equal("FirstAvailable", node["LoadBalancingKey"]!["Fallback"]!.GetValue<string>(), "fallback");

                        Resp bad = await Mgmt(h, "PUT", "/endpoints/hash-api", "{\"Identifier\":\"hash-api\",\"LoadBalancingMode\":\"Hash\",\"LoadBalancingKey\":{\"KeySource\":\"Global\"}}").ConfigureAwait(false);
                        Check.Equal(400, bad.Status, "global rejected: " + bad.Body);
                        Check.Contains(bad.Body, "LoadBalancingKey", "message names the field");

                        Resp openApi = await Mgmt(h, "GET", "/openapi.json", null).ConfigureAwait(false);
                        Check.Contains(openApi.Body, "LoadBalancingKeyPolicy", "schema");
                        Check.Contains(openApi.Body, "FirstAvailable", "mode enum");
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: IntegrationSuiteId, displayName: "v7.4 integration: hash and first-available load balancing", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(UnitSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor IntCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId: IntegrationSuiteId, caseId: caseId, displayName: displayName, executeAsync: body);
        }

        private static List<string> Errors(LoadBalancingKeyPolicy key)
        {
            return PolicyValidator.ValidateEndpoint(new EndpointPolicySet { LoadBalancingKey = key });
        }

        private static OriginServer Origin(string id)
        {
            OriginServer o = new OriginServer { Identifier = id, Name = id, Hostname = "127.0.0.1", Port = 9 };
            o.Healthy = true;
            return o;
        }

        private static List<OriginServer> Origins(params string[] ids)
        {
            return ids.Select(Origin).ToList();
        }

        private static ApiEndpoint HashEndpoint(RequestKeySourceEnum source, string? name, params string[] origins)
        {
            return new ApiEndpoint
            {
                Identifier = "hash",
                LoadBalancing = LoadBalancingMode.Hash,
                OriginServers = origins.ToList(),
                LoadBalancingKey = new LoadBalancingKeyPolicy { KeySource = source, KeyName = name }
            };
        }

        private static RequestFacts HeaderFacts(params string[] headers)
        {
            return PolicyTestKit.Facts(PolicyTestKit.Nvc(headers));
        }

        private static OriginSelection Select(ApiEndpoint ep, List<OriginServer> origins, RequestFacts facts, Random? rng = null, ISet<string>? exclude = null)
        {
            lock (ep)
            {
                return OriginSelector.SelectOrigin(ep, origins, facts, null, exclude, rng ?? new Random(7), DateTime.UtcNow);
            }
        }

        private static Dictionary<string, string> Map(ApiEndpoint ep, List<OriginServer> origins, int keys)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < keys; i++)
            {
                string key = "key-" + i;
                map[key] = Select(ep, origins, HeaderFacts(ep.LoadBalancingKey.KeyName ?? "x-key", key)).Origin!.Identifier;
            }
            return map;
        }

        private static string? Key(RequestKeySourceEnum source, string? name, RequestFacts facts)
        {
            ApiEndpoint ep = HashEndpoint(source, name, "a");
            return OriginSelector.ResolveHashKey(ep, facts);
        }

        private static TcpEndpoint TcpEp(LoadBalancingMode mode, params string[] origins)
        {
            return new TcpEndpoint { Identifier = "tcp-ep", Listener = "tcp1", OriginServers = origins.ToList(), LoadBalancing = mode };
        }

        private static OriginServer TcpOrigin(string id)
        {
            OriginServer o = new OriginServer { Identifier = id, Name = id, Hostname = "127.0.0.1", Port = 9, Type = OriginTypeEnum.Tcp };
            o.Healthy = true;
            return o;
        }

        private static ListenersSettings TcpListeners()
        {
            ListenersSettings l = new ListenersSettings();
            l.Http.Clear();
            l.Http.Add(new HttpListenerSettings("web", "127.0.0.1", 8000));
            l.Tcp.Add(new TcpListenerSettings { Id = "tcp1", IpAddress = "127.0.0.1", Port = 6379 });
            return l;
        }

        private static Dictionary<string, OriginTypeEnum> TcpTypes()
        {
            return new Dictionary<string, OriginTypeEnum>(StringComparer.Ordinal) { { "t1", OriginTypeEnum.Tcp }, { "t2", OriginTypeEnum.Tcp }, { "t3", OriginTypeEnum.Tcp } };
        }

        private static string Ids(IEnumerable<OriginServer> origins)
        {
            return String.Join(",", origins.Select(o => o.Identifier));
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        private static Task<Resp> Mgmt(ProxyHarness h, string method, string path, string? body)
        {
            return SendBody(h, method, Base + path, body, "Authorization", "Bearer " + AdminToken);
        }

        private static Task<Resp> Send(ProxyHarness h, string method, string path, params string[] headers)
        {
            return SendBody(h, method, path, null, headers);
        }

        private static async Task<Resp> SendBody(ProxyHarness h, string method, string path, string? body, params string[] headers)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.UrlForPath(path)))
            {
                for (int i = 0; i + 1 < headers.Length; i += 2)
                    req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    Resp ret = new Resp { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false) };
                    foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Headers) ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    return ret;
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Resp
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? value) ? value : null;
            }
        }

        #endregion
    }
}
