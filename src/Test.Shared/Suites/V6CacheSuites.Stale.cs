#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Serving stale entries: stale-while-revalidate (answer at once, refresh in the background) and stale-if-error
    /// (answer instead of an origin failure), from the origin's directives or the endpoint's policy.
    /// </summary>
    public static partial class V6CacheSuites
    {
        #region Private-Methods

        private static TestSuiteDescriptor StaleUnitSuite()
        {
            const string s = "V6Unit_CacheStale";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Windows", "The origin's directive wins over the policy; must-revalidate, proxy-revalidate and no-cache forbid stale", () =>
                {
                    CachePolicy policy = new CachePolicy { StaleWhileRevalidateSeconds = 30, StaleIfErrorSeconds = 300 };
                    Check.Equal(30.0, HttpCacheRules.StaleWhileRevalidateSeconds(Entry("max-age=10"), policy), "policy SWR");
                    Check.Equal(300.0, HttpCacheRules.StaleIfErrorSeconds(Entry("max-age=10"), policy), "policy SIE");
                    Check.Equal(5.0, HttpCacheRules.StaleWhileRevalidateSeconds(Entry("max-age=10, stale-while-revalidate=5"), policy), "directive SWR");
                    Check.Equal(0.0, HttpCacheRules.StaleIfErrorSeconds(Entry("max-age=10, stale-if-error=0"), policy), "directive 0 turns it off");
                    Check.Equal(86400.0, HttpCacheRules.StaleIfErrorSeconds(Entry("max-age=10, stale-if-error=86400"), new CachePolicy()), "directive without policy");
                    foreach (string forbid in new[] { "must-revalidate", "proxy-revalidate", "no-cache" })
                    {
                        Check.Equal(0.0, HttpCacheRules.StaleWhileRevalidateSeconds(Entry("max-age=10, stale-while-revalidate=60, " + forbid), policy), forbid + " SWR");
                        Check.Equal(0.0, HttpCacheRules.StaleIfErrorSeconds(Entry("max-age=10, stale-if-error=60, " + forbid), policy), forbid + " SIE");
                    }
                    Check.Equal(0.0, HttpCacheRules.StaleIfErrorSeconds(Entry("max-age=10"), new CachePolicy()), "off by default");
                }),
                PolicyTestKit.Case(s, "WithinWindow", "An entry is servable stale only after it expires and before the window ends", () =>
                {
                    DateTime now = DateTime.UtcNow;
                    CachedResponse e = Entry("max-age=10");
                    e.ResponseTimeUtc = now.AddSeconds(-5);
                    Check.False(HttpCacheRules.WithinStaleWindow(e, 30, now), "still fresh");
                    e.ResponseTimeUtc = now.AddSeconds(-20);
                    Check.True(HttpCacheRules.WithinStaleWindow(e, 30, now), "stale, in the window");
                    e.ResponseTimeUtc = now.AddSeconds(-41);
                    Check.False(HttpCacheRules.WithinStaleWindow(e, 30, now), "past the window");
                    Check.False(HttpCacheRules.WithinStaleWindow(null, 30, now), "no entry");
                    e.ResponseTimeUtc = now.AddSeconds(-20);
                    Check.False(HttpCacheRules.WithinStaleWindow(e, 0, now), "no window");
                }),
                PolicyTestKit.Case(s, "PolicyClamp", "The policy's stale windows are clamped to 0..604,800", () =>
                {
                    CachePolicy p = new CachePolicy { StaleWhileRevalidateSeconds = -5, StaleIfErrorSeconds = 10_000_000 };
                    Check.Equal(0, p.StaleWhileRevalidateSeconds, "min");
                    Check.Equal(604800, p.StaleIfErrorSeconds, "max");
                    Check.Equal(0, new CachePolicy().StaleWhileRevalidateSeconds, "SWR default off");
                    Check.Equal(0, new CachePolicy().StaleIfErrorSeconds, "SIE default off");
                }),
                PolicyTestKit.Case(s, "KeptForWindow", "An entry without a validator is kept for its stale-if-error window, and not without one", () =>
                {
                    using ResponseCacheService cache = new ResponseCacheService(new MemoryResponseCacheStore(64L * 1024 * 1024));
                    DateTime now = DateTime.UtcNow;
                    CachedResponse e = Entry("max-age=1, stale-if-error=600");
                    e.ResponseTimeUtc = now;
                    Check.True(cache.StoreAsync("k1", new CachePolicy(), null, e, now).GetAwaiter().GetResult(), "written");
                    Check.True(cache.LookupAsync("k1", null).GetAwaiter().GetResult() != null, "kept");
                    CachedResponse plain = Entry("max-age=0");
                    Check.False(cache.StoreAsync("k2", new CachePolicy(), null, plain, now).GetAwaiter().GetResult(), "nothing to keep");
                }),
                PolicyTestKit.Case(s, "Counter", "Stale answers are counted in StaleServed, and refreshes take one lease per entry", () =>
                {
                    using ResponseCacheService cache = new ResponseCacheService(new MemoryResponseCacheStore(64L * 1024 * 1024));
                    cache.CountResult("e", TelemetryLabels.CacheResult.Stale);
                    Check.Equal(1L, cache.StaleServed, "stale");
                    Check.Equal(0L, cache.Hits, "not a hit");
                    IDisposable? lease = cache.TryBeginRefresh("k");
                    Check.True(lease != null, "first refresh");
                    Check.True(cache.TryBeginRefresh("k") == null, "only one at a time");
                    lease!.Dispose();
                    lease.Dispose();
                    using IDisposable? again = cache.TryBeginRefresh("k");
                    Check.True(again != null, "free again after the lease ends");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Response cache stale serving (unit)", cases: cases);
        }

        private static TestSuiteDescriptor StaleSuite()
        {
            const string s = "V6Int_CacheStale";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "SwrDirective", "stale-while-revalidate: an expired entry is served at once as STALE, then refreshed in the background", null, async (h, o) =>
                {
                    // max-age=2 leaves the refreshed entry fresh long enough to read it under load.
                    string p = Path("/swr", "cc", "max-age=2, stale-while-revalidate=30", "delay", "300");
                    Check.Equal("n=1", (await V6IntKit.GetAsync(h, p)).Body, "first");
                    await Task.Delay(2300);
                    Stopwatch sw = Stopwatch.StartNew();
                    V6Response stale = await V6IntKit.GetAsync(h, p);
                    long ms = sw.ElapsedMilliseconds;
                    Check.Equal(200, stale.Status, "status");
                    Check.Equal("STALE", stale.Header("X-Cache"), "x-cache");
                    Check.Equal("n=1", stale.Body, "stale body");
                    Check.True(ms < 250, "answered without waiting for the 300 ms origin (" + ms + " ms)");
                    Check.True(await V6IntKit.WaitUntilAsync(() => o.Count(p) == 2, 5000), "origin refreshed it once");
                    // The origin answers 300 ms after it counts the request; then the gateway stores the entry.
                    V6Response fresh = null!;
                    Stopwatch wait = Stopwatch.StartNew();
                    do
                    {
                        await Task.Delay(100);
                        fresh = await V6IntKit.GetAsync(h, p);
                    }
                    while (fresh.Body != "n=2" && wait.ElapsedMilliseconds < 3000);
                    Check.Equal("HIT", fresh.Header("X-Cache"), "refreshed entry is a hit");
                    Check.Equal("n=2", fresh.Body, "new body");
                }),
                Rig(s, "SwrPolicy", "The endpoint's StaleWhileRevalidateSeconds applies when the origin sends no directive", ep => ep.Cache.StaleWhileRevalidateSeconds = 30, async (h, o) =>
                {
                    string p = Path("/swrp", "cc", "max-age=1");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(1300);
                    V6Response stale = await V6IntKit.GetAsync(h, p);
                    Check.Equal("STALE", stale.Header("X-Cache"), "x-cache");
                    Check.True(await V6IntKit.WaitUntilAsync(() => o.Count(p) == 2, 5000), "refreshed");
                }),
                Rig(s, "SwrOneRefresh", "Concurrent stale requests are all answered from the entry, and the origin gets one refresh", ep => ep.Cache.StaleWhileRevalidateSeconds = 30, async (h, o) =>
                {
                    string p = Path("/swr1", "cc", "max-age=1", "delay", "800");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(1300);
                    V6Response[] all = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => V6IntKit.GetAsync(h, p)));
                    Check.True(all.All(r => r.Header("X-Cache") == "STALE" && r.Body == "n=1"), "all stale: " + String.Join(",", all.Select(r => r.Header("X-Cache"))));
                    await Task.Delay(1500);
                    Check.Equal(2, o.Count(p), "one refresh");
                }),
                Rig(s, "SwrRevalidates", "A refresh of an entry with a validator is conditional; a 304 makes it fresh again", ep => ep.Cache.StaleWhileRevalidateSeconds = 30, async (h, o) =>
                {
                    // max-age=3: the refreshed entry must stay fresh while the loop below waits for it, even on a busy machine
                    // (with max-age=1 a slow store let it go stale again, and a second, legitimate refresh failed the count).
                    string p = Path("/swr304", "cc", "max-age=3", "etag", "v1");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(3300);
                    Check.Equal("STALE", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "stale");
                    Check.True(await V6IntKit.WaitUntilAsync(() => o.NotModifiedCount(p) == 1, 5000), "origin answered 304");
                    // The origin counts the 304 before the gateway receives it and stores the refreshed entry.
                    V6Response hit = null!;
                    Stopwatch wait = Stopwatch.StartNew();
                    do
                    {
                        await Task.Delay(100);
                        hit = await V6IntKit.GetAsync(h, p);
                    }
                    while (hit.Header("X-Cache") == "STALE" && wait.ElapsedMilliseconds < 3000);
                    Check.Equal("HIT", hit.Header("X-Cache"), "fresh again");
                    Check.Equal(1, o.NotModifiedCount(p), "one refresh");
                    Check.Equal("n=1", hit.Body, "same body");
                }),
                Rig(s, "SwrClientDisconnect", "The refresh completes even when the client that triggered it has gone", ep => ep.Cache.StaleWhileRevalidateSeconds = 30, async (h, o) =>
                {
                    string p = Path("/swrgone", "cc", "max-age=1", "delay", "600");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(1300);
                    using (System.Net.Http.HttpClient own = new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.Zero }))
                    using (System.Net.Http.HttpResponseMessage resp = await own.GetAsync(h.Url(p)))
                    {
                        Check.Equal("STALE", String.Join(",", resp.Headers.TryGetValues("X-Cache", out IEnumerable<string>? v) ? v : Array.Empty<string>()), "stale");
                    }
                    // The client and its connection are gone while the origin is still working on the refresh.
                    Check.True(await V6IntKit.WaitUntilAsync(() => o.Count(p) == 2, 5000), "refreshed");
                    await Task.Delay(1000); // the origin answers 600 ms after it counts the request
                    Check.Equal("n=2", (await V6IntKit.GetAsync(h, p)).Body, "stored");
                }),
                Rig(s, "SwrForbidden", "must-revalidate and a client's no-cache are never answered stale", ep => ep.Cache.StaleWhileRevalidateSeconds = 30, async (h, o) =>
                {
                    string mr = Path("/swrmr", "cc", "max-age=1, must-revalidate");
                    await V6IntKit.GetAsync(h, mr);
                    string nc = Path("/swrnc", "cc", "max-age=1");
                    await V6IntKit.GetAsync(h, nc);
                    await Task.Delay(1300);
                    V6Response a = await V6IntKit.GetAsync(h, mr);
                    Check.Equal("MISS", a.Header("X-Cache"), "must-revalidate");
                    Check.Equal("n=2", a.Body, "origin answered");
                    V6Response b = await V6IntKit.GetAsync(h, nc, "Cache-Control", "no-cache");
                    Check.Equal("n=2", b.Body, "client no-cache went to the origin");
                }),
                Rig(s, "SwrWindowOver", "Past the stale-while-revalidate window the request waits for the origin", null, async (h, o) =>
                {
                    string p = Path("/swrover", "cc", "max-age=1, stale-while-revalidate=1");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(2300);
                    V6Response r = await V6IntKit.GetAsync(h, p);
                    Check.Equal("MISS", r.Header("X-Cache"), "x-cache");
                    Check.Equal("n=2", r.Body, "origin answered");
                }),
                Rig(s, "SieDirective", "stale-if-error: a 503 from the origin is replaced by the stale entry", null, async (h, o) =>
                {
                    string p = Path("/sie", "cc", "max-age=1, stale-if-error=60");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(1300);
                    o.ForceStatus = 503;
                    V6Response r = await V6IntKit.GetAsync(h, p);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal("STALE", r.Header("X-Cache"), "x-cache");
                    Check.Equal("n=1", r.Body, "stale body");
                    o.ForceStatus = null;
                    V6Response back = await V6IntKit.GetAsync(h, p);
                    Check.Equal("MISS", back.Header("X-Cache"), "origin back: fetched again");
                }),
                Rig(s, "SiePolicyOriginDown", "The endpoint's StaleIfErrorSeconds serves the stale entry when the origin cannot be reached", ep => ep.Cache.StaleIfErrorSeconds = 60, async (h, o) =>
                {
                    string p = Path("/siedown", "cc", "max-age=1");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(1300);
                    o.Dispose();
                    V6Response r = await V6IntKit.GetAsync(h, p);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal("STALE", r.Header("X-Cache"), "x-cache");
                    Check.Equal("n=1", r.Body, "stale body");
                    V6Response other = await V6IntKit.GetAsync(h, Path("/never-cached"));
                    Check.Equal(502, other.Status, "nothing cached: still 502");
                }, configure: settings => settings.Origins.Single(x => x.Identifier == "c1").MaxFailures = 0),
                Rig(s, "SieNotForClientErrors", "A 404 (or any status other than 500, 502, 503, 504) is relayed, not replaced", ep => ep.Cache.StaleIfErrorSeconds = 60, async (h, o) =>
                {
                    string p = Path("/sie404", "cc", "max-age=1");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(1300);
                    o.ForceStatus = 404;
                    V6Response r = await V6IntKit.GetAsync(h, p);
                    Check.Equal(404, r.Status, "404 relayed");
                }),
                Rig(s, "SieMustRevalidate", "must-revalidate turns stale-if-error off: the error is relayed", ep => ep.Cache.StaleIfErrorSeconds = 60, async (h, o) =>
                {
                    string p = Path("/siemr", "cc", "max-age=1, must-revalidate");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(1300);
                    o.ForceStatus = 502;
                    V6Response r = await V6IntKit.GetAsync(h, p);
                    Check.Equal(502, r.Status, "error relayed");
                }),
                Rig(s, "SieWindowOver", "Past the stale-if-error window the error is relayed", null, async (h, o) =>
                {
                    string p = Path("/sieover", "cc", "max-age=1, stale-if-error=1");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(2300);
                    o.ForceStatus = 500;
                    V6Response r = await V6IntKit.GetAsync(h, p);
                    Check.Equal(500, r.Status, "error relayed");
                }),
                Rig(s, "StaleCounted", "Stale answers appear as 'stale' in the cache stats", ep => ep.Cache.StaleIfErrorSeconds = 60, async (h, o) =>
                {
                    string p = Path("/siestat", "cc", "max-age=1");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(1300);
                    o.ForceStatus = 503;
                    await V6IntKit.GetAsync(h, p);
                    V6Response stats = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/cache"), System.Net.Http.HttpMethod.Get, null, null, "Authorization", "Bearer " + h.Settings.Management.AdminToken);
                    Check.Contains(stats.Body, "\"stale\": 1", "stale counted: " + stats.Body);
                }, management: true),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Response cache stale serving (integration)", cases: cases);
        }

        private static CachedResponse Entry(string cacheControl)
        {
            NameValueCollection headers = new NameValueCollection(StringComparer.OrdinalIgnoreCase) { { "Cache-Control", cacheControl } };
            Dictionary<string, string?> cc = HttpCacheRules.ParseCacheControl(cacheControl);
            DateTime now = DateTime.UtcNow;
            double freshness = HttpCacheRules.FreshnessSeconds(cc, headers, new CachePolicy(), now);
            return HttpCacheRules.BuildEntry(200, "text/plain", headers, new byte[] { 1 }, "o", now, now, freshness);
        }

        #endregion
    }
}
