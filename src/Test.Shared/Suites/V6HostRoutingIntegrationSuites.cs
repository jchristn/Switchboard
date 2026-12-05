namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v6 integration suites for host-based routing and header/query/cookie route predicates. Every
    /// endpoint is bound to its own origin so the serving endpoint is proven by x-sb-origin-id.
    /// </summary>
    public static class V6HostRoutingIntegrationSuites
    {
        private const string HostSuite = "V6Int_HostRouting";
        private const string ConditionSuite = "V6Int_MatchConditions";

        /// <summary>
        /// All suites in this file.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    HostRoutingSuite(),
                    MatchConditionSuite()
                };
            }
        }

        #region Host-Routing

        private static ApiEndpoint HostEp(string id, string origin, params string[] hosts)
        {
            ApiEndpoint ep = V6IntKit.Endpoint(id, origin, "/api/users");
            ep.Hosts = new List<string>(hosts);
            return ep;
        }

        /// <summary>
        /// Three endpoints for GET /api/users: exact a.example.com (o1), wildcard *.example.com (o2), any host (o3).
        /// </summary>
        private static Action<SwitchboardSettings> ThreeTiers(bool includeAny, bool reverseOrder = false)
        {
            return s =>
            {
                List<ApiEndpoint> eps = new List<ApiEndpoint>
                {
                    HostEp("ep-exact", "o1", "a.example.com"),
                    HostEp("ep-wild", "o2", "*.example.com")
                };
                if (includeAny) eps.Add(HostEp("ep-any", "o3"));
                if (reverseOrder) eps.Reverse();
                s.Endpoints.Clear();
                s.Endpoints.AddRange(eps);
            };
        }

        private static TestCaseDescriptor Tier(string caseId, string host, string expectedOrigin, bool reverse = false)
        {
            return V6IntKit.Case(HostSuite, caseId, "Host " + host + " is served by " + expectedOrigin + (reverse ? " (endpoints listed in reverse)" : ""), 3, ThreeTiers(true, reverse), async h =>
            {
                V6IntKit.ServedBy(expectedOrigin, await V6IntKit.GetHostAsync(h, host, "/api/users").ConfigureAwait(false), host);
            });
        }

        private static TestCaseDescriptor HC(string caseId, string name, int origins, Action<SwitchboardSettings> configure, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(HostSuite, caseId, name, origins, configure, body);
        }

        /// <summary>
        /// Host routing suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor HostRoutingSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: HostSuite,
                displayName: "V6 Integration: Host-Based Routing",
                cases: new List<TestCaseDescriptor>
                {
                    Tier("ExactHost", "a.example.com", "o1"),
                    Tier("WildcardHost", "b.example.com", "o2"),
                    Tier("WildcardDeep", "x.y.example.com", "o2"),
                    Tier("AnyHostFallback", "other.test", "o3"),
                    Tier("BareDomainNotWildcard", "example.com", "o3"),
                    Tier("SuffixLookalikeNotWildcard", "badexample.com", "o3"),
                    Tier("ExactCaseInsensitive", "A.EXAMPLE.COM", "o1"),
                    Tier("WildcardCaseInsensitive", "B.Example.Com", "o2"),
                    Tier("ExactWithPort", "a.example.com:8080", "o1"),
                    Tier("WildcardWithPort", "b.example.com:9443", "o2"),
                    Tier("IpHostFallsToAny", "127.0.0.1", "o3"),
                    Tier("ExactWinsRegardlessOfOrder", "a.example.com", "o1", true),
                    Tier("WildcardWinsRegardlessOfOrder", "b.example.com", "o2", true),

                    HC("NoMatchReturns400", "Without an any-host endpoint an unmatched Host returns 400", 3, ThreeTiers(false), async h =>
                    {
                        V6Response r = await V6IntKit.GetHostAsync(h, "other.test", "/api/users").ConfigureAwait(false);
                        V6IntKit.Status(400, r, "no endpoint for host");
                        Check.Equal("BadRequest", V6IntKit.JsonString(r.Body, "Error"), "error");
                        foreach (Harness.OriginHost o in h.Origins) Check.Equal(0, o.RequestCount, "no origin contacted");
                    }),

                    HC("NoMatchDefaultHost400", "Without an any-host endpoint the default Host (127.0.0.1) returns 400", 3, ThreeTiers(false), async h =>
                    {
                        V6IntKit.Status(400, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "no endpoint");
                    }),

                    HC("TierFallsThroughOnPath", "A host-matched endpoint without the path falls through to a lower tier", 2, s =>
                    {
                        ApiEndpoint exact = V6IntKit.Endpoint("ep-exact", "o1", "/api/data");
                        exact.Hosts = new List<string> { "a.example.com" };
                        ApiEndpoint wild = HostEp("ep-wild", "o2", "*.example.com");
                        s.Endpoints.Clear();
                        s.Endpoints.Add(exact);
                        s.Endpoints.Add(wild);
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o2", await V6IntKit.GetHostAsync(h, "a.example.com", "/api/users").ConfigureAwait(false), "users via wildcard");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "a.example.com", "/api/data").ConfigureAwait(false), "data via exact");
                        V6IntKit.Status(400, await V6IntKit.GetHostAsync(h, "b.example.com", "/api/data").ConfigureAwait(false), "data not on wildcard");
                    }),

                    HC("TierFallsThroughOnMethod", "A host-matched endpoint without the method falls through", 2, s =>
                    {
                        ApiEndpoint exact = HostEp("ep-exact", "o1", "a.example.com");
                        ApiEndpoint any = V6IntKit.Routes(V6IntKit.Endpoint("ep-any", "o2", "/api/users"), "POST", "/api/users");
                        s.Endpoints.Clear();
                        s.Endpoints.Add(exact);
                        s.Endpoints.Add(any);
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "a.example.com", "/api/users").ConfigureAwait(false), "GET exact");
                        V6Response post = await V6IntKit.SendAsync(h, HttpMethod.Post, "/api/users", "a.example.com", "{}").ConfigureAwait(false);
                        Check.Equal("o2", post.OriginId, "POST falls to any-host endpoint: " + post);
                    }),

                    HC("MultipleHosts", "One endpoint may list several hosts", 2, s =>
                    {
                        s.Endpoints.Clear();
                        s.Endpoints.Add(HostEp("ep-multi", "o1", "a.example.com", "b.example.org"));
                        s.Endpoints.Add(HostEp("ep-any", "o2"));
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "a.example.com", "/api/users").ConfigureAwait(false), "first host");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "b.example.org", "/api/users").ConfigureAwait(false), "second host");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetHostAsync(h, "c.example.org", "/api/users").ConfigureAwait(false), "unlisted host");
                    }),

                    HC("StarHostIsAny", "Hosts [\"*\"] behaves like an any-host endpoint (lower than exact)", 2, s =>
                    {
                        s.Endpoints.Clear();
                        s.Endpoints.Add(HostEp("ep-star", "o1", "*"));
                        s.Endpoints.Add(HostEp("ep-exact", "o2", "a.example.com"));
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "anything.test", "/api/users").ConfigureAwait(false), "star matches anything");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetHostAsync(h, "a.example.com", "/api/users").ConfigureAwait(false), "exact beats star");
                    }),

                    HC("SameTierFirstWins", "Within the same tier the first listed endpoint wins", 2, s =>
                    {
                        s.Endpoints.Clear();
                        s.Endpoints.Add(HostEp("ep-first", "o1", "a.example.com"));
                        s.Endpoints.Add(HostEp("ep-second", "o2", "a.example.com"));
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "a.example.com", "/api/users").ConfigureAwait(false), "first wins");
                    }),

                    HC("IpLiteralHost", "An IP literal host entry matches requests addressed to that IP", 2, s =>
                    {
                        s.Endpoints.Clear();
                        s.Endpoints.Add(HostEp("ep-any", "o2"));
                        s.Endpoints.Add(HostEp("ep-ip", "o1", "127.0.0.1"));
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "default Host 127.0.0.1:port");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetHostAsync(h, "localhost", "/api/users").ConfigureAwait(false), "other host");
                    }),

                    HC("TrustedXfhDrivesRouting", "Behind a trusted proxy, X-Forwarded-Host drives host routing", 3, s =>
                    {
                        ThreeTiers(true)(s);
                        s.Forwarding.TrustedProxies = new List<string> { "127.0.0.1" };
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "internal.lb", "/api/users", "X-Forwarded-Host", "a.example.com").ConfigureAwait(false), "XFH exact");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetHostAsync(h, "internal.lb", "/api/users", "Forwarded", "host=z.example.com").ConfigureAwait(false), "Forwarded host wildcard");
                    }),

                    HC("UntrustedXfhIgnored", "From an untrusted peer, X-Forwarded-Host does not influence host routing", 3, ThreeTiers(true), async h =>
                    {
                        V6IntKit.ServedBy("o3", await V6IntKit.GetHostAsync(h, "internal.lb", "/api/users", "X-Forwarded-Host", "a.example.com").ConfigureAwait(false), "XFH ignored");
                    }),

                    HC("HostEndpointPoliciesApply", "Policies of the host-matched endpoint apply (maintenance on exact only)", 3, s =>
                    {
                        ThreeTiers(true)(s);
                        s.Endpoints[0].Maintenance = new MaintenancePolicy { Enabled = true };
                    }, async h =>
                    {
                        V6IntKit.Status(503, await V6IntKit.GetHostAsync(h, "a.example.com", "/api/users").ConfigureAwait(false), "exact in maintenance");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetHostAsync(h, "b.example.com", "/api/users").ConfigureAwait(false), "wildcard serving");
                    }),

                    HC("LiveHostsChange", "Changing Hosts on the live settings re-routes the next request", 2, s =>
                    {
                        s.Endpoints.Clear();
                        s.Endpoints.Add(HostEp("ep-exact", "o1", "a.example.com"));
                        s.Endpoints.Add(HostEp("ep-any", "o2"));
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o2", await V6IntKit.GetHostAsync(h, "new.example.com", "/api/users").ConfigureAwait(false), "before");
                        h.Settings.Endpoints[0].Hosts = new List<string> { "new.example.com" };
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "new.example.com", "/api/users").ConfigureAwait(false), "after");
                    }),
                }
            );
        }

        #endregion

        #region Match-Conditions

        private static MatchCondition Cond(MatchConditionSourceEnum source, string name, MatchConditionOperatorEnum op, string? value = null, bool ignoreCase = false)
        {
            return new MatchCondition(source, name, op, value) { IgnoreCase = ignoreCase };
        }

        /// <summary>
        /// Conditioned endpoint ep-cond (o1) listed AFTER an unconditioned fallback ep-fallback (o2), same path.
        /// </summary>
        private static Action<SwitchboardSettings> Conditioned(params MatchCondition[] conditions)
        {
            return s =>
            {
                ApiEndpoint fallback = V6IntKit.Endpoint("ep-fallback", "o2", "/api/users");
                ApiEndpoint cond = V6IntKit.Endpoint("ep-cond", "o1", "/api/users");
                cond.MatchConditions = new List<MatchCondition>(conditions);
                s.Endpoints.Clear();
                s.Endpoints.Add(fallback);
                s.Endpoints.Add(cond);
            };
        }

        private static TestCaseDescriptor Pred(string caseId, string name, MatchCondition[] conditions, string path, string[] matchHeaders, string[] missHeaders, string? missPath = null)
        {
            return V6IntKit.Case(ConditionSuite, caseId, name, 2, Conditioned(conditions), async h =>
            {
                V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, path, matchHeaders).ConfigureAwait(false), "matching request -> conditioned endpoint");
                V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, missPath ?? path, missHeaders).ConfigureAwait(false), "non-matching request -> fallback");
            });
        }

        private static string[] Hd(params string[] pairs)
        {
            return pairs;
        }

        private static TestCaseDescriptor MC(string caseId, string name, int origins, Action<SwitchboardSettings> configure, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(ConditionSuite, caseId, name, origins, configure, body);
        }

        /// <summary>
        /// Match condition suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor MatchConditionSuite()
        {
            MatchConditionSourceEnum header = MatchConditionSourceEnum.Header;
            MatchConditionSourceEnum query = MatchConditionSourceEnum.Query;
            MatchConditionSourceEnum cookie = MatchConditionSourceEnum.Cookie;

            return new TestSuiteDescriptor(
                suiteId: ConditionSuite,
                displayName: "V6 Integration: Header/Query/Cookie Route Predicates",
                cases: new List<TestCaseDescriptor>
                {
                    Pred("HeaderEquals", "Header Equals selects the conditioned endpoint",
                        new[] { Cond(header, "X-Version", MatchConditionOperatorEnum.Equals, "2") }, "/api/users",
                        Hd("X-Version", "2"), Hd("X-Version", "1")),
                    Pred("HeaderEqualsCaseSensitive", "Header Equals is case-sensitive on the value by default",
                        new[] { Cond(header, "X-Env", MatchConditionOperatorEnum.Equals, "beta") }, "/api/users",
                        Hd("X-Env", "beta"), Hd("X-Env", "BETA")),
                    Pred("HeaderEqualsIgnoreCase", "IgnoreCase makes Equals case-insensitive",
                        new[] { Cond(header, "X-Env", MatchConditionOperatorEnum.Equals, "beta", true) }, "/api/users",
                        Hd("X-Env", "BeTa"), Hd("X-Env", "gamma")),
                    Pred("HeaderNameCaseInsensitive", "Header names in conditions are case-insensitive",
                        new[] { Cond(header, "x-VERSION", MatchConditionOperatorEnum.Equals, "2") }, "/api/users",
                        Hd("X-Version", "2"), Hd()),
                    Pred("HeaderNotEquals", "NotEquals matches a different value or an absent header",
                        new[] { Cond(header, "X-Env", MatchConditionOperatorEnum.NotEquals, "prod") }, "/api/users",
                        Hd("X-Env", "dev"), Hd("X-Env", "prod")),
                    Pred("HeaderNotEqualsAbsent", "NotEquals matches when the header is absent",
                        new[] { Cond(header, "X-Env", MatchConditionOperatorEnum.NotEquals, "prod") }, "/api/users",
                        Hd(), Hd("X-Env", "prod")),
                    Pred("HeaderPrefix", "Prefix matches the start of the value",
                        new[] { Cond(header, "User-Agent", MatchConditionOperatorEnum.Prefix, "MobileApp/") }, "/api/users",
                        Hd("User-Agent", "MobileApp/3.1"), Hd("User-Agent", "Mozilla/5.0 MobileApp/3.1")),
                    Pred("HeaderSuffix", "Suffix matches the end of the value",
                        new[] { Cond(header, "X-Client", MatchConditionOperatorEnum.Suffix, "-canary") }, "/api/users",
                        Hd("X-Client", "web-canary"), Hd("X-Client", "canary-web")),
                    Pred("HeaderContains", "Contains matches a substring",
                        new[] { Cond(header, "X-Features", MatchConditionOperatorEnum.Contains, "newui") }, "/api/users",
                        Hd("X-Features", "a,newui,b"), Hd("X-Features", "a,b")),
                    Pred("HeaderRegex", "Regex matches the value",
                        new[] { Cond(header, "X-Tenant", MatchConditionOperatorEnum.Regex, "^t-[0-9]{3}$") }, "/api/users",
                        Hd("X-Tenant", "t-123"), Hd("X-Tenant", "t-12345")),
                    Pred("HeaderRegexIgnoreCase", "Regex honors IgnoreCase",
                        new[] { Cond(header, "X-Tenant", MatchConditionOperatorEnum.Regex, "^acme", true) }, "/api/users",
                        Hd("X-Tenant", "ACME-corp"), Hd("X-Tenant", "corp-acme")),
                    MC("HeaderRegexInvalid", "An invalid regex never matches, so requests fall through", 2, Conditioned(Cond(header, "X-Tenant", MatchConditionOperatorEnum.Regex, "([unclosed")), async h =>
                    {
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "X-Tenant", "([unclosed").ConfigureAwait(false), "literal value");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "X-Tenant", "anything").ConfigureAwait(false), "other value");
                    }),
                    Pred("HeaderIn", "In matches any listed value",
                        new[] { Cond(header, "X-Region", MatchConditionOperatorEnum.In, "us-east, us-west ,eu") }, "/api/users",
                        Hd("X-Region", "us-west"), Hd("X-Region", "ap-south")),
                    Pred("HeaderPresent", "Present matches when the header exists with any value",
                        new[] { Cond(header, "X-Debug", MatchConditionOperatorEnum.Present) }, "/api/users",
                        Hd("X-Debug", "anything"), Hd()),
                    Pred("HeaderAbsent", "Absent matches only when the header is missing",
                        new[] { Cond(header, "X-Legacy", MatchConditionOperatorEnum.Absent) }, "/api/users",
                        Hd(), Hd("X-Legacy", "1")),
                    Pred("QueryEquals", "Query Equals selects by query parameter",
                        new[] { Cond(query, "beta", MatchConditionOperatorEnum.Equals, "true") }, "/api/users?beta=true",
                        Hd(), Hd(), "/api/users?beta=false"),
                    Pred("QueryPresent", "Query Present selects when the parameter exists",
                        new[] { Cond(query, "debug", MatchConditionOperatorEnum.Present) }, "/api/users?debug=1",
                        Hd(), Hd(), "/api/users?other=1"),
                    Pred("QueryIn", "Query In selects by a list of values",
                        new[] { Cond(query, "plan", MatchConditionOperatorEnum.In, "pro,enterprise") }, "/api/users?plan=enterprise",
                        Hd(), Hd(), "/api/users?plan=free"),
                    Pred("CookieEquals", "Cookie Equals selects by cookie value",
                        new[] { Cond(cookie, "variant", MatchConditionOperatorEnum.Equals, "b") }, "/api/users",
                        Hd("Cookie", "session=1; variant=b"), Hd("Cookie", "session=1; variant=a")),
                    Pred("CookiePresent", "Cookie Present selects when the cookie exists",
                        new[] { Cond(cookie, "beta_opt_in", MatchConditionOperatorEnum.Present) }, "/api/users",
                        Hd("Cookie", "beta_opt_in=yes"), Hd("Cookie", "other=1")),
                    Pred("CookieNameCaseSensitive", "Cookie names are case-sensitive",
                        new[] { Cond(cookie, "Variant", MatchConditionOperatorEnum.Present) }, "/api/users",
                        Hd("Cookie", "Variant=1"), Hd("Cookie", "variant=1")),
                    Pred("AllConditionsRequired", "All conditions must hold (AND)",
                        new[]
                        {
                            Cond(header, "X-Version", MatchConditionOperatorEnum.Equals, "2"),
                            Cond(query, "beta", MatchConditionOperatorEnum.Present)
                        }, "/api/users?beta=1",
                        Hd("X-Version", "2"), Hd("X-Version", "1")),
                    Pred("AllConditionsRequiredQueryMissing", "A missing second condition falls through",
                        new[]
                        {
                            Cond(header, "X-Version", MatchConditionOperatorEnum.Equals, "2"),
                            Cond(query, "beta", MatchConditionOperatorEnum.Present)
                        }, "/api/users?beta=1",
                        Hd("X-Version", "2"), Hd("X-Version", "2"), "/api/users"),

                    MC("NoMatchNoFallback400", "When conditions fail and no unconditioned endpoint exists the result is 400", 1, s =>
                    {
                        ApiEndpoint cond = V6IntKit.Endpoint("ep-cond", "o1", "/api/users");
                        cond.MatchConditions = new List<MatchCondition> { Cond(header, "X-Version", MatchConditionOperatorEnum.Equals, "2") };
                        s.Endpoints.Clear();
                        s.Endpoints.Add(cond);
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users", "X-Version", "2").ConfigureAwait(false), "match");
                        V6IntKit.Status(400, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "no match");
                    }),

                    MC("ThreeWaySplit", "Different header values select different origins for the same path", 3, s =>
                    {
                        ApiEndpoint v1 = V6IntKit.Endpoint("ep-v1", "o1", "/api/users");
                        v1.MatchConditions = new List<MatchCondition> { Cond(header, "X-Version", MatchConditionOperatorEnum.Equals, "1") };
                        ApiEndpoint v2 = V6IntKit.Endpoint("ep-v2", "o2", "/api/users");
                        v2.MatchConditions = new List<MatchCondition> { Cond(header, "X-Version", MatchConditionOperatorEnum.Equals, "2") };
                        ApiEndpoint def = V6IntKit.Endpoint("ep-default", "o3", "/api/users");
                        s.Endpoints.Clear();
                        s.Endpoints.Add(def);
                        s.Endpoints.Add(v1);
                        s.Endpoints.Add(v2);
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users", "X-Version", "1").ConfigureAwait(false), "v1");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "X-Version", "2").ConfigureAwait(false), "v2");
                        V6IntKit.ServedBy("o3", await V6IntKit.GetAsync(h, "/api/users", "X-Version", "3").ConfigureAwait(false), "default");
                        V6IntKit.ServedBy("o3", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "default (no header)");
                    }),

                    MC("SameTierFirstConditionedWins", "Two conditioned endpoints that both match: the first listed wins", 2, s =>
                    {
                        ApiEndpoint a = V6IntKit.Endpoint("ep-a", "o1", "/api/users");
                        a.MatchConditions = new List<MatchCondition> { Cond(header, "X-A", MatchConditionOperatorEnum.Present) };
                        ApiEndpoint b = V6IntKit.Endpoint("ep-b", "o2", "/api/users");
                        b.MatchConditions = new List<MatchCondition> { Cond(header, "X-B", MatchConditionOperatorEnum.Present) };
                        s.Endpoints.Clear();
                        s.Endpoints.Add(a);
                        s.Endpoints.Add(b);
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users", "X-A", "1", "X-B", "1").ConfigureAwait(false), "both match -> first");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "X-B", "1").ConfigureAwait(false), "only b");
                    }),

                    MC("ConditionedPathMissFallsThrough", "A matching conditioned endpoint without the path falls through to the unconditioned one", 2, s =>
                    {
                        ApiEndpoint cond = V6IntKit.Endpoint("ep-cond", "o1", "/api/data");
                        cond.MatchConditions = new List<MatchCondition> { Cond(header, "X-Version", MatchConditionOperatorEnum.Equals, "2") };
                        ApiEndpoint fallback = V6IntKit.Endpoint("ep-fallback", "o2", "/api/users", "/api/data");
                        s.Endpoints.Clear();
                        s.Endpoints.Add(cond);
                        s.Endpoints.Add(fallback);
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "X-Version", "2").ConfigureAwait(false), "path only on fallback");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/data", "X-Version", "2").ConfigureAwait(false), "path on conditioned");
                    }),

                    MC("HostTierBeatsConditions", "An exact-host endpoint without conditions beats an any-host endpoint with matching conditions", 2, s =>
                    {
                        ApiEndpoint host = V6IntKit.Endpoint("ep-host", "o1", "/api/users");
                        host.Hosts = new List<string> { "a.example.com" };
                        ApiEndpoint cond = V6IntKit.Endpoint("ep-cond", "o2", "/api/users");
                        cond.MatchConditions = new List<MatchCondition> { Cond(header, "X-Version", MatchConditionOperatorEnum.Present) };
                        s.Endpoints.Clear();
                        s.Endpoints.Add(cond);
                        s.Endpoints.Add(host);
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "a.example.com", "/api/users", "X-Version", "2").ConfigureAwait(false), "exact host wins");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetHostAsync(h, "b.example.com", "/api/users", "X-Version", "2").ConfigureAwait(false), "other host uses conditions");
                    }),

                    MC("WildcardTierBeatsAnyConditioned", "A wildcard-host endpoint beats an any-host conditioned endpoint", 2, s =>
                    {
                        ApiEndpoint wild = V6IntKit.Endpoint("ep-wild", "o1", "/api/users");
                        wild.Hosts = new List<string> { "*.example.com" };
                        ApiEndpoint cond = V6IntKit.Endpoint("ep-cond", "o2", "/api/users");
                        cond.MatchConditions = new List<MatchCondition> { Cond(header, "X-Version", MatchConditionOperatorEnum.Present) };
                        s.Endpoints.Clear();
                        s.Endpoints.Add(cond);
                        s.Endpoints.Add(wild);
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "x.example.com", "/api/users", "X-Version", "2").ConfigureAwait(false), "wildcard wins");
                    }),

                    MC("ConditionsWithinHostTier", "Within the same host tier, conditioned beats unconditioned", 3, s =>
                    {
                        ApiEndpoint plain = V6IntKit.Endpoint("ep-host", "o1", "/api/users");
                        plain.Hosts = new List<string> { "a.example.com" };
                        ApiEndpoint cond = V6IntKit.Endpoint("ep-host-cond", "o2", "/api/users");
                        cond.Hosts = new List<string> { "a.example.com" };
                        cond.MatchConditions = new List<MatchCondition> { Cond(cookie, "beta", MatchConditionOperatorEnum.Equals, "1") };
                        ApiEndpoint wildCond = V6IntKit.Endpoint("ep-wild-cond", "o3", "/api/users");
                        wildCond.Hosts = new List<string> { "*.example.com" };
                        wildCond.MatchConditions = new List<MatchCondition> { Cond(cookie, "beta", MatchConditionOperatorEnum.Equals, "1") };
                        s.Endpoints.Clear();
                        s.Endpoints.Add(wildCond);
                        s.Endpoints.Add(plain);
                        s.Endpoints.Add(cond);
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o2", await V6IntKit.GetHostAsync(h, "a.example.com", "/api/users", "Cookie", "beta=1").ConfigureAwait(false), "exact+cond");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetHostAsync(h, "a.example.com", "/api/users").ConfigureAwait(false), "exact plain");
                        V6IntKit.ServedBy("o3", await V6IntKit.GetHostAsync(h, "b.example.com", "/api/users", "Cookie", "beta=1").ConfigureAwait(false), "wildcard+cond");
                        V6IntKit.Status(400, await V6IntKit.GetHostAsync(h, "b.example.com", "/api/users").ConfigureAwait(false), "wildcard without cookie: no endpoint");
                    }),

                    MC("ConditionsPerMethod", "Conditions select per method; a POST without the predicate falls through", 2, s =>
                    {
                        ApiEndpoint cond = V6IntKit.Routes(V6IntKit.Endpoint("ep-cond", "o1", "/api/users"), "POST", "/api/users");
                        cond.MatchConditions = new List<MatchCondition> { Cond(header, "X-Write", MatchConditionOperatorEnum.Equals, "new") };
                        ApiEndpoint fallback = V6IntKit.Routes(V6IntKit.Endpoint("ep-fallback", "o2", "/api/users"), "POST", "/api/users");
                        s.Endpoints.Clear();
                        s.Endpoints.Add(fallback);
                        s.Endpoints.Add(cond);
                    }, async h =>
                    {
                        V6Response a = await V6IntKit.SendAsync(h, HttpMethod.Post, "/api/users", null, "{}", "X-Write", "new").ConfigureAwait(false);
                        V6Response b = await V6IntKit.SendAsync(h, HttpMethod.Post, "/api/users", null, "{}").ConfigureAwait(false);
                        Check.Equal("o1", a.OriginId, "POST with predicate: " + a);
                        Check.Equal("o2", b.OriginId, "POST without predicate: " + b);
                    }),

                    MC("LiveConditionsChange", "Conditions changed on the live settings apply to the next request", 2, Conditioned(Cond(header, "X-Version", MatchConditionOperatorEnum.Equals, "2")), async h =>
                    {
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users", "X-Version", "3").ConfigureAwait(false), "before");
                        h.Settings.Endpoints[1].MatchConditions = new List<MatchCondition> { Cond(header, "X-Version", MatchConditionOperatorEnum.Equals, "3") };
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users", "X-Version", "3").ConfigureAwait(false), "after");
                    }),

                    MC("ConditionsUseRawHeadersNotRules", "Predicates evaluate client headers, not values added by request header rules", 2, s =>
                    {
                        Conditioned(Cond(header, "X-Injected", MatchConditionOperatorEnum.Present))(s);
                        s.Endpoints[0].HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "X-Injected", "1"));
                    }, async h =>
                    {
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "rule header does not affect routing");
                        Check.Equal("1", h.Origins[1].LastRequestHeader("X-Injected"), "rule still applied at origin");
                    }),
                }
            );
        }

        #endregion
    }
}
