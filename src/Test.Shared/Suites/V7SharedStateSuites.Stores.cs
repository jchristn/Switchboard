namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Switchboard.Core.SharedState;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Shared state against live stores in Docker (<see cref="CacheStoreFixture"/>): Redis, and PepperX in Memory and
    /// Durable mode over RESP. Each target runs the store contract, two gateways enforcing one rate limit, and learned
    /// affinity across two gateways. Skipped without Docker. The same cases also run against a PepperX node you already
    /// run, named by <c>SWITCHBOARD_TEST_PEPPERX</c> (<c>host:port</c> of its RESP port); that suite is skipped when the
    /// variable is not set.
    /// </summary>
    public static partial class V7SharedStateSuites
    {
        #region Public-Members

        /// <summary>
        /// Environment variable naming a running PepperX node's RESP port (<c>host:port</c>) for
        /// <c>V7Int_SharedStatePepperX</c>. Unset skips that suite.
        /// </summary>
        public const string PepperXVariable = "SWITCHBOARD_TEST_PEPPERX";

        /// <summary>
        /// Suites that need a live store: Docker (they skip without it), or the PepperX node in
        /// <see cref="PepperXVariable"/> (skipped when it is not set).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Stores
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    StoresSuite(),
                    ExternalPepperXSuite()
                };
            }
        }

        #endregion

        #region Private-Members

        private static readonly StateTarget[] _StateTargets = new[]
        {
            new StateTarget("Redis", SharedStateStoreEnum.Redis, () => CacheStoreFixture.Instance.RedisEndpoint),
            new StateTarget("PepperXMemory", SharedStateStoreEnum.PepperX, () => CacheStoreFixture.Instance.PepperXMemoryResp),
            new StateTarget("PepperXDurable", SharedStateStoreEnum.PepperX, () => CacheStoreFixture.Instance.PepperXDurableResp)
        };

        #endregion

        #region Stores

        private static TestSuiteDescriptor StoresSuite()
        {
            const string s = "V7Int_SharedStateStores";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (StateTarget t in _StateTargets) cases.AddRange(TargetCases(s, t, CacheStoreFixture.SkipReason));

            cases.Add(StateCase(s, CacheStoreFixture.SkipReason, "Redis_PausedStore", "Redis paused: LocalFallback keeps a per-instance limit, then the shared count resumes", async () =>
            {
                string prefix = Prefix();
                using ProxyHarness h = Gateway(st =>
                {
                    SharedLimit(st, 2, RateLimitStoreFailureEnum.LocalFallback);
                    _StateTargets[0].Configure(st.SharedState, prefix);
                }, null);
                await h.StartAsync();
                V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users"), "first, counted in Redis");

                List<int> during = new List<int>();
                CacheStoreFixture.Instance.RestartRedis(() =>
                {
                    for (int i = 0; i < 3; i++) during.Add(V6IntKit.GetAsync(h, "/api/users").GetAwaiter().GetResult().Status);
                });
                Check.Equal(2, during.Count(x => x == 200), "the local bucket admits its own two while Redis is paused");
                Check.Equal(429, during.Last(), "then limits");

                // Commands that timed out while Redis was paused may still run when it resumes, so reset the shared
                // counters; the local bucket is spent, so a 200 now can only come from the shared count.
                using (ISharedStateStore direct = _StateTargets[0].Create(prefix))
                {
                    await DeleteGlobalCountersAsync(direct);
                }
                bool resumed = await V6IntKit.WaitUntilAsync(() => V6IntKit.GetAsync(h, "/api/users").GetAwaiter().GetResult().Status == 200, 15000);
                Check.True(resumed, "the shared count admits again once Redis answers");
                V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users"), "second of the shared two");
                V6IntKit.Status(429, await V6IntKit.GetAsync(h, "/api/users"), "and the shared limit applies again");
            }));

            cases.Add(StateCase(s, CacheStoreFixture.SkipReason, "PepperXMemory_RestartedStore", "PepperX Memory restarted: requests keep being served, state is gone, and the shared count resumes", async () =>
            {
                StateTarget target = _StateTargets[1];
                string prefix = Prefix();
                using ProxyHarness h = Gateway(st =>
                {
                    SharedLimit(st, 2, RateLimitStoreFailureEnum.LocalFallback);
                    target.Configure(st.SharedState, prefix);
                }, null);
                await h.StartAsync();
                V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users"), "first, counted in PepperX");
                using (ISharedStateStore direct = target.Create(prefix))
                {
                    await direct.SetAsync("marker", "before-restart", TimeSpan.FromMinutes(5));
                }

                // Send requests for as long as the node is restarting: none may fail because the store is down.
                List<int> during = new List<int>();
                using (CancellationTokenSource stop = new CancellationTokenSource())
                {
                    Task load = Task.Run(async () =>
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users");
                            lock (during) during.Add(r.Status);
                            await Task.Delay(100);
                        }
                    });
                    CacheStoreFixture.Instance.RestartPepperX(true);
                    stop.Cancel();
                    await load;
                }
                Check.True(during.Count > 0, "requests were sent during the restart");
                Check.True(during.All(x => x == 200 || x == 429), "every request during the restart got 200 or 429, never a 5xx");

                using (ISharedStateStore direct = target.Create(prefix))
                {
                    Check.True(await direct.GetAsync("marker") == null, "Memory mode keeps nothing across a restart");
                    await DeleteGlobalCountersAsync(direct);
                }

                // The gateway reconnects on its own; once it does, the shared count (reset above) admits two.
                bool resumed = await V6IntKit.WaitUntilAsync(() => V6IntKit.GetAsync(h, "/api/users").GetAwaiter().GetResult().Status == 200, 30000);
                Check.True(resumed, "the shared count admits again once PepperX answers");
                using (ISharedStateStore direct = target.Create(prefix))
                {
                    bool counted = await V6IntKit.WaitUntilAsync(() => CountGlobal(direct) >= 1, 10000);
                    Check.True(counted, "requests are counted in PepperX again");
                }
            }));

            return new TestSuiteDescriptor(suiteId: s, displayName: "V7 Integration: shared state on Redis and PepperX (Docker)", cases: cases);
        }

        private static TestSuiteDescriptor ExternalPepperXSuite()
        {
            const string s = "V7Int_SharedStatePepperX";
            string? endpoint = Environment.GetEnvironmentVariable(PepperXVariable);
            string? skipReason = String.IsNullOrWhiteSpace(endpoint)
                ? PepperXVariable + " is not set; set it to the host:port of a running PepperX node's RESP port"
                : null;
            StateTarget target = new StateTarget("PepperX", SharedStateStoreEnum.PepperX, () => endpoint!.Trim());
            return new TestSuiteDescriptor(
                suiteId: s,
                displayName: "V7 Integration: shared state on the PepperX node in " + PepperXVariable,
                cases: TargetCases(s, target, skipReason));
        }

        private static List<TestCaseDescriptor> TargetCases(string s, StateTarget t, string? skipReason)
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(StateCase(s, skipReason, t.Id + "_Contract", t.Id + ": get, set, refresh, set-if-absent, increment with ttl, delete, expiry", async () =>
            {
                string prefix = Prefix();
                using ISharedStateStore store = t.Create(prefix);
                using ISharedStateStore other = t.Create(Prefix());

                Check.True(await store.PingAsync(), "ping");
                Check.True(store.IsAvailable, "available once connected");
                Check.True(await store.GetAsync("absent") == null, "absent");
                await store.SetAsync("k", "v1", TimeSpan.FromMinutes(5));
                Check.Equal("v1", await store.GetAsync("k"), "read back");
                await store.SetAsync("k", "v2", TimeSpan.FromMinutes(5));
                Check.Equal("v2", await store.GetAsync("k"), "overwritten");
                Check.True(await other.GetAsync("k") == null, "another prefix does not see it");

                await store.SetAsync("r", "v", TimeSpan.FromSeconds(2));
                Check.True(await store.RefreshAsync("r", TimeSpan.FromMinutes(5)), "refresh of a live value");
                Check.False(await store.RefreshAsync("gone", TimeSpan.FromMinutes(5)), "refresh of an absent value");
                Check.True(await store.GetAsync("gone") == null, "a refresh creates nothing");
                await Task.Delay(3000);
                Check.Equal("v", await store.GetAsync("r"), "the refresh replaced the two-second time-to-live");
                Check.True(await store.DeleteAsync("r"), "refreshed value deleted");

                Check.True(await store.SetIfAbsentAsync("nx", "a", TimeSpan.FromMinutes(5)), "set-if-absent writes");
                Check.False(await store.SetIfAbsentAsync("nx", "b", TimeSpan.FromMinutes(5)), "set-if-absent refuses");
                Check.Equal("a", await store.GetAsync("nx"), "first value kept");

                Check.Equal(1L, await store.IncrementAsync("c", 1, TimeSpan.FromSeconds(2)), "new counter");
                Check.Equal(5L, await store.IncrementAsync("c", 4, TimeSpan.FromSeconds(2)), "added");
                Check.Equal(4L, await store.IncrementAsync("c", -1, TimeSpan.FromSeconds(2)), "negative");
                bool counterExpired = await V6IntKit.WaitUntilAsync(() => store.GetAsync("c").GetAwaiter().GetResult() == null, 10000);
                Check.True(counterExpired, "the counter's ttl was set when it was created");
                Check.Equal(1L, await store.IncrementAsync("c", 1, TimeSpan.FromMinutes(5)), "a new counter after expiry");

                // Sub-second and fractional time-to-live values take the millisecond forms (PX, PSETEX).
                Check.True(await store.SetIfAbsentAsync("nxms", "a", TimeSpan.FromMilliseconds(1500)), "set-if-absent with a millisecond ttl");
                Check.Equal(1L, await store.IncrementAsync("cms", 1, TimeSpan.FromMilliseconds(1500)), "counter with a millisecond ttl");
                await store.SetAsync("ms", "x", TimeSpan.FromMilliseconds(1500));
                bool msExpired = await V6IntKit.WaitUntilAsync(() =>
                    store.GetAsync("ms").GetAwaiter().GetResult() == null
                    && store.GetAsync("nxms").GetAwaiter().GetResult() == null
                    && store.GetAsync("cms").GetAwaiter().GetResult() == null, 10000);
                Check.True(msExpired, "millisecond ttls expire");

                int writers = 20;
                Task<long>[] concurrent = Enumerable.Range(0, writers).Select(_ => store.IncrementAsync("race", 1, TimeSpan.FromMinutes(5))).ToArray();
                long[] results = await Task.WhenAll(concurrent);
                Check.Equal(writers, results.Distinct().Count(), "concurrent increments are atomic");
                Check.Equal((long)writers, results.Max(), "final count");

                await store.SetAsync("short", "x", TimeSpan.FromSeconds(1));
                bool expired = await V6IntKit.WaitUntilAsync(() => store.GetAsync("short").GetAwaiter().GetResult() == null, 10000);
                Check.True(expired, "set with ttl expires");

                Check.True(await store.DeleteAsync("k"), "deleted");
                Check.False(await store.DeleteAsync("k"), "nothing left to delete");
                await store.DeleteAsync("nx");
                await store.DeleteAsync("c");
                await store.DeleteAsync("race");
            }));

            cases.Add(StateCase(s, skipReason, t.Id + "_TwoGatewaysOneLimit", t.Id + ": two gateways on one store enforce one shared rate limit", async () =>
            {
                string prefix = Prefix();
                Action<SwitchboardSettings> configure = st =>
                {
                    SharedLimit(st, 4, RateLimitStoreFailureEnum.LocalFallback);
                    t.Configure(st.SharedState, prefix);
                };
                using ProxyHarness a = Gateway(configure, null);
                await a.StartAsync();
                using ProxyHarness b = Gateway(configure, a);
                await b.StartAsync();

                int allowed = 0;
                V6Response? limited = null;
                for (int i = 0; i < 10; i++)
                {
                    V6Response r = await V6IntKit.GetAsync(i % 2 == 0 ? a : b, "/api/users");
                    if (r.Status == 200) allowed++;
                    else
                    {
                        V6IntKit.Status(429, r, "request " + i);
                        limited = r;
                    }
                }
                Check.Equal(4, allowed, "four requests across both gateways");
                Check.True(limited != null && Int32.Parse(limited.Header("Retry-After") ?? "0") >= 1, "429 with Retry-After");
                Check.Equal("4", limited!.Header("RateLimit-Limit"), "RateLimit-Limit on the 429");
            }));

            cases.Add(StateCase(s, skipReason, t.Id + "_LearnedAcrossGateways", t.Id + ": a session learned through one gateway sticks through the other, and DELETE removes it", async () =>
            {
                string prefix = Prefix();
                Action<SwitchboardSettings> configure = st =>
                {
                    Learning(st, 300);
                    t.Configure(st.SharedState, prefix);
                };
                using ProxyHarness a = Gateway(configure, null);
                await a.StartAsync();
                using ProxyHarness b = Gateway(configure, a);
                await b.StartAsync();
                IssueSessions(a);

                string session = await InitializeAsync(a);
                string issuer = IssuerOf(session);
                for (int i = 0; i < 8; i++)
                {
                    ProxyHarness via = i % 2 == 0 ? b : a;
                    V6IntKit.ServedBy(issuer, await V6IntKit.GetAsync(via, "/api/users", SessionHeader, session), "call " + i + " through gateway " + (i % 2 == 0 ? "B" : "A"));
                }

                V6Response del = await V6IntKit.SendAsync(b, HttpMethod.Delete, "/api/users/1", null, null, SessionHeader, session);
                Check.Equal(204, del.Status, "DELETE through B");
                Check.Equal(issuer, del.OriginId, "DELETE went to the issuer");
                Check.Equal(2, ServedBy(await GetManyAsync(a, 4, session)).Count, "gateway A no longer pins the session");
            }));

            cases.Add(StateCase(s, skipReason, t.Id + "_LearnedExpiresAcrossGateways", t.Id + ": a learned entry left unused past its lifetime expires for both gateways", async () =>
            {
                string prefix = Prefix();
                Action<SwitchboardSettings> configure = st =>
                {
                    Learning(st, 2);
                    t.Configure(st.SharedState, prefix);
                };
                using ProxyHarness a = Gateway(configure, null);
                await a.StartAsync();
                using ProxyHarness b = Gateway(configure, a);
                await b.StartAsync();
                IssueSessions(a);

                string session = await InitializeAsync(a);
                string issuer = IssuerOf(session);
                V6IntKit.ServedBy(issuer, await V6IntKit.GetAsync(b, "/api/users", SessionHeader, session), "B honors the entry A learned");
                await Task.Delay(4000);
                Check.Equal(2, ServedBy(await GetManyAsync(b, 4, session)).Count, "after the lifetime B no longer pins the session");
                Check.Equal(2, ServedBy(await GetManyAsync(a, 4, session)).Count, "nor does A");
            }));

            cases.Add(StateCase(s, skipReason, t.Id + "_LearnedFailoverAcrossGateways", t.Id + ": when the issuer goes down, the other gateway removes the entry and both fall back", async () =>
            {
                string prefix = Prefix();
                Action<SwitchboardSettings> configure = st =>
                {
                    Learning(st, 300);
                    t.Configure(st.SharedState, prefix);
                };
                using ProxyHarness a = Gateway(configure, null);
                await a.StartAsync();
                using ProxyHarness b = Gateway(configure, a);
                await b.StartAsync();
                IssueSessions(a);

                string session = await InitializeAsync(a);
                string issuer = IssuerOf(session);
                OriginHost down = a.Origins.First(o => o.ServerName == issuer);
                down.HealthStatusCode = 500;
                try
                {
                    await WaitForHealthAsync(a, issuer, false);
                    await WaitForHealthAsync(b, issuer, false);
                    V6Response moved = await V6IntKit.GetAsync(b, "/api/users", SessionHeader, session);
                    Check.False(moved.OriginId == issuer, "B sends the session elsewhere");
                }
                finally
                {
                    down.HealthStatusCode = 200;
                }
                await WaitForHealthAsync(a, issuer, true);
                Check.Equal(2, ServedBy(await GetManyAsync(a, 4, session)).Count, "B removed the entry for both gateways");
            }));

            return cases;
        }

        #endregion

        #region Helpers

        private static string Prefix()
        {
            return "sbtest-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ":";
        }

        private static TestCaseDescriptor StateCase(string suiteId, string? skipReason, string caseId, string name, Func<Task> body)
        {
            return new TestCaseDescriptor(suiteId: suiteId, caseId: caseId, displayName: name, executeAsync: _ => body(), tags: null, skipReason: skipReason);
        }

        // The rate limit counters of the "mcp" endpoint's global key (one-hour windows) around now.
        private static async Task DeleteGlobalCountersAsync(ISharedStateStore direct)
        {
            long window = (long)(DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds / 3600;
            for (long w = window - 1; w <= window + 1; w++)
                await direct.DeleteAsync(SharedStateKeys.RateLimit("mcp", 3600, RequestKeyResolver.GlobalKey, w));
        }

        private static long CountGlobal(ISharedStateStore direct)
        {
            long window = (long)(DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds / 3600;
            string? value = direct.GetAsync(SharedStateKeys.RateLimit("mcp", 3600, RequestKeyResolver.GlobalKey, window)).GetAwaiter().GetResult();
            return value == null ? 0 : Int64.Parse(value);
        }

        #endregion

        #region Private-Classes

        private sealed class StateTarget
        {
            public string Id { get; }

            private readonly SharedStateStoreEnum _Store;
            private readonly Func<string> _Endpoint;

            public StateTarget(string id, SharedStateStoreEnum store, Func<string> endpoint)
            {
                Id = id;
                _Store = store;
                _Endpoint = endpoint;
            }

            public void Configure(SharedStateSettings settings, string prefix)
            {
                settings.Store = _Store;
                RedisSharedStateSettings target = _Store == SharedStateStoreEnum.PepperX ? settings.PepperX : settings.Redis;
                target.Endpoint = _Endpoint();
                target.KeyPrefix = prefix;
                target.TimeoutMs = 2000;
            }

            public ISharedStateStore Create(string prefix)
            {
                SharedStateSettings settings = new SharedStateSettings();
                Configure(settings, prefix);
                return SharedStateStoreFactory.Create(settings, null);
            }
        }

        #endregion
    }
}
