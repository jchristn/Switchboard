namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Threading.Tasks;

    using SyslogLogging;
    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Switchboard.Core.SharedState;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Gateway-level shared state tests: learned affinity and shared rate limits through a real daemon with the memory
    /// store, and store failure behavior against a Redis endpoint that does not answer.
    /// </summary>
    public static partial class V7SharedStateSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites that need no Docker.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    GatewaySuite()
                };
            }
        }

        #endregion

        #region Private-Members

        private const string SessionHeader = "Mcp-Session-Id";

        #endregion

        #region Gateway

        private static TestSuiteDescriptor GatewaySuite()
        {
            const string s = "V7Int_SharedState";
            return new TestSuiteDescriptor(
                suiteId: s,
                displayName: "V7 Integration: learned affinity and shared rate limits (memory store, unreachable store)",
                cases: new List<TestCaseDescriptor>
                {
                    PolicyTestKit.AsyncCase(s, "UnreachableRedisFailsFast", "an unreachable Redis throws SharedStateStoreException quickly, naming no key", async () =>
                    {
                        RedisSharedStateSettings rs = new RedisSharedStateSettings { Endpoint = "127.0.0.1:1", TimeoutMs = 200 };
                        using RedisSharedStateStore store = new RedisSharedStateStore("redis", rs, null);
                        DateTime start = DateTime.UtcNow;
                        SharedStateStoreException? caught = null;
                        try
                        {
                            await store.IncrementAsync("rl|secret-client-key", 1, TimeSpan.FromSeconds(10));
                        }
                        catch (SharedStateStoreException e)
                        {
                            caught = e;
                        }
                        Check.True(caught != null, "failure surfaced");
                        Check.Equal("incr", caught!.Operation, "operation named");
                        Check.False(caught.Message.Contains("secret-client-key", StringComparison.Ordinal), "key not in the message");
                        Check.True((DateTime.UtcNow - start).TotalSeconds < 10, "fails within the timeout, not hanging");
                        Check.False(await store.PingAsync(), "ping reports down");
                        Check.False(store.IsAvailable, "health signal down");
                    }),
                    PolicyTestKit.AsyncCase(s, "UnreachableStoreLogNamesServer", "the failure warning names PepperX for the PepperX store and Redis for the Redis store", async () =>
                    {
                        foreach (string name in new[] { "pepperx", "redis" })
                        {
                            ConcurrentQueue<string> lines = new ConcurrentQueue<string>();
                            LoggingModule logging = new LoggingModule();
                            logging.Settings.EnableConsole = false;
                            logging.Settings.MinimumSeverity = Severity.Debug;
                            logging.MessageLogged += entry =>
                            {
                                if (entry?.Message != null) lines.Enqueue(entry.Message);
                            };
                            RedisSharedStateSettings rs = new RedisSharedStateSettings { Endpoint = "127.0.0.1:1", TimeoutMs = 200 };
                            using RedisSharedStateStore store = new RedisSharedStateStore(name, rs, logging);
                            Check.False(await store.PingAsync(), name + ": ping reports down");
                            string expected = (name == "pepperx" ? "PepperX" : "Redis") + " at 127.0.0.1:1";
                            Check.True(lines.Any(l => l.Contains(expected, StringComparison.Ordinal)), name + ": a warning names '" + expected + "'");
                            if (name == "pepperx") Check.False(lines.Any(l => l.Contains("Redis at", StringComparison.Ordinal)), "pepperx: no warning calls it Redis");
                        }
                    }),
                    GatewayCase(s, "LearnedSticks", "initialize, then calls carrying the session land on the issuing origin", st => Learning(st, 300), async h =>
                    {
                        string session = await InitializeAsync(h);
                        string issuer = IssuerOf(session);
                        for (int i = 0; i < 6; i++)
                            V6IntKit.ServedBy(issuer, await V6IntKit.GetAsync(h, "/api/users", SessionHeader, session), "call " + i);
                        Check.True(ServedBy(await GetManyAsync(h, 4, null)).Count == 2, "requests without a session still spread");
                    }),
                    GatewayCase(s, "Failover", "when the issuing origin goes down, the entry is removed and normal selection applies", st => Learning(st, 300), async h =>
                    {
                        string session = await InitializeAsync(h);
                        string issuer = IssuerOf(session);
                        OriginHost down = h.Origins.First(o => o.ServerName == issuer);
                        down.HealthStatusCode = 500;
                        await WaitForHealthAsync(h, issuer, false);
                        V6Response moved = await V6IntKit.GetAsync(h, "/api/users", SessionHeader, session);
                        Check.False(moved.OriginId == issuer, "served by another origin while the issuer is down");
                        down.HealthStatusCode = 200;
                        await WaitForHealthAsync(h, issuer, true);
                        Check.Equal(2, ServedBy(await GetManyAsync(h, 4, session)).Count, "entry was removed: the session no longer pins");
                    }),
                    GatewayCase(s, "TtlExpiry", "an unused entry expires after LearnedTtlSeconds", st => Learning(st, 1), async h =>
                    {
                        string session = await InitializeAsync(h);
                        V6IntKit.ServedBy(IssuerOf(session), await V6IntKit.GetAsync(h, "/api/users", SessionHeader, session), "pinned while fresh");
                        await Task.Delay(2500);
                        Check.Equal(2, ServedBy(await GetManyAsync(h, 4, session)).Count, "expired: requests spread again");
                    }),
                    GatewayCase(s, "Delete", "a DELETE carrying the session goes to the issuer and removes the entry", st => Learning(st, 300), async h =>
                    {
                        string session = await InitializeAsync(h);
                        string issuer = IssuerOf(session);
                        V6Response del = await V6IntKit.SendAsync(h, HttpMethod.Delete, "/api/users/1", null, null, SessionHeader, session);
                        Check.Equal(204, del.Status, "DELETE proxied");
                        Check.Equal(issuer, del.OriginId, "DELETE went to the issuer");
                        Check.Equal(2, ServedBy(await GetManyAsync(h, 4, session)).Count, "entry removed");
                    }),
                    GatewayCase(s, "SharedRateLimitMemoryStore", "Shared scope on the memory store: limit, 429, Retry-After, RateLimit headers", st => SharedLimit(st, 3, RateLimitStoreFailureEnum.LocalFallback), async h =>
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            V6Response ok = await V6IntKit.GetAsync(h, "/api/users");
                            V6IntKit.Status(200, ok, "request " + i);
                            Check.Equal("3", ok.Header("RateLimit-Limit"), "limit header");
                            Check.Equal((2 - i).ToString(), ok.Header("RateLimit-Remaining"), "remaining header " + i);
                        }
                        V6Response limited = await V6IntKit.GetAsync(h, "/api/users");
                        V6IntKit.Status(429, limited, "fourth");
                        Check.True(Int32.Parse(limited.Header("Retry-After") ?? "0") >= 1, "Retry-After at least 1");
                        Check.Equal("0", limited.Header("RateLimit-Remaining"), "none remaining");
                    }),
                    GatewayCase(s, "StoreDownLocalFallback", "unreachable store with LocalFallback: the per-instance bucket enforces the limit", st =>
                    {
                        SharedLimit(st, 3, RateLimitStoreFailureEnum.LocalFallback);
                        Unreachable(st);
                    }, async h =>
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            V6Response ok = await V6IntKit.GetAsync(h, "/api/users");
                            V6IntKit.Status(200, ok, "request " + i);
                            Check.Equal("3", ok.Header("RateLimit-Limit"), "headers from the local bucket");
                        }
                        V6Response limited = await V6IntKit.GetAsync(h, "/api/users");
                        V6IntKit.Status(429, limited, "local limit");
                        Check.True(limited.Header("Retry-After") != null, "Retry-After sent");
                    }),
                    GatewayCase(s, "StoreDownFailOpen", "unreachable store with FailOpen: requests pass without RateLimit headers", st =>
                    {
                        SharedLimit(st, 1, RateLimitStoreFailureEnum.FailOpen);
                        Unreachable(st);
                    }, async h =>
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            V6Response ok = await V6IntKit.GetAsync(h, "/api/users");
                            V6IntKit.Status(200, ok, "request " + i);
                            V6IntKit.NoHeader(ok, "RateLimit-Limit", "no headers when no limit applies");
                        }
                    }),
                    GatewayCase(s, "StoreDownLearnedAffinity", "unreachable store: learned affinity falls back to normal selection without errors", st =>
                    {
                        Learning(st, 300);
                        Unreachable(st);
                    }, async h =>
                    {
                        V6Response init = await V6IntKit.SendAsync(h, HttpMethod.Post, "/api/users", null, "{}");
                        Check.Equal(201, init.Status, "initialize proxied");
                        Check.Equal(2, ServedBy(await GetManyAsync(h, 4, "sess-" + init.OriginId)).Count, "requests spread");
                    })
                });
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor GatewayCase(string suiteId, string caseId, string name, Action<SwitchboardSettings> configure, Func<ProxyHarness, Task> body)
        {
            return new TestCaseDescriptor(suiteId: suiteId, caseId: caseId, displayName: name, executeAsync: async ct =>
            {
                using ProxyHarness h = Gateway(configure, null);
                await h.StartAsync(ct).ConfigureAwait(false);
                IssueSessions(h);
                await body(h).ConfigureAwait(false);
            });
        }

        /// <summary>
        /// A gateway with two origins (o1, o2) behind one endpoint "mcp" (GET, POST /api/users; DELETE /api/users/{id}).
        /// With <paramref name="shareOriginsWith"/>, its origins point at that harness's origin hosts, so two gateways
        /// front the same origins.
        /// </summary>
        private static ProxyHarness Gateway(Action<SwitchboardSettings> configure, ProxyHarness? shareOriginsWith)
        {
            return new ProxyHarness(V6IntKit.Names(2), configure: settings =>
            {
                ApiEndpoint ep = V6IntKit.Endpoint("mcp", "o1", "/api/users");
                V6IntKit.Routes(ep, "POST", "/api/users");
                V6IntKit.Routes(ep, "DELETE", "/api/users/{id}");
                ep.OriginServers = settings.Origins.Select(o => o.Identifier).ToList();
                settings.Endpoints.Clear();
                settings.Endpoints.Add(ep);
                for (int i = 0; i < settings.Origins.Count; i++)
                {
                    OriginServer o = settings.Origins[i];
                    o.HealthyThreshold = 1;
                    o.UnhealthyThreshold = 1;
                    o.MaxFailures = 0;
                    if (shareOriginsWith != null) o.Port = shareOriginsWith.Settings.Origins[i].Port;
                }
                configure(settings);
            });
        }

        // Each origin issues its own session value on every response until the test reads it.
        private static void IssueSessions(ProxyHarness h)
        {
            foreach (OriginHost o in h.Origins) o.ExtraResponseHeaders[SessionHeader] = "sess-" + o.ServerName;
        }

        private static void StopIssuing(ProxyHarness h)
        {
            foreach (OriginHost o in h.Origins) o.ExtraResponseHeaders.TryRemove(SessionHeader, out _);
        }

        private static string IssuerOf(string session)
        {
            return session.Substring("sess-".Length);
        }

        // MCP initialize: a POST whose response issues the session. Later responses carry no session header, so any
        // routing seen afterwards comes from what was learned here.
        private static async Task<string> InitializeAsync(ProxyHarness h)
        {
            V6Response init = await V6IntKit.SendAsync(h, HttpMethod.Post, "/api/users", null, "{}");
            Check.Equal(201, init.Status, "initialize proxied");
            string? session = init.Header(SessionHeader);
            Check.True(session != null, "initialize response carries the session");
            Check.Equal("sess-" + init.OriginId, session, "the issuing origin's session");
            StopIssuing(h);
            return session!;
        }

        private static void Learning(SwitchboardSettings st, int ttlSeconds)
        {
            ApiEndpoint ep = st.Endpoints[0];
            ep.Affinity.LearnFromResponseHeader = SessionHeader;
            ep.Affinity.LearnedTtlSeconds = ttlSeconds;
        }

        private static void SharedLimit(SwitchboardSettings st, int limit, RateLimitStoreFailureEnum onFailure)
        {
            ApiEndpoint ep = st.Endpoints[0];
            ep.RateLimit.Enabled = true;
            ep.RateLimit.PermitLimit = limit;
            ep.RateLimit.WindowSeconds = 3600;
            ep.RateLimit.KeySource = RequestKeySourceEnum.Global;
            ep.RateLimit.Scope = RateLimitScopeEnum.Shared;
            ep.RateLimit.OnStoreFailure = onFailure;
        }

        private static void Unreachable(SwitchboardSettings st)
        {
            st.SharedState.Store = SharedStateStoreEnum.Redis;
            st.SharedState.Redis.Endpoint = "127.0.0.1:1";
            st.SharedState.Redis.TimeoutMs = 200;
        }

        private static async Task<List<V6Response>> GetManyAsync(ProxyHarness h, int count, string? session)
        {
            List<V6Response> ret = new List<V6Response>();
            for (int i = 0; i < count; i++)
            {
                V6Response r = session == null
                    ? await V6IntKit.GetAsync(h, "/api/users")
                    : await V6IntKit.GetAsync(h, "/api/users", SessionHeader, session);
                V6IntKit.Status(200, r, "request " + i);
                ret.Add(r);
            }
            return ret;
        }

        private static HashSet<string> ServedBy(List<V6Response> responses)
        {
            return new HashSet<string>(responses.Select(r => r.OriginId ?? ""), StringComparer.Ordinal);
        }

        private static async Task WaitForHealthAsync(ProxyHarness h, string originId, bool healthy)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                OriginServer? o = h.Settings.Origins.FirstOrDefault(x => x.Identifier == originId);
                if (o != null && o.Healthy == healthy) return;
                await Task.Delay(100);
            }
            throw new TimeoutException("origin " + originId + " did not become " + (healthy ? "healthy" : "unhealthy"));
        }

        #endregion
    }
}
