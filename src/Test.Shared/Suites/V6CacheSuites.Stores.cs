#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading.Tasks;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// The response cache against every store it supports, live: Redis, PepperX in Memory mode and in Durable mode
    /// (over REST with the <c>PepperX</c> store, and over RESP with the <c>Redis</c> store), and the in-process memory
    /// store as the baseline. The external stores run in Docker (<see cref="CacheStoreFixture"/>).
    /// </summary>
    public static partial class V6CacheSuites
    {
        #region Private-Members

        private static readonly StoreTarget[] _Targets = new[]
        {
            new StoreTarget("Memory", "memory", false, (rc, scope) => rc.Store = CacheStoreEnum.Memory),
            new StoreTarget("Redis", "redis", true, (rc, scope) => Redis(rc, CacheStoreFixture.Instance.RedisEndpoint, scope)),
            new StoreTarget("PepperXMemory", "pepperx", true, (rc, scope) => PepperX(rc, CacheStoreFixture.Instance.PepperXMemoryUrl, scope)),
            new StoreTarget("PepperXDurable", "pepperx", true, (rc, scope) => PepperX(rc, CacheStoreFixture.Instance.PepperXDurableUrl, scope)),
            new StoreTarget("RedisOnPepperXMemory", "redis", true, (rc, scope) => Redis(rc, CacheStoreFixture.Instance.PepperXMemoryResp, scope)),
            new StoreTarget("RedisOnPepperXDurable", "redis", true, (rc, scope) => Redis(rc, CacheStoreFixture.Instance.PepperXDurableResp, scope))
        };

        #endregion

        #region Stores

        private static TestSuiteDescriptor StoresSuite()
        {
            const string s = "V6Int_CacheStores";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (StoreTarget t in _Targets)
            {
                cases.Add(StoreCase(s, t, "Contract", "store contract: binary values, overwrite, expiry, and prefix purge (glob characters literal, other scopes untouched)", async () =>
                {
                    string scope = Scope();
                    using IResponseCacheStore store = t.Create(scope);
                    using IResponseCacheStore neighbor = t.Create(Scope());

                    Check.True(await store.GetAsync("absent") == null, "absent is a miss");

                    byte[] binary = Enumerable.Range(0, 1024).Select(i => (byte)(i % 256)).ToArray();
                    Check.True(await store.SetAsync("ep|/bin|http://h|#", binary, TimeSpan.FromMinutes(5)), "binary written");
                    Check.True((await store.GetAsync("ep|/bin|http://h|#"))?.SequenceEqual(binary) == true, "binary read back byte for byte");

                    byte[] large = new byte[512 * 1024];
                    new Random(7).NextBytes(large);
                    Check.True(await store.SetAsync("ep|/large|http://h|#", large, TimeSpan.FromMinutes(5)), "512 KiB written");
                    Check.True((await store.GetAsync("ep|/large|http://h|#"))?.SequenceEqual(large) == true, "512 KiB read back");

                    Check.True(await store.SetAsync("ep|/bin|http://h|#", new byte[] { 9 }, TimeSpan.FromMinutes(5)), "overwritten");
                    Check.True((await store.GetAsync("ep|/bin|http://h|#"))?.SequenceEqual(new byte[] { 9 }) == true, "new value read");

                    Check.True(await store.SetAsync("ep|/short|http://h|#", new byte[] { 1 }, TimeSpan.FromSeconds(1)), "short-lived written");
                    Check.True(await store.GetAsync("ep|/short|http://h|#") != null, "present before expiry");
                    bool expired = await V6IntKit.WaitUntilAsync(() => store.GetAsync("ep|/short|http://h|#").GetAwaiter().GetResult() == null, 8000);
                    Check.True(expired, "gone after its time to live");
                    Check.True(await store.GetAsync("ep|/bin|http://h|#") != null, "a longer-lived value is still there");

                    Check.True(await neighbor.SetAsync("ep|/a|http://h|#", new byte[] { 2 }, TimeSpan.FromMinutes(5)), "neighbor written");
                    foreach (string k in new[] { "ep|/a*b?|http://h|~", "ep|/a[1]\\x|http://h|#", "ep|/ab|http://h|#", "other|/a|http://h|#" })
                        Check.True(await store.SetAsync(k, new byte[] { 3 }, TimeSpan.FromMinutes(5)), "written " + k);

                    Check.Equal(1, await store.DeleteByPrefixAsync("ep|/a*"), "a prefix with * matches only the literal *");
                    Check.True(await store.GetAsync("ep|/a*b?|http://h|~") == null, "that key gone");
                    Check.Equal(2, await store.DeleteByPrefixAsync("ep|/a"), "string prefix: /a[1]\\x and /ab");
                    Check.True(await store.GetAsync("other|/a|http://h|#") != null, "other endpoint kept");
                    Check.Equal(3, await store.DeleteByPrefixAsync(""), "empty prefix: the rest of this scope (other, bin, large)");
                    Check.True(await neighbor.GetAsync("ep|/a|http://h|#") != null, "another scope on the same server is untouched");
                    await neighbor.DeleteByPrefixAsync("");
                }));

                cases.Add(StoreCase(s, t, "Gateway", "through the gateway: MISS then HIT, HEAD from the GET entry, POST invalidates, purge, and statistics", async () =>
                {
                    string scope = Scope();
                    using CacheTestOrigin o = new CacheTestOrigin("c1");
                    using ProxyHarness h = RigHarness(o, null, true, st => t.Configure(st.ResponseCache, scope));
                    await h.StartAsync();

                    string p = Path("/item", "cc", "max-age=300");
                    V6Response first = await V6IntKit.GetAsync(h, p);
                    Check.Equal("MISS", first.Header("X-Cache"), "first is a miss");
                    V6Response second = await V6IntKit.GetAsync(h, p);
                    Check.Equal("HIT", second.Header("X-Cache"), "second is a hit");
                    Check.Equal("n=1", second.Body, "the origin's first body");
                    Check.Equal(1, o.Count(p), "origin answered once");
                    V6Response head = await V6IntKit.SendAsync(h, HttpMethod.Head, p, null, null);
                    Check.Equal("HIT", head.Header("X-Cache"), "HEAD from the GET entry");

                    Check.Equal(200, (await V6IntKit.SendAsync(h, HttpMethod.Post, p, null, "{}")).Status, "POST");
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "POST invalidated the URL");
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "cached again");

                    string varied = Path("/lang", "cc", "max-age=300", "vary", "Accept-Language");
                    await V6IntKit.GetAsync(h, varied, "Accept-Language", "en");
                    await V6IntKit.GetAsync(h, varied, "Accept-Language", "fr");
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, varied, "Accept-Language", "en")).Header("X-Cache"), "en variant");
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, varied, "Accept-Language", "fr")).Header("X-Cache"), "fr variant");
                    Check.Equal(2, o.Count(varied), "one origin request per variant");

                    Raw stats = await Mgmt(h, "GET", "/cache", null);
                    Check.Equal(200, stats.Status, "stats");
                    JsonNode node = JsonNode.Parse(stats.Text)!;
                    Check.Equal(t.StoreName, node["store"]!.GetValue<string>(), "store name");
                    Check.True(node["hits"]!.GetValue<long>() >= 4, "hits counted: " + stats.Text);

                    Raw purge = await Mgmt(h, "POST", "/cache/purge", new CachePurgeRequest());
                    Check.Equal(200, purge.Status, "purge: " + purge.Text);
                    Check.True(JsonNode.Parse(purge.Text)!["deletedKeys"]!.GetValue<int>() >= 4, "entries and vary records deleted: " + purge.Text);
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "purged");
                }));

                if (!t.Shared) continue;

                cases.Add(StoreCase(s, t, "Shared", "two Switchboard instances share entries, invalidation, and purges, and entries outlive an instance", async () =>
                {
                    string scope = Scope();
                    using CacheTestOrigin o = new CacheTestOrigin("c1");
                    string p = Path("/shared", "cc", "max-age=300");
                    using (ProxyHarness a = RigHarness(o, null, true, st => t.Configure(st.ResponseCache, scope)))
                    using (ProxyHarness b = RigHarness(o, null, true, st => t.Configure(st.ResponseCache, scope)))
                    {
                        await a.StartAsync();
                        await b.StartAsync();
                        Check.Equal("MISS", (await V6IntKit.GetAsync(a, p)).Header("X-Cache"), "A misses");
                        Check.Equal("HIT", (await V6IntKit.GetAsync(b, p)).Header("X-Cache"), "B hits A's entry");
                        Check.Equal(200, (await V6IntKit.SendAsync(b, HttpMethod.Post, p, null, "{}")).Status, "POST through B");
                        Check.Equal("MISS", (await V6IntKit.GetAsync(a, p)).Header("X-Cache"), "B's POST invalidated A's view");
                        Check.Equal("HIT", (await V6IntKit.GetAsync(b, p)).Header("X-Cache"), "B hits the refill");
                        Check.Equal(200, (await Mgmt(a, "POST", "/cache/purge", new CachePurgeRequest())).Status, "purge on A");
                        Check.Equal("MISS", (await V6IntKit.GetAsync(b, p)).Header("X-Cache"), "A's purge cleared B's view");
                    }

                    using ProxyHarness c = RigHarness(o, null, false, st => t.Configure(st.ResponseCache, scope));
                    await c.StartAsync();
                    Check.Equal("HIT", (await V6IntKit.GetAsync(c, p)).Header("X-Cache"), "a new instance finds the entry");
                    Check.Equal(4, o.Count(p), "origin asked four times in all: " + o.Count(p));
                }));
            }

            cases.Add(DockerCase(s, "PepperXMemoryRestart", "PepperX in Memory mode: a node restart loses every entry; the gateway misses, recreates its container, and caches again", async () =>
            {
                string scope = Scope();
                using CacheTestOrigin o = new CacheTestOrigin("c1");
                using ProxyHarness h = RigHarness(o, null, false, st => PepperX(st.ResponseCache, CacheStoreFixture.Instance.PepperXMemoryUrl, scope));
                await h.StartAsync();
                string p = Path("/volatile", "cc", "max-age=300");
                await V6IntKit.GetAsync(h, p);
                Check.Equal("HIT", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "cached before the restart");
                CacheStoreFixture.Instance.RestartPepperX(memory: true);
                Check.Equal("MISS", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "lost with the restart");
                bool cachedAgain = await V6IntKit.WaitUntilAsync(() => V6IntKit.GetAsync(h, p).GetAwaiter().GetResult().Header("X-Cache") == "HIT", 10000);
                Check.True(cachedAgain, "caching resumed once the container was recreated");
            }));

            cases.Add(DockerCase(s, "PepperXMemoryFull", "PepperX in Memory mode: when the node is full under noeviction, writes are refused (507) and requests are served from the origin; under allkeys-lru older entries are evicted and new ones cached", async () =>
            {
                string scope = Scope();
                using CacheTestOrigin o = new CacheTestOrigin("c1");
                using ProxyHarness h = RigHarness(o, ep => ep.Cache.MaxEntryBytes = 4 * 1024 * 1024, false, st => PepperX(st.ResponseCache, CacheStoreFixture.Instance.PepperXMemoryUrl, scope));
                await h.StartAsync();
                CacheStoreFixture fixture = CacheStoreFixture.Instance;
                try
                {
                    fixture.SetPepperXMemoryLimit(16L * 1024 * 1024, "noeviction");
                    for (int i = 0; i < 8; i++) Check.Equal(200, (await V6IntKit.GetAsync(h, Path("/big" + i, "cc", "max-age=300", "size", "3000000"))).Status, "served " + i);
                    V6Response refused = await V6IntKit.GetAsync(h, Path("/big7", "cc", "max-age=300", "size", "3000000"));
                    Check.Equal(200, refused.Status, "served from the origin");
                    Check.Equal("MISS", refused.Header("X-Cache"), "the full node refused the entry");
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, Path("/big0", "cc", "max-age=300", "size", "3000000"))).Header("X-Cache"), "earlier entries kept");

                    fixture.SetPepperXMemoryLimit(16L * 1024 * 1024, "allkeys-lru");
                    await V6IntKit.GetAsync(h, Path("/big7", "cc", "max-age=300", "size", "3000000"));
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, Path("/big7", "cc", "max-age=300", "size", "3000000"))).Header("X-Cache"), "cached once eviction makes room");
                }
                finally
                {
                    fixture.SetPepperXMemoryLimit(CacheStoreFixture.MemoryNodeMaxBytes, "allkeys-lru");
                }
            }));

            cases.Add(DockerCase(s, "PepperXDurableRestart", "PepperX in Durable mode: entries survive a node restart", async () =>
            {
                string scope = Scope();
                using CacheTestOrigin o = new CacheTestOrigin("c1");
                using ProxyHarness h = RigHarness(o, null, false, st => PepperX(st.ResponseCache, CacheStoreFixture.Instance.PepperXDurableUrl, scope));
                await h.StartAsync();
                string p = Path("/kept", "cc", "max-age=300");
                await V6IntKit.GetAsync(h, p);
                CacheStoreFixture.Instance.RestartPepperX(memory: false);
                Check.Equal("HIT", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "still cached after the restart");
                Check.Equal(1, o.Count(p), "origin asked once");
            }));

            cases.Add(DockerCase(s, "RedisReconnect", "Redis store: while Redis stops answering, requests are served from the origin after the command timeout, and caching resumes when it answers again", async () =>
            {
                string scope = Scope();
                using CacheTestOrigin o = new CacheTestOrigin("c1");
                using ProxyHarness h = RigHarness(o, null, false, st => Redis(st.ResponseCache, CacheStoreFixture.Instance.RedisEndpoint, scope));
                await h.StartAsync();
                string p = Path("/reconnect", "cc", "max-age=300");
                await V6IntKit.GetAsync(h, p);
                Check.Equal("HIT", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "cached");
                CacheStoreFixture.Instance.RestartRedis(stopFirst: () =>
                {
                    V6Response during = V6IntKit.GetAsync(h, p).GetAwaiter().GetResult();
                    Check.Equal(200, during.Status, "served while Redis is not answering");
                    Check.Equal("MISS", during.Header("X-Cache"), "a miss while Redis is not answering");
                });
                bool cachedAgain = await V6IntKit.WaitUntilAsync(() => V6IntKit.GetAsync(h, p).GetAwaiter().GetResult().Header("X-Cache") == "HIT", 20000);
                Check.True(cachedAgain, "caching resumed after Redis came back");
            }));

            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Response Cache stores live: Redis, PepperX Memory and Durable modes (Docker)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static string Scope()
        {
            return "sbtest-" + Guid.NewGuid().ToString("N").Substring(0, 12);
        }

        private static void Redis(ResponseCacheSettings rc, string endpoint, string scope)
        {
            rc.Store = CacheStoreEnum.Redis;
            rc.Redis.Endpoint = endpoint;
            rc.Redis.KeyPrefix = scope + ":";
            rc.Redis.TimeoutMs = 2000;
        }

        private static void PepperX(ResponseCacheSettings rc, string url, string scope)
        {
            rc.Store = CacheStoreEnum.PepperX;
            rc.PepperX.Url = url;
            rc.PepperX.Container = scope;
            rc.PepperX.TimeoutMs = 2000;
        }

        private static TestCaseDescriptor StoreCase(string suiteId, StoreTarget t, string caseId, string name, Func<Task> body)
        {
            string id = t.Id + "_" + caseId;
            string display = t.Id + ": " + name;
            return t.Shared ? DockerCase(suiteId, id, display, body) : new TestCaseDescriptor(suiteId: suiteId, caseId: id, displayName: display, executeAsync: _ => body());
        }

        private static TestCaseDescriptor DockerCase(string suiteId, string caseId, string name, Func<Task> body)
        {
            return new TestCaseDescriptor(suiteId: suiteId, caseId: caseId, displayName: name, executeAsync: _ => body(), tags: null, skipReason: CacheStoreFixture.SkipReason);
        }

        #endregion

        #region Private-Classes

        private sealed class StoreTarget
        {
            public string Id { get; }

            public string StoreName { get; }

            public bool Shared { get; }

            private readonly Action<ResponseCacheSettings, string> _Configure;

            public StoreTarget(string id, string storeName, bool shared, Action<ResponseCacheSettings, string> configure)
            {
                Id = id;
                StoreName = storeName;
                Shared = shared;
                _Configure = configure;
            }

            public void Configure(ResponseCacheSettings rc, string scope)
            {
                _Configure(rc, scope);
            }

            public IResponseCacheStore Create(string scope)
            {
                ResponseCacheSettings rc = new ResponseCacheSettings();
                _Configure(rc, scope);
                return ResponseCacheService.CreateStore(rc, null);
            }
        }

        #endregion
    }
}
