#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Concurrent;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Response caching (V6_PLAN item 24): the HTTP caching rules, the stores, and the gateway behavior end to end.
    /// </summary>
    public static partial class V6CacheSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { RulesSuite(), StoreSuite(), StaleUnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite(), EdgeSuite(), ManagementSuite(), StoresSuite(), StaleSuite() };

        #endregion

        #region Private-Members

        private static readonly HttpClient _Http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None }) { Timeout = TimeSpan.FromSeconds(30) };

        #endregion

        #region Unit

        private static TestSuiteDescriptor RulesSuite()
        {
            const string s = "V6Unit_CacheRules";
            DateTime now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "ParseCacheControl", "Cache-Control parsing: lowercase names, quoted values, commas inside quotes, first wins", () =>
                {
                    Dictionary<string, string?> d = HttpCacheRules.ParseCacheControl("Public, MAX-AGE=60, no-cache=\"Set-Cookie, X-A\", max-age=5");
                    Check.True(d.ContainsKey("public"), "public");
                    Check.Equal("60", d["max-age"], "first max-age wins");
                    Check.Equal("Set-Cookie, X-A", d["no-cache"], "quoted value kept whole");
                    Check.Equal(0, HttpCacheRules.ParseCacheControl(null).Count, "null");
                }),
                PolicyTestKit.Case(s, "Freshness", "Freshness: s-maxage over max-age over Expires over the default TTL; no-cache is 0", () =>
                {
                    CachePolicy p = new CachePolicy { DefaultTtlSeconds = 30 };
                    Check.Equal(10.0, Fresh("s-maxage=10, max-age=20", null, null, p, now), "s-maxage");
                    Check.Equal(20.0, Fresh("max-age=20", "Fri, 05 Dec 2026 13:00:00 GMT", null, p, now), "max-age over Expires");
                    Check.Equal(3600.0, Fresh(null, "Sat, 05 Dec 2026 13:00:00 GMT", "Sat, 05 Dec 2026 12:00:00 GMT", p, now), "Expires minus Date");
                    Check.Equal(0.0, Fresh(null, "0", null, p, now), "invalid Expires is expired");
                    Check.Equal(30.0, Fresh(null, null, null, p, now), "default TTL");
                    Check.Equal(0.0, Fresh("no-cache, max-age=60", null, null, p, now), "no-cache");
                }),
                PolicyTestKit.Case(s, "NotStored", "Never stored: no-store, private, Set-Cookie, Vary: *, uncacheable status, too large, Authorization without public", () =>
                {
                    CachePolicy p = new CachePolicy { MaxEntryBytes = 100 };
                    Check.Equal("no_store", Decide(p, 200, "no-store, max-age=60", 10, false).Reason, "no-store");
                    Check.Equal("private", Decide(p, 200, "private, max-age=60", 10, false).Reason, "private");
                    Check.Equal("set_cookie", Decide(p, 200, "max-age=60", 10, false, "Set-Cookie", "a=b").Reason, "set-cookie");
                    Check.Equal("vary_star", Decide(p, 200, "max-age=60", 10, false, "Vary", "*").Reason, "vary *");
                    Check.Equal("status", Decide(p, 500, "max-age=60", 10, false).Reason, "500");
                    Check.Equal("status", Decide(p, 302, "max-age=60", 10, false).Reason, "302");
                    Check.Equal("too_large", Decide(p, 200, "max-age=60", 101, false).Reason, "too large");
                    Check.Equal("authorization", Decide(p, 200, "max-age=60", 10, true).Reason, "authorization");
                    Check.Equal("not_fresh", Decide(p, 200, null, 10, false).Reason, "no freshness, no validator");
                }),
                PolicyTestKit.Case(s, "Stored", "Stored: max-age, Authorization with public or s-maxage, a validator alone (freshness 0), cacheable error statuses", () =>
                {
                    CachePolicy p = new CachePolicy();
                    StoreDecision a = Decide(p, 200, "max-age=60", 10, false);
                    Check.True(a.Storable, "max-age");
                    Check.Equal(60.0, a.FreshnessSeconds, "freshness");
                    Check.True(Decide(p, 200, "public, max-age=60", 10, true).Storable, "authorization + public");
                    Check.True(Decide(p, 200, "s-maxage=60", 10, true).Storable, "authorization + s-maxage");
                    StoreDecision v = Decide(p, 200, null, 10, false, "ETag", "\"v1\"");
                    Check.True(v.Storable, "validator only");
                    Check.Equal(0.0, v.FreshnessSeconds, "revalidate every time");
                    Check.True(Decide(p, 404, "max-age=60", 10, false).Storable, "404");
                    Check.True(Decide(p, 301, "max-age=60", 10, false).Storable, "301");
                }),
                PolicyTestKit.Case(s, "RequestIntent", "Request directives: no-store, no-cache, max-age=0, Pragma: no-cache (only without Cache-Control), only-if-cached", () =>
                {
                    Check.True(HttpCacheRules.ReadRequest(H("Cache-Control", "no-store")).NoStore, "no-store");
                    Check.True(HttpCacheRules.ReadRequest(H("Cache-Control", "no-cache")).NoCache, "no-cache");
                    Check.True(HttpCacheRules.ReadRequest(H("Cache-Control", "max-age=0")).NoCache, "max-age=0");
                    Check.Equal(30L, HttpCacheRules.ReadRequest(H("Cache-Control", "max-age=30")).MaxAgeSeconds, "max-age");
                    Check.True(HttpCacheRules.ReadRequest(H("Pragma", "no-cache")).NoCache, "pragma");
                    Check.False(HttpCacheRules.ReadRequest(H("Pragma", "no-cache", "Cache-Control", "max-age=30")).NoCache, "Cache-Control wins over Pragma");
                    Check.True(HttpCacheRules.ReadRequest(H("Cache-Control", "only-if-cached")).OnlyIfCached, "only-if-cached");
                    Check.False(HttpCacheRules.ReadRequest(null).NoCache, "none");
                }),
                PolicyTestKit.Case(s, "Conditional", "Conditional requests: If-None-Match (weak comparison, lists, *) wins over If-Modified-Since", () =>
                {
                    Check.True(HttpCacheRules.NotModified(H("If-None-Match", "\"a\""), "\"a\"", null), "exact");
                    Check.True(HttpCacheRules.NotModified(H("If-None-Match", "W/\"a\""), "\"a\"", null), "weak");
                    Check.True(HttpCacheRules.NotModified(H("If-None-Match", "\"x\", \"a\""), "W/\"a\"", null), "list");
                    Check.True(HttpCacheRules.NotModified(H("If-None-Match", "*"), "\"a\"", null), "star");
                    Check.False(HttpCacheRules.NotModified(H("If-None-Match", "\"b\""), "\"a\"", null), "different");
                    Check.False(HttpCacheRules.NotModified(H("If-None-Match", "\"b\"", "If-Modified-Since", "Sat, 05 Dec 2026 12:00:00 GMT"), "\"a\"", "Fri, 04 Dec 2026 12:00:00 GMT"), "If-None-Match decides");
                    Check.True(HttpCacheRules.NotModified(H("If-Modified-Since", "Sat, 05 Dec 2026 12:00:00 GMT"), null, "Fri, 04 Dec 2026 12:00:00 GMT"), "not modified since");
                    Check.False(HttpCacheRules.NotModified(H("If-Modified-Since", "Thu, 03 Dec 2026 12:00:00 GMT"), null, "Fri, 04 Dec 2026 12:00:00 GMT"), "modified since");
                }),
                PolicyTestKit.Case(s, "Vary", "Vary names merge the response's and the policy's; the hash tells values (and absence) apart", () =>
                {
                    CachePolicy p = new CachePolicy { VaryHeaders = new List<string> { "X-Tenant" } };
                    List<string> names = HttpCacheRules.VaryNames("Accept-Encoding, accept-language", p);
                    Check.Equal("accept-encoding,accept-language,x-tenant", String.Join(",", names), "names");
                    string a = HttpCacheRules.VaryHash(names, H("Accept-Language", "en"));
                    string b = HttpCacheRules.VaryHash(names, H("Accept-Language", "fr"));
                    string c = HttpCacheRules.VaryHash(names, H("Accept-Language", "en", "X-Tenant", ""));
                    Check.True(a != b, "different values");
                    Check.True(a != c, "absent vs empty");
                    Check.Equal(a, HttpCacheRules.VaryHash(names, H("Accept-Language", "  en ")), "whitespace normalized");
                    Check.Equal("", HttpCacheRules.VaryHash(new List<string>(), null), "no names");
                }),
                PolicyTestKit.Case(s, "KeySeparator", "A '|' in a path is escaped, so an exact-path prefix never matches a longer path", () =>
                {
                    string a = HttpCacheRules.BaseKey("ep", "/a|b", "http", "h");
                    Check.False(a.StartsWith(HttpCacheRules.UrlPrefix("ep", "/a"), StringComparison.Ordinal), "/a does not match /a|b");
                    Check.True(a.StartsWith(HttpCacheRules.UrlPrefix("ep", "/a|b"), StringComparison.Ordinal), "/a|b matches itself");
                    Check.True(a.StartsWith(HttpCacheRules.PathPrefix("ep", "/a|"), StringComparison.Ordinal), "path prefix escaped the same way");
                    Check.False(HttpCacheRules.BaseKey("ep", "/a%7Cb", "http", "h") == a, "an encoded '|' stays distinct");
                }),
                PolicyTestKit.Case(s, "Age", "Age: the larger of the apparent age and the origin's Age plus the round trip", () =>
                {
                    NameValueCollection h = H("Date", "Sat, 05 Dec 2026 11:59:50 GMT", "Age", "3");
                    Check.Equal(10.0, HttpCacheRules.InitialAgeSeconds(h, now.AddSeconds(-1), now), "apparent age");
                    Check.Equal(32.0, HttpCacheRules.InitialAgeSeconds(H("Age", "30"), now.AddSeconds(-2), now), "Age plus delay");
                }),
                PolicyTestKit.Case(s, "EntryRoundTrip", "A stored entry round-trips with status, headers (repeated ones kept), body, and times; garbage is rejected", () =>
                {
                    NameValueCollection h = H("ETag", "\"v1\"", "X-Multi", "a", "X-Multi", "b", "Age", "5");
                    CachedResponse e = HttpCacheRules.BuildEntry(203, "application/json", h, Encoding.UTF8.GetBytes("{\"a\":1}"), "o1", now.AddSeconds(-1), now, 60);
                    CachedResponse? back = CachedResponse.Deserialize(e.Serialize());
                    Check.True(back != null, "parsed");
                    Check.Equal(203, back!.StatusCode, "status");
                    Check.Equal("application/json", back.ContentType, "type");
                    Check.Equal("a, b", back.Header("X-Multi"), "repeated header");
                    Check.Equal(null, back.Header("Age"), "Age not stored");
                    Check.Equal("{\"a\":1}", Encoding.UTF8.GetString(back.Body), "body");
                    Check.Equal("o1", back.OriginIdentifier, "origin");
                    Check.True(back.IsFresh(now.AddSeconds(30)) && !back.IsFresh(now.AddSeconds(61)), "freshness window");
                    Check.True(CachedResponse.Deserialize(Encoding.ASCII.GetBytes("not an entry")) == null, "garbage");
                }),
                PolicyTestKit.Case(s, "Revalidated", "A 304 refreshes the stored headers and freshness but keeps the body and its Content-Type", () =>
                {
                    CachePolicy p = new CachePolicy();
                    CachedResponse e = HttpCacheRules.BuildEntry(200, "text/plain", H("ETag", "\"v1\"", "Cache-Control", "max-age=1", "X-Old", "1"), Encoding.UTF8.GetBytes("body"), "o1", now.AddSeconds(-100), now.AddSeconds(-100), 1);
                    CachedResponse r = HttpCacheRules.Revalidated(e, H("Cache-Control", "max-age=120", "Content-Type", "text/html", "X-New", "2"), p, now.AddSeconds(-1), now);
                    Check.Equal(120.0, r.FreshnessSeconds, "new freshness");
                    Check.True(r.IsFresh(now.AddSeconds(60)), "fresh again");
                    Check.Equal("text/plain", r.ContentType, "content type kept");
                    Check.Equal("1", r.Header("X-Old"), "old header kept");
                    Check.Equal("2", r.Header("X-New"), "new header added");
                    Check.Equal("body", Encoding.UTF8.GetString(r.Body), "body kept");
                }),
                PolicyTestKit.Case(s, "PolicyLimits", "Cache policy values are clamped and validated (vary header names, at most 16)", () =>
                {
                    CachePolicy p = new CachePolicy { MaxEntryBytes = 0, DefaultTtlSeconds = -5, StaleRetentionSeconds = 99999999, VaryHeaders = null! };
                    Check.Equal(1, p.MaxEntryBytes, "min entry");
                    Check.Equal(0, p.DefaultTtlSeconds, "min ttl");
                    Check.Equal(604800, p.StaleRetentionSeconds, "max retention");
                    Check.Equal(0, p.VaryHeaders.Count, "null vary list");
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "e" };
                    ep.Cache = new CachePolicy { VaryHeaders = new List<string> { "bad header" } };
                    Check.Contains(String.Join(";", PolicyValidator.ValidateEndpoint(ep)), "Cache vary header 'bad header'", "invalid name");
                    ep.Cache = new CachePolicy { VaryHeaders = Enumerable.Range(0, 17).Select(i => "X-" + i).ToList() };
                    Check.Contains(String.Join(";", PolicyValidator.ValidateEndpoint(ep)), "Cache.VaryHeaders", "too many");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Response Cache Rules (unit)", cases: cases);
        }

        private static TestSuiteDescriptor StoreSuite()
        {
            const string s = "V6Unit_CacheStore";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.AsyncCase(s, "MemoryExpiry", "Memory store: values expire after their time to live", async () =>
                {
                    DateTime t = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
                    using MemoryResponseCacheStore store = new MemoryResponseCacheStore(1024 * 1024, () => t);
                    await store.SetAsync("a", new byte[] { 1 }, TimeSpan.FromSeconds(10));
                    Check.True(await store.GetAsync("a") != null, "present");
                    t = t.AddSeconds(11);
                    Check.True(await store.GetAsync("a") == null, "expired");
                    Check.Equal(0L, store.EntryCount, "dropped on read");
                }),
                PolicyTestKit.AsyncCase(s, "MemoryLru", "Memory store: past its size cap the least recently used values go first", async () =>
                {
                    using MemoryResponseCacheStore store = new MemoryResponseCacheStore(3 * (1000 + 2 + 64));
                    await store.SetAsync("a", new byte[1000], TimeSpan.FromMinutes(1));
                    await store.SetAsync("b", new byte[1000], TimeSpan.FromMinutes(1));
                    await store.SetAsync("c", new byte[1000], TimeSpan.FromMinutes(1));
                    await store.GetAsync("a");
                    await store.SetAsync("d", new byte[1000], TimeSpan.FromMinutes(1));
                    Check.True(await store.GetAsync("b") == null, "b evicted (least recently used)");
                    Check.True(await store.GetAsync("a") != null && await store.GetAsync("c") != null && await store.GetAsync("d") != null, "others kept");
                    Check.False(await store.SetAsync("huge", new byte[10000], TimeSpan.FromMinutes(1)), "larger than the cap is refused");
                }),
                PolicyTestKit.AsyncCase(s, "MemoryPrefix", "Memory store: deleting by prefix removes exactly the matching keys", async () =>
                {
                    using MemoryResponseCacheStore store = new MemoryResponseCacheStore(1024 * 1024);
                    foreach (string k in new[] { "ep|/a|x", "ep|/a/b|x", "ep|/ab|x", "other|/a|x" }) await store.SetAsync(k, new byte[] { 1 }, TimeSpan.FromMinutes(1));
                    Check.Equal(3, await store.DeleteByPrefixAsync("ep|/a"), "a string prefix: /a, /a/b, and /ab");
                    Check.True(await store.GetAsync("other|/a|x") != null, "other endpoint kept");
                    Check.Equal(1, await store.DeleteByPrefixAsync(""), "empty prefix deletes the rest");
                }),
                PolicyTestKit.AsyncCase(s, "MemoryConcurrent", "Memory store under 16 concurrent writers, readers, and purgers: every read is the value written for its key, and the byte count stays within the cap and returns to 0", async () =>
                {
                    MemoryResponseCacheStore store = new MemoryResponseCacheStore(64 * 1024);
                    int wrong = 0;
                    long maxSeen = 0;
                    Task[] workers = Enumerable.Range(0, 16).Select(w => Task.Run(async () =>
                    {
                        Random rnd = new Random(w);
                        for (int i = 0; i < 3000; i++)
                        {
                            string key = "ep|/k" + rnd.Next(200) + "|http://h|#";
                            int op = rnd.Next(10);
                            if (op < 5)
                            {
                                byte[] value = Encoding.UTF8.GetBytes(key + new string('x', rnd.Next(2000)));
                                await store.SetAsync(key, value, TimeSpan.FromMinutes(5));
                            }
                            else if (op < 9)
                            {
                                byte[]? got = await store.GetAsync(key);
                                if (got != null && !Encoding.UTF8.GetString(got).StartsWith(key + "x", StringComparison.Ordinal)
                                    && Encoding.UTF8.GetString(got) != key) Interlocked.Increment(ref wrong);
                            }
                            else
                            {
                                await store.DeleteByPrefixAsync("ep|/k" + rnd.Next(20));
                            }
                            long bytes = store.ByteCount ?? 0;
                            long seen;
                            while (bytes > (seen = Interlocked.Read(ref maxSeen)) && Interlocked.CompareExchange(ref maxSeen, bytes, seen) != seen) { }
                        }
                    })).ToArray();
                    await Task.WhenAll(workers);
                    Check.Equal(0, wrong, "reads returned another key's value");
                    Check.True(maxSeen <= store.MaxBytes, "byte count stayed within the cap (" + maxSeen + ")");
                    await store.DeleteByPrefixAsync("");
                    Check.Equal(0L, store.EntryCount, "empty");
                    Check.Equal(0L, store.ByteCount, "byte count back to 0");
                }),
                PolicyTestKit.AsyncCase(s, "FillCoalescing", "Fill coalescing: one leader, 31 concurrent waiters all released when it finishes, and the next caller leads again", async () =>
                {
                    using ResponseCacheService svc = new ResponseCacheService(new MemoryResponseCacheStore(1024 * 1024));
                    ResponseCacheService.FillTicket leader = await svc.JoinFillAsync("k", 30000);
                    Check.True(leader.IsLeader, "first caller leads");
                    Task<ResponseCacheService.FillTicket>[] waiters = Enumerable.Range(0, 31).Select(_ => Task.Run(() => svc.JoinFillAsync("k", 30000))).ToArray();
                    await Task.Delay(200);
                    Check.False(waiters.Any(t => t.IsCompleted), "waiters wait for the leader");
                    Stopwatch sw = Stopwatch.StartNew();
                    leader.Dispose();
                    ResponseCacheService.FillTicket[] released = await Task.WhenAll(waiters).WaitAsync(TimeSpan.FromSeconds(5));
                    Check.True(sw.ElapsedMilliseconds < 2000, "released promptly");
                    Check.False(released.Any(t => t.IsLeader), "no waiter leads");
                    foreach (ResponseCacheService.FillTicket t in released) t.Dispose();
                    using ResponseCacheService.FillTicket next = await svc.JoinFillAsync("k", 30000);
                    Check.True(next.IsLeader, "the next caller leads (no fill left behind)");
                }),
                PolicyTestKit.AsyncCase(s, "PepperXProtocol", "PepperX store: TTL header on writes, key in the query, container created once, prefix purge by enumeration", async () =>
                {
                    FakePepperX fake = new FakePepperX();
                    using PepperXResponseCacheStore store = new PepperXResponseCacheStore(new PepperXCacheSettings { Url = "http://pepperx.test:8100/", Container = "sb" }, null, fake);
                    Check.True(await store.SetAsync("ep|/a b?x=1|http://h|#", new byte[] { 7 }, TimeSpan.FromSeconds(9.2)), "written");
                    Check.Equal("10", fake.LastTtl, "TTL rounded up to whole seconds");
                    Check.True(await store.SetAsync("ep|/c|http://h|#", new byte[] { 8 }, TimeSpan.FromSeconds(1)), "written again");
                    Check.Equal("1", fake.LastTtl, "one second");
                    Check.Equal(1, fake.ContainerCreates, "container created once");
                    byte[]? read = await store.GetAsync("ep|/a b?x=1|http://h|#");
                    Check.True(read != null && read[0] == 7, "read back by key");
                    Check.True(await store.GetAsync("missing") == null, "404 is a miss");
                    Check.Equal(2, await store.DeleteByPrefixAsync("ep|"), "purged by prefix");
                    Check.True(await store.GetAsync("ep|/c|http://h|#") == null, "gone");
                    fake.Fail = true;
                    Check.True(await store.GetAsync("ep|/c|http://h|#") == null, "a failing node is a miss");
                    Check.False(await store.SetAsync("k", new byte[] { 1 }, TimeSpan.FromSeconds(5)), "a failing node skips the write");
                }),
                PolicyTestKit.Case(s, "RedisSettings", "Redis store settings: defaults, trimming, and clamps", () =>
                {
                    RedisCacheSettings r = new RedisCacheSettings();
                    Check.Equal("localhost:6379", r.Endpoint, "endpoint default");
                    Check.True(r.Password == null, "no password by default");
                    Check.Equal(0, r.Database, "database default");
                    Check.Equal("switchboard-cache:", r.KeyPrefix, "prefix default");
                    Check.Equal(2000, r.TimeoutMs, "timeout default");
                    r.Endpoint = "  ";
                    r.KeyPrefix = "";
                    Check.Equal("localhost:6379", r.Endpoint, "blank endpoint restores the default");
                    Check.Equal("switchboard-cache:", r.KeyPrefix, "blank prefix restores the default");
                    r.Endpoint = " redis:6380,ssl=true ";
                    Check.Equal("redis:6380,ssl=true", r.Endpoint, "trimmed");
                    r.Database = -1;
                    Check.Equal(0, r.Database, "database min");
                    r.Database = 999;
                    Check.Equal(255, r.Database, "database max");
                    r.TimeoutMs = 1;
                    Check.Equal(100, r.TimeoutMs, "timeout min");
                    r.TimeoutMs = 999999;
                    Check.Equal(60000, r.TimeoutMs, "timeout max");
                    ResponseCacheSettings rc = new ResponseCacheSettings { Redis = null! };
                    Check.True(rc.Redis != null, "never null");
                    ResponseCacheSettings parsed = JsonSerializer.Deserialize<ResponseCacheSettings>("{\"Store\":\"Redis\",\"Redis\":{\"Endpoint\":\"cache:6379\",\"KeyPrefix\":\"sb:\"}}")!;
                    Check.Equal(CacheStoreEnum.Redis, parsed.Store, "store parsed by name");
                    Check.Equal("cache:6379", parsed.Redis.Endpoint, "endpoint parsed");
                    Check.Equal("sb:", parsed.Redis.KeyPrefix, "prefix parsed");
                }),
                PolicyTestKit.Case(s, "RedisFactory", "The settings pick the store: Redis builds a redis store without connecting; an endpoint that names no server is refused", () =>
                {
                    ResponseCacheSettings rc = new ResponseCacheSettings { Store = CacheStoreEnum.Redis };
                    rc.Redis.Endpoint = "127.0.0.1:1,password=never-logged";
                    using IResponseCacheStore store = ResponseCacheService.CreateStore(rc, null);
                    Check.True(store is RedisResponseCacheStore, "redis store");
                    Check.Equal("redis", store.Name, "name");
                    Check.True(store.EntryCount == null && store.ByteCount == null, "no counts");
                    rc.Store = CacheStoreEnum.PepperX;
                    using IResponseCacheStore px = ResponseCacheService.CreateStore(rc, null);
                    Check.Equal("pepperx", px.Name, "pepperx store");
                    rc.Store = CacheStoreEnum.Memory;
                    using IResponseCacheStore mem = ResponseCacheService.CreateStore(rc, null);
                    Check.Equal("memory", mem.Name, "memory store");
                    Check.Throws<ArgumentException>(() => new RedisResponseCacheStore(new RedisCacheSettings { Endpoint = "ssl=true" }), "no server named");
                }),
                PolicyTestKit.Case(s, "RedisGlob", "Redis store: a purge prefix is escaped for SCAN MATCH, so glob characters in a URL match only themselves", () =>
                {
                    Check.Equal("ep|/a", RedisResponseCacheStore.GlobEscape("ep|/a"), "plain text unchanged");
                    Check.Equal("ep|/a\\*b\\?c\\[1\\]\\\\d", RedisResponseCacheStore.GlobEscape("ep|/a*b?c[1]\\d"), "* ? [ ] and backslash escaped");
                    Check.Equal("", RedisResponseCacheStore.GlobEscape(""), "empty");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Response Cache Stores (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            const string s = "V6Int_Cache";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "HitAfterMiss", "A cacheable response is stored on a miss and served from the cache with Age on the next request", null, async (h, o) =>
                {
                    string p = Path("/hit", "cc", "max-age=60");
                    V6Response first = await V6IntKit.GetAsync(h, p);
                    V6Response second = await V6IntKit.GetAsync(h, p);
                    Check.Equal("MISS", first.Header("X-Cache"), "first");
                    Check.Equal("HIT", second.Header("X-Cache"), "second");
                    Check.Equal("n=1", second.Body, "same body");
                    Check.Equal(1, o.Count(p), "origin asked once");
                    Check.True(second.Header("Age") != null, "Age on a hit");
                    Check.Equal("c1", second.Header("x-sb-origin-id"), "origin id kept");
                }),
                Rig(s, "NotStored", "no-store, private, and Set-Cookie responses go to the origin every time", null, async (h, o) =>
                {
                    foreach (string p in new[] { Path("/ns", "cc", "no-store"), Path("/pr", "cc", "private, max-age=60"), Path("/ck", "cc", "max-age=60", "cookie", "1") })
                    {
                        await V6IntKit.GetAsync(h, p);
                        V6Response r = await V6IntKit.GetAsync(h, p);
                        Check.Equal("MISS", r.Header("X-Cache"), p);
                        Check.Equal(2, o.Count(p), p + " origin asked twice");
                    }
                }),
                Rig(s, "DisabledNoHeader", "An endpoint without caching adds no X-Cache header and stores nothing", ep => ep.Cache.Enabled = false, async (h, o) =>
                {
                    string p = Path("/off", "cc", "max-age=60");
                    await V6IntKit.GetAsync(h, p);
                    V6Response r = await V6IntKit.GetAsync(h, p);
                    V6IntKit.NoHeader(r, "X-Cache", "no header");
                    Check.Equal(2, o.Count(p), "origin asked twice");
                }),
                Rig(s, "DefaultTtl", "A response with no freshness information is cached for the endpoint's DefaultTtlSeconds", ep => ep.Cache.DefaultTtlSeconds = 60, async (h, o) =>
                {
                    string p = "/ttl";
                    await V6IntKit.GetAsync(h, p);
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "hit");
                }),
                Rig(s, "Vary", "The origin's Vary selects separate entries for different request header values", null, async (h, o) =>
                {
                    string p = Path("/vary", "cc", "max-age=60", "vary", "Accept-Language");
                    V6Response en1 = await V6IntKit.GetAsync(h, p, "Accept-Language", "en");
                    V6Response fr1 = await V6IntKit.GetAsync(h, p, "Accept-Language", "fr");
                    V6Response en2 = await V6IntKit.GetAsync(h, p, "Accept-Language", "en");
                    V6Response fr2 = await V6IntKit.GetAsync(h, p, "Accept-Language", "fr");
                    Check.Equal("MISS", fr1.Header("X-Cache"), "fr is a separate entry");
                    Check.Equal("HIT", en2.Header("X-Cache"), "en hit");
                    Check.Equal("HIT", fr2.Header("X-Cache"), "fr hit");
                    Check.Equal(en1.Body, en2.Body, "en body");
                    Check.Equal(fr1.Body, fr2.Body, "fr body");
                    Check.Contains(fr2.Body, "lang=fr", "fr content");
                }),
                Rig(s, "Revalidation", "A stale entry with an ETag is revalidated: the origin answers 304 and the client gets the stored body", null, async (h, o) =>
                {
                    string p = Path("/reval", "cc", "max-age=1", "etag", "v1");
                    V6Response first = await V6IntKit.GetAsync(h, p);
                    await Task.Delay(2100);
                    V6Response second = await V6IntKit.GetAsync(h, p);
                    Check.Equal("REVALIDATED", second.Header("X-Cache"), "revalidated");
                    Check.Equal(200, second.Status, "full response to the client");
                    Check.Equal(first.Body, second.Body, "stored body");
                    Check.Equal("\"v1\"", o.LastIfNoneMatch(p), "gateway sent the stored ETag");
                    Check.Equal(1, o.NotModifiedCount(p), "origin answered 304");
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "fresh again after revalidation");
                }),
                Rig(s, "ClientConditional", "The client's If-None-Match is answered by the gateway: 304 on a hit, and on a miss the origin still returns a full, stored response", null, async (h, o) =>
                {
                    string p = Path("/cond", "cc", "max-age=60", "etag", "v1");
                    V6Response miss = await V6IntKit.GetAsync(h, p, "If-None-Match", "\"v1\"");
                    Check.Equal(304, miss.Status, "304 to the client on the miss");
                    Check.Equal("(none)", o.LastIfNoneMatch(p), "the client's condition was not sent to the origin");
                    V6Response hit = await V6IntKit.GetAsync(h, p, "If-None-Match", "W/\"v1\"");
                    Check.Equal(304, hit.Status, "304 on the hit (weak comparison)");
                    Check.Equal("HIT", hit.Header("X-Cache"), "hit");
                    V6Response full = await V6IntKit.GetAsync(h, p, "If-None-Match", "\"other\"");
                    Check.Equal(200, full.Status, "a different tag gets the body");
                    Check.Equal("n=1", full.Body, "stored body");
                    Check.Equal(1, o.Count(p), "origin asked once");
                }),
                Rig(s, "RequestNoCache", "Request no-cache goes to the origin (revalidating with the ETag); no-store bypasses the cache", null, async (h, o) =>
                {
                    string p = Path("/rnc", "cc", "max-age=60", "etag", "v1");
                    await V6IntKit.GetAsync(h, p);
                    V6Response nc = await V6IntKit.GetAsync(h, p, "Cache-Control", "no-cache");
                    Check.Equal("REVALIDATED", nc.Header("X-Cache"), "no-cache revalidates");
                    Check.Equal(2, o.Count(p), "origin consulted");
                    V6Response ns = await V6IntKit.GetAsync(h, p, "Cache-Control", "no-store");
                    Check.Equal("BYPASS", ns.Header("X-Cache"), "no-store bypasses");
                    Check.Equal(3, o.Count(p), "origin asked");
                }),
                Rig(s, "OnlyIfCached", "only-if-cached: 504 without asking the origin when nothing is cached, a hit when it is", null, async (h, o) =>
                {
                    string p = Path("/oic", "cc", "max-age=60");
                    V6Response r = await V6IntKit.GetAsync(h, p, "Cache-Control", "only-if-cached");
                    Check.Equal(504, r.Status, "504");
                    Check.Equal(0, o.Count(p), "origin not asked");
                    await V6IntKit.GetAsync(h, p);
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, p, "Cache-Control", "only-if-cached")).Header("X-Cache"), "hit");
                }),
                Rig(s, "Authorization", "Requests with Authorization bypass the cache unless CacheAuthenticated, and even then need public or s-maxage", null, async (h, o) =>
                {
                    string p = Path("/auth", "cc", "max-age=60");
                    V6Response r = await V6IntKit.GetAsync(h, p, "Authorization", "Bearer x");
                    Check.Equal("BYPASS", r.Header("X-Cache"), "bypass by default");
                }),
                Rig(s, "AuthorizationOptIn", "With CacheAuthenticated, an Authorization request's public response is stored; one without public is not", ep => ep.Cache.CacheAuthenticated = true, async (h, o) =>
                {
                    string pub = Path("/authpub", "cc", "public, max-age=60");
                    await V6IntKit.GetAsync(h, pub, "Authorization", "Bearer x");
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, pub, "Authorization", "Bearer y")).Header("X-Cache"), "public stored");
                    string plain = Path("/authplain", "cc", "max-age=60");
                    await V6IntKit.GetAsync(h, plain, "Authorization", "Bearer x");
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, plain, "Authorization", "Bearer x")).Header("X-Cache"), "not public, not stored");
                }),
                Rig(s, "UnsafeInvalidates", "A successful POST to a URL deletes its cached response", null, async (h, o) =>
                {
                    string p = Path("/inv", "cc", "max-age=60");
                    await V6IntKit.GetAsync(h, p);
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "cached");
                    V6Response post = await V6IntKit.SendAsync(h, HttpMethod.Post, p, null, "{}");
                    Check.Equal(200, post.Status, "post");
                    V6IntKit.NoHeader(post, "X-Cache", "no cache header on POST");
                    V6Response after = await V6IntKit.GetAsync(h, p);
                    Check.Equal("MISS", after.Header("X-Cache"), "invalidated");
                }),
                Rig(s, "Coalescing", "Concurrent misses for one URL send a single request to the origin; the rest are served from the cache", null, async (h, o) =>
                {
                    string p = Path("/coal", "cc", "max-age=60", "delay", "600");
                    Task<V6Response>[] tasks = Enumerable.Range(0, 6).Select(_ => V6IntKit.GetAsync(h, p)).ToArray();
                    V6Response[] all = await Task.WhenAll(tasks);
                    Check.Equal(1, o.Count(p), "origin asked once");
                    Check.True(all.All(r => r.Status == 200 && r.Body == "n=1"), "all got the one response");
                    Check.Equal(1, all.Count(r => r.Header("X-Cache") == "MISS"), "one miss");
                    Check.Equal(5, all.Count(r => r.Header("X-Cache") == "HIT"), "five hits");
                }),
                Rig(s, "Compression", "The identity body is stored; a hit is compressed for a client that accepts gzip and not for one that does not", ep =>
                {
                    ep.Compression = new CompressionPolicy { Enabled = true, Encodings = new List<CompressionEncodingEnum> { CompressionEncodingEnum.Gzip }, MinSizeBytes = 0 };
                }, async (h, o) =>
                {
                    string p = Path("/gz", "cc", "max-age=60", "size", "4000");
                    Raw first = await Get(h, p, "Accept-Encoding", "gzip");
                    Check.Equal("gzip", first.Headers.GetValueOrDefault("Content-Encoding"), "miss compressed");
                    Raw gz = await Get(h, p, "Accept-Encoding", "gzip");
                    Check.Equal("HIT", gz.Headers.GetValueOrDefault("X-Cache"), "hit");
                    Check.Equal("gzip", gz.Headers.GetValueOrDefault("Content-Encoding"), "hit compressed");
                    Check.Equal(4000, Gunzip(gz.Body).Length, "decompresses to the body");
                    Raw plain = await Get(h, p);
                    Check.Equal("HIT", plain.Headers.GetValueOrDefault("X-Cache"), "same entry");
                    Check.False(plain.Headers.ContainsKey("Content-Encoding"), "identity for a client without Accept-Encoding");
                    Check.Equal(4000, plain.Body.Length, "identity body");
                    Check.Contains(plain.Headers.GetValueOrDefault("Vary") ?? "", "Accept-Encoding", "Vary: Accept-Encoding");
                }),
                Rig(s, "Head", "HEAD is answered from a GET's entry, without a body", null, async (h, o) =>
                {
                    string p = Path("/head", "cc", "max-age=60");
                    await V6IntKit.GetAsync(h, p);
                    V6Response head = await V6IntKit.SendAsync(h, HttpMethod.Head, p, null, null);
                    Check.Equal(200, head.Status, "status");
                    Check.Equal("HIT", head.Header("X-Cache"), "hit");
                    Check.Equal("", head.Body, "no body");
                    Check.Equal(1, o.Count(p), "origin asked once");
                }),
                Rig(s, "Limits", "Bodies over MaxEntryBytes and streamed (chunked) responses are relayed but not stored", ep => ep.Cache.MaxEntryBytes = 100, async (h, o) =>
                {
                    string big = Path("/big", "cc", "max-age=60", "size", "500");
                    await V6IntKit.GetAsync(h, big);
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, big)).Header("X-Cache"), "too large");
                    string chunked = Path("/chunk", "cc", "max-age=60", "chunked", "1");
                    V6Response c1 = await V6IntKit.GetAsync(h, chunked);
                    Check.Equal("n=1", c1.Body, "relayed");
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, chunked)).Header("X-Cache"), "streamed not stored");
                }),
                Rig(s, "ErrorStatus", "A cacheable 404 is stored; a 500 is not", null, async (h, o) =>
                {
                    string nf = Path("/nf", "cc", "max-age=60", "status", "404");
                    await V6IntKit.GetAsync(h, nf);
                    V6Response r = await V6IntKit.GetAsync(h, nf);
                    Check.Equal(404, r.Status, "404");
                    Check.Equal("HIT", r.Header("X-Cache"), "404 cached");
                    string err = Path("/err", "cc", "max-age=60", "status", "500");
                    await V6IntKit.GetAsync(h, err);
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, err)).Header("X-Cache"), "500 not cached");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Response Cache (integration)", cases: cases);
        }

        private static TestSuiteDescriptor EdgeSuite()
        {
            const string s = "V6Int_CacheEdges";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "RevalidationNewContent", "A stale entry the origin answers with 200 and new content is replaced: the client gets the new body, then hits on it", null, async (h, o) =>
                {
                    string p = Path("/new", "cc", "max-age=1", "etag", "count");
                    V6Response first = await V6IntKit.GetAsync(h, p);
                    Check.Equal("n=1", first.Body, "first body");
                    await Task.Delay(2100);
                    V6Response second = await V6IntKit.GetAsync(h, p);
                    Check.Equal("\"v1\"", o.LastIfNoneMatch(p), "gateway revalidated with the stored ETag");
                    Check.Equal(0, o.NotModifiedCount(p), "origin sent new content");
                    Check.Equal(200, second.Status, "status");
                    Check.Equal("MISS", second.Header("X-Cache"), "a replacement counts as a miss");
                    Check.Equal("n=2", second.Body, "new body, not the stale one");
                    V6Response third = await V6IntKit.GetAsync(h, p);
                    Check.Equal("HIT", third.Header("X-Cache"), "the new entry is served");
                    Check.Equal("n=2", third.Body, "new body cached");
                    Check.Equal("\"v2\"", third.Header("ETag"), "new ETag cached");
                }),
                Rig(s, "RevalidationOriginError", "An origin error during revalidation goes to the client and leaves the stored entry, which revalidates once the origin recovers", null, async (h, o) =>
                {
                    string p = Path("/err", "cc", "max-age=1", "etag", "v1");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(2100);
                    o.ForceStatus = 500;
                    V6Response failed = await V6IntKit.GetAsync(h, p);
                    Check.Equal(500, failed.Status, "error relayed (no stale-if-error)");
                    Check.Equal("forced", failed.Body, "the origin's error body");
                    o.ForceStatus = null;
                    V6Response recovered = await V6IntKit.GetAsync(h, p);
                    Check.Equal("REVALIDATED", recovered.Header("X-Cache"), "the stored entry survived the error");
                    Check.Equal("n=1", recovered.Body, "stored body");
                }),
                Rig(s, "CoalescedLeaderFails", "When the request the others wait for fails, the waiters are released at once and nothing bad is cached", null, async (h, o) =>
                {
                    string p = Path("/cf", "cc", "max-age=60", "delay", "500");
                    o.ForceStatus = 500;
                    Stopwatch sw = Stopwatch.StartNew();
                    V6Response[] all = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => V6IntKit.GetAsync(h, p)));
                    Check.True(sw.ElapsedMilliseconds < 5000, "no waiter hung (" + sw.ElapsedMilliseconds + " ms)");
                    Check.True(all.All(r => r.Status == 500), "every caller got the origin's error");
                    Check.True(all.All(r => r.Header("X-Cache") != "HIT"), "the error was not served from the cache");
                    o.ForceStatus = null;
                    V6Response rec = await V6IntKit.GetAsync(h, p);
                    Check.Equal("MISS", rec.Header("X-Cache"), "recovered: miss (status " + rec.Status + ", body " + rec.Body + ")");
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, p)).Header("X-Cache"), "then hit");
                }, configure: settings => settings.Origins.Single(x => x.Identifier == "c1").MaxFailures = 0),
                Rig(s, "OriginDown", "With the origin unreachable, concurrent cacheable requests each get 502 promptly, and a cached entry is still served", null, async (h, o) =>
                {
                    string cached = Path("/up", "cc", "max-age=60");
                    await V6IntKit.GetAsync(h, cached);
                    o.Dispose();
                    Stopwatch sw = Stopwatch.StartNew();
                    V6Response[] all = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => V6IntKit.GetAsync(h, Path("/down", "cc", "max-age=60"))));
                    Check.True(sw.ElapsedMilliseconds < 10000, "no waiter hung (" + sw.ElapsedMilliseconds + " ms)");
                    Check.True(all.All(r => r.Status == 502), "502 for each: " + String.Join(",", all.Select(r => r.Status)));
                    V6Response hit = await V6IntKit.GetAsync(h, cached);
                    Check.Equal(200, hit.Status, "cached entry served while the origin is down");
                    Check.Equal("HIT", hit.Header("X-Cache"), "hit");
                }),
                Rig(s, "PepperXUnreachable", "With PepperX unreachable, requests are served from the origin, a POST still succeeds, and a purge reports 503 instead of success", null, async (h, o) =>
                {
                    string p = Path("/px", "cc", "max-age=60");
                    Stopwatch sw = Stopwatch.StartNew();
                    V6Response a = await V6IntKit.GetAsync(h, p);
                    V6Response b = await V6IntKit.GetAsync(h, p);
                    Check.True(sw.ElapsedMilliseconds < 5000, "not held up by the store (" + sw.ElapsedMilliseconds + " ms)");
                    Check.True(a.Status == 200 && b.Status == 200, "both served");
                    Check.Equal("MISS", b.Header("X-Cache"), "nothing could be stored");
                    Check.Equal(2, o.Count(p), "origin answered both");
                    Check.Equal(200, (await V6IntKit.SendAsync(h, HttpMethod.Post, p, null, "{}")).Status, "POST succeeds although invalidation fails");
                    Raw stats = await Mgmt(h, "GET", "/cache", null);
                    Check.Equal(200, stats.Status, "stats");
                    Check.Contains(stats.Text, "pepperx", "store named");
                    Raw purge = await Mgmt(h, "POST", "/cache/purge", new CachePurgeRequest());
                    Check.Equal(503, purge.Status, "purge failure reported: " + purge.Text);
                    Check.Contains(purge.Text, "not purged", "says it was not purged");
                }, management: true, configure: settings =>
                {
                    settings.ResponseCache.Store = CacheStoreEnum.PepperX;
                    settings.ResponseCache.PepperX.Url = "http://127.0.0.1:" + TestPorts.Next();
                    settings.ResponseCache.PepperX.TimeoutMs = 500;
                }),
                Rig(s, "RedisUnreachable", "With Redis unreachable, requests are served from the origin without waiting on it, a POST still succeeds, and a purge reports 503 instead of success", null, async (h, o) =>
                {
                    string p = Path("/rd", "cc", "max-age=60");
                    Stopwatch sw = Stopwatch.StartNew();
                    V6Response a = await V6IntKit.GetAsync(h, p);
                    V6Response b = await V6IntKit.GetAsync(h, p);
                    V6Response c = await V6IntKit.GetAsync(h, p);
                    Check.True(sw.ElapsedMilliseconds < 4000, "not held up by the store (" + sw.ElapsedMilliseconds + " ms)");
                    Check.True(a.Status == 200 && b.Status == 200 && c.Status == 200, "all served");
                    Check.Equal("MISS", c.Header("X-Cache"), "nothing could be stored");
                    Check.Equal(3, o.Count(p), "origin answered every request");
                    Check.Equal(200, (await V6IntKit.SendAsync(h, HttpMethod.Post, p, null, "{}")).Status, "POST succeeds although invalidation fails");
                    Raw stats = await Mgmt(h, "GET", "/cache", null);
                    Check.Equal(200, stats.Status, "stats");
                    Check.Contains(stats.Text, "redis", "store named");
                    Raw purge = await Mgmt(h, "POST", "/cache/purge", new CachePurgeRequest());
                    Check.Equal(503, purge.Status, "purge failure reported: " + purge.Text);
                    Check.Contains(purge.Text, "not purged", "says it was not purged");
                }, management: true, configure: settings =>
                {
                    settings.ResponseCache.Store = CacheStoreEnum.Redis;
                    settings.ResponseCache.Redis.Endpoint = "127.0.0.1:" + TestPorts.Next();
                    settings.ResponseCache.Redis.TimeoutMs = 500;
                }),
                Rig(s, "AuthenticatedRoute", "On an authenticated route, requests bypass the cache by default, and a request without a key is refused, never served", ep =>
                {
                    AuthenticatedApiKeys(ep);
                }, async (h, o) =>
                {
                    string p = Path("/sec", "cc", "max-age=60");
                    V6Response a1 = await V6IntKit.GetAsync(h, p, "x-api-key", "key-a");
                    V6Response a2 = await V6IntKit.GetAsync(h, p, "x-api-key", "key-a");
                    Check.Equal("BYPASS", a2.Header("X-Cache"), "bypass");
                    Check.Equal(2, o.Count(p), "origin answered both");
                    V6Response anon = await V6IntKit.GetAsync(h, p);
                    Check.Equal(401, anon.Status, "no key: 401");
                    Check.False(anon.Body.Contains("n="), "no origin body leaked");
                }),
                Rig(s, "AuthenticatedRouteOptIn", "With CacheAuthenticated, an API-key route shares only responses the origin marks public, and never with a request that has no key or a bad one", ep =>
                {
                    AuthenticatedApiKeys(ep);
                    ep.Cache.CacheAuthenticated = true;
                }, async (h, o) =>
                {
                    string personal = Path("/me", "cc", "max-age=60");
                    await V6IntKit.GetAsync(h, personal, "x-api-key", "key-a");
                    V6Response other = await V6IntKit.GetAsync(h, personal, "x-api-key", "key-b");
                    Check.Equal("MISS", other.Header("X-Cache"), "without public, key b does not get key a's response");
                    Check.Equal(2, o.Count(personal), "origin answered both keys");

                    string shared = Path("/catalog", "cc", "public, max-age=60");
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, shared, "x-api-key", "key-a")).Header("X-Cache"), "stored");
                    V6Response anon = await V6IntKit.GetAsync(h, shared);
                    Check.Equal(401, anon.Status, "no key: 401 even with an entry cached");
                    Check.False(anon.Body.Contains("n=1"), "cached body not served without a key");
                    Check.Equal(401, (await V6IntKit.GetAsync(h, shared, "x-api-key", "wrong")).Status, "bad key: 401");
                    V6Response b = await V6IntKit.GetAsync(h, shared, "x-api-key", "key-b");
                    Check.Equal("HIT", b.Header("X-Cache"), "a public response is shared with another valid key");
                    Check.Equal(1, o.Count(shared), "origin asked once");
                }),
                Rig(s, "HostInKey", "Two host names on one endpoint keep separate entries for the same path", null, async (h, o) =>
                {
                    string p = Path("/host", "cc", "max-age=60");
                    V6Response a1 = await V6IntKit.GetHostAsync(h, "a.example", p);
                    V6Response b1 = await V6IntKit.GetHostAsync(h, "b.example", p);
                    V6Response a2 = await V6IntKit.GetHostAsync(h, "a.example", p);
                    V6Response b2 = await V6IntKit.GetHostAsync(h, "b.example", p);
                    Check.Equal("MISS", b1.Header("X-Cache"), "b is not served a's entry");
                    Check.Equal("HIT", a2.Header("X-Cache"), "a hit");
                    Check.Equal("HIT", b2.Header("X-Cache"), "b hit");
                    Check.Equal(a1.Body, a2.Body, "a's body");
                    Check.Equal(b1.Body, b2.Body, "b's body");
                    Check.True(a1.Body != b1.Body, "different responses");
                }),
                Rig(s, "LastModifiedRevalidation", "A stale entry with only Last-Modified is revalidated with If-Modified-Since", null, async (h, o) =>
                {
                    string p = Path("/lm", "cc", "max-age=1", "lm", "3600");
                    V6Response first = await V6IntKit.GetAsync(h, p);
                    await Task.Delay(2100);
                    V6Response second = await V6IntKit.GetAsync(h, p);
                    Check.Equal(first.Header("Last-Modified"), o.LastIfModifiedSince(p), "gateway sent the stored Last-Modified");
                    Check.Equal(1, o.NotModifiedCount(p), "origin answered 304");
                    Check.Equal("REVALIDATED", second.Header("X-Cache"), "revalidated");
                    Check.Equal(first.Body, second.Body, "stored body");
                }),
                Rig(s, "Expires", "Expires in the future makes a response fresh; Expires in the past (with no validator) is not stored", null, async (h, o) =>
                {
                    string future = Path("/exp", "expires", "60");
                    await V6IntKit.GetAsync(h, future);
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, future)).Header("X-Cache"), "future: hit");
                    string past = Path("/expired", "expires", "-60");
                    await V6IntKit.GetAsync(h, past);
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, past)).Header("X-Cache"), "past: miss");
                    Check.Equal(2, o.Count(past), "past: origin answered both");
                }),
                Rig(s, "RequestMaxAge", "A request's max-age goes to the origin for an entry older than it and hits on one younger", null, async (h, o) =>
                {
                    string p = Path("/ma", "cc", "max-age=60");
                    await V6IntKit.GetAsync(h, p);
                    await Task.Delay(2100);
                    V6Response old = await V6IntKit.GetAsync(h, p, "Cache-Control", "max-age=1");
                    Check.Equal("MISS", old.Header("X-Cache"), "entry older than max-age=1");
                    Check.Equal(2, o.Count(p), "origin asked again");
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, p, "Cache-Control", "max-age=30")).Header("X-Cache"), "max-age=30 hits");
                }),
                Rig(s, "LivePolicyEdit", "Turning caching off on a running endpoint through the management API stops hits once the change is loaded", ep =>
                {
                    ep.Unauthenticated.ParameterizedUrls["GET"] = new List<string> { "/rig/{*rest}" };
                }, async (h, o) =>
                {
                    ApiEndpointConfig e = new ApiEndpointConfig { Identifier = "v6-cache-live", Name = "v6-cache-live", LoadBalancingMode = "RoundRobin", Cache = new CachePolicy { Enabled = true } };
                    Check.Equal(201, (await Mgmt(h, "POST", "/endpoints", e)).Status, "create endpoint");
                    Check.Equal(201, (await Mgmt(h, "POST", "/routes", new { EndpointIdentifier = e.Identifier, EndpointGUID = e.GUID.ToString(), HttpMethod = "GET", UrlPattern = "/live/item" })).Status, "create route");
                    Check.Equal(201, (await Mgmt(h, "POST", "/mappings", new { EndpointIdentifier = e.Identifier, EndpointGUID = e.GUID.ToString(), OriginIdentifier = "c1", OriginGUID = new OriginServerConfig { Identifier = "c1" }.GUID.ToString() })).Status, "create mapping");
                    string p = Path("/live/item", "cc", "max-age=60");
                    await WaitUntilAsync(async () => (await V6IntKit.GetAsync(h, p)).Header("X-Cache") == "HIT", "caching live");

                    e.Cache = new CachePolicy { Enabled = false };
                    Check.Equal(200, (await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e)).Status, "turn caching off");
                    await WaitUntilAsync(async () => (await V6IntKit.GetAsync(h, p)).Header("X-Cache") == null, "caching off");
                    int before = o.Count(p);
                    V6Response r = await V6IntKit.GetAsync(h, p);
                    Check.Equal(before + 1, o.Count(p), "origin answers every request");
                    V6IntKit.NoHeader(r, "X-Cache", "no cache header");
                }, management: true),
                Rig(s, "History", "Request history records a hit with its X-Cache header and the stored body, without a trip to the origin", null, async (h, o) =>
                {
                    ConcurrentQueue<RequestHistory> captured = new ConcurrentQueue<RequestHistory>();
                    HistoryService(h).RequestCaptured += (sender, e) => captured.Enqueue(e);
                    string p = Path("/hist", "cc", "max-age=60");
                    await V6IntKit.GetAsync(h, p);
                    await V6IntKit.GetAsync(h, p);
                    await WaitUntilAsync(() => Task.FromResult(captured.Count >= 2), "two history entries");
                    RequestHistory[] entries = captured.ToArray();
                    RequestHistory? hit = entries.FirstOrDefault(e => e.ResponseHeaders != null && e.ResponseHeaders.Contains("HIT"));
                    Check.True(hit != null, "a history entry carries X-Cache: HIT");
                    Check.Equal(200, hit!.StatusCode, "hit status");
                    Check.Equal("c1", hit.OriginIdentifier, "origin of the stored response");
                    Check.True(entries.Any(e => e.ResponseHeaders != null && e.ResponseHeaders.Contains("MISS")), "the miss is recorded too");
                    Check.Equal(1, o.Count(p), "origin asked once");
                }, configure: settings => settings.RequestHistory.Enable = true),
                Rig(s, "Metrics", "The cache instruments count misses, hits, revalidations, stores, not-stored reasons, and bytes served", ep => ep.Identifier = "cache-metrics", async (h, o) =>
                {
                    using CacheMetrics m = new CacheMetrics();
                    string hit = Path("/m", "cc", "max-age=60");
                    await V6IntKit.GetAsync(h, hit);
                    await V6IntKit.GetAsync(h, hit);
                    await V6IntKit.GetAsync(h, Path("/m-ns", "cc", "no-store"));
                    string reval = Path("/m-rv", "cc", "max-age=1", "etag", "v1");
                    await V6IntKit.GetAsync(h, reval);
                    await Task.Delay(2100);
                    await V6IntKit.GetAsync(h, reval);
                    await V6IntKit.GetAsync(h, hit, "Cache-Control", "no-store");
                    Check.Equal(3.0, m.Sum("switchboard_cache_requests_total", "result", "miss"), "misses");
                    Check.Equal(1.0, m.Sum("switchboard_cache_requests_total", "result", "hit"), "hits");
                    Check.Equal(1.0, m.Sum("switchboard_cache_requests_total", "result", "revalidated"), "revalidations");
                    Check.Equal(1.0, m.Sum("switchboard_cache_requests_total", "result", "bypass"), "bypasses");
                    Check.Equal(3.0, m.Sum("switchboard_cache_stores_total", null, null), "stores (two entries plus the refreshed one)");
                    Check.Equal(1.0, m.Sum("switchboard_cache_not_stored_total", "reason", "no_store"), "not stored: no_store");
                    Check.Equal(3.0, m.Sum("switchboard_cache_bytes_served_total", null, null), "bytes served from the cache (n=1)");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Response Cache: failures, authentication, freshness, live edits, history, metrics (integration)", cases: cases);
        }

        private static void AuthenticatedApiKeys(ApiEndpoint ep)
        {
            ep.Unauthenticated.ParameterizedUrls.Remove("GET");
            V6IntKit.Authenticated(ep, "GET", "/{*rest}");
            ApiKeyAuthSettings k = ep.Authentication.ApiKey;
            k.Enabled = true;
            k.UseCredentialStore = false;
            k.Keys = new List<StaticApiKey> { new StaticApiKey("a", "key-a"), new StaticApiKey("b", "key-b") };
        }

        private static RequestHistoryCaptureService HistoryService(ProxyHarness h)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            return field?.GetValue(h.Daemon) as RequestHistoryCaptureService ?? throw new InvalidOperationException("Request history service not running.");
        }

        private static async Task WaitUntilAsync(Func<Task<bool>> condition, string label)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (!await condition().ConfigureAwait(false))
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + label);
                await Task.Delay(250).ConfigureAwait(false);
            }
        }

        private static TestSuiteDescriptor ManagementSuite()
        {
            const string s = "V6Int_CacheManagement";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "Stats", "GET /cache reports the store and hit and miss counts", null, async (h, o) =>
                {
                    string p = Path("/stats", "cc", "max-age=60");
                    await V6IntKit.GetAsync(h, p);
                    await V6IntKit.GetAsync(h, p);
                    Raw r = await Mgmt(h, "GET", "/cache", null);
                    Check.Equal(200, r.Status, "status");
                    JsonElement root = JsonDocument.Parse(r.Text).RootElement;
                    Check.Equal("memory", root.GetProperty("store").GetString(), "store");
                    Check.True(root.GetProperty("hits").GetInt64() >= 1, "hits");
                    Check.True(root.GetProperty("misses").GetInt64() >= 1, "misses");
                    Check.True(root.GetProperty("entries").GetInt64() >= 2, "entry and vary record");
                    Check.Equal("cache", root.GetProperty("endpoints")[0].GetString(), "caching endpoints");
                }, management: true),
                Rig(s, "PurgePath", "POST /cache/purge with a Path deletes that URL only; with a Prefix everything under it; with nothing, everything", null, async (h, o) =>
                {
                    string a = "/items/1?cc=max-age%3D60";
                    string b = "/items/2?cc=max-age%3D60";
                    string c = "/other?cc=max-age%3D60";
                    foreach (string p in new[] { a, b, c }) await V6IntKit.GetAsync(h, p);

                    Raw r1 = await Mgmt(h, "POST", "/cache/purge", new CachePurgeRequest { EndpointIdentifier = "cache", Path = a });
                    Check.Equal(200, r1.Status, "purge path: " + r1.Text);
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, a)).Header("X-Cache"), "a purged");
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, b)).Header("X-Cache"), "b kept");

                    Raw r2 = await Mgmt(h, "POST", "/cache/purge", new CachePurgeRequest { Prefix = "/items/" });
                    Check.Equal(200, r2.Status, "purge prefix");
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, b)).Header("X-Cache"), "b purged");
                    Check.Equal("HIT", (await V6IntKit.GetAsync(h, c)).Header("X-Cache"), "c kept");

                    Raw r3 = await Mgmt(h, "POST", "/cache/purge", null);
                    Check.Equal(200, r3.Status, "purge all");
                    Check.Equal("MISS", (await V6IntKit.GetAsync(h, c)).Header("X-Cache"), "c purged");
                }, management: true),
                Rig(s, "PurgeErrors", "Purge rejects Path with Prefix (400), an unknown endpoint (404), and read-only or missing credentials", null, async (h, o) =>
                {
                    Check.Equal(400, (await Mgmt(h, "POST", "/cache/purge", new CachePurgeRequest { Path = "/a", Prefix = "/b" })).Status, "path and prefix");
                    Check.Equal(404, (await Mgmt(h, "POST", "/cache/purge", new CachePurgeRequest { EndpointIdentifier = "nope" })).Status, "unknown endpoint");
                    using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/cache/purge"));
                    using HttpResponseMessage resp = await _Http.SendAsync(req);
                    Check.Equal(401, (int)resp.StatusCode, "no credentials");
                }, management: true),
                Rig(s, "PolicyStored", "The Cache policy round-trips through the management API", null, async (h, o) =>
                {
                    ApiEndpointConfig e = new ApiEndpointConfig("v6-cache-mgmt") { Name = "cache-mgmt" };
                    e.Cache = new CachePolicy { Enabled = true, MaxEntryBytes = 2048, DefaultTtlSeconds = 30, VaryHeaders = new List<string> { "X-Tenant" }, CacheAuthenticated = true, StaleRetentionSeconds = 10, CoalesceMisses = false };
                    Raw created = await Mgmt(h, "POST", "/endpoints", e);
                    Check.Equal(201, created.Status, "create: " + created.Text);
                    Raw got = await Mgmt(h, "GET", "/endpoints/" + e.GUID, null);
                    CachePolicy c = JsonSerializer.Deserialize<ApiEndpointConfig>(got.Text)!.Cache;
                    Check.True(c.Enabled && c.MaxEntryBytes == 2048 && c.DefaultTtlSeconds == 30 && c.VaryHeaders.Single() == "X-Tenant"
                        && c.CacheAuthenticated && c.StaleRetentionSeconds == 10 && !c.CoalesceMisses, "stored policy");
                    e.Cache = new CachePolicy { VaryHeaders = new List<string> { "bad header" } };
                    Raw bad = await Mgmt(h, "PUT", "/endpoints/" + e.GUID, e);
                    Check.Equal(400, bad.Status, "invalid vary header rejected");
                }, management: true)
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Response Cache Management API (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static double Fresh(string? cc, string? expires, string? date, CachePolicy p, DateTime now)
        {
            NameValueCollection h = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            if (cc != null) h.Add("Cache-Control", cc);
            if (expires != null) h.Add("Expires", expires);
            if (date != null) h.Add("Date", date);
            return HttpCacheRules.FreshnessSeconds(HttpCacheRules.ParseCacheControl(cc), h, p, now);
        }

        private static StoreDecision Decide(CachePolicy p, int status, string? cc, long size, bool authorization, params string[] extra)
        {
            NameValueCollection h = H(extra);
            if (cc != null) h.Add("Cache-Control", cc);
            return HttpCacheRules.DecideStore(p, status, h, size, authorization, DateTime.UtcNow);
        }

        private static NameValueCollection H(params string[] pairs)
        {
            NameValueCollection h = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) h.Add(pairs[i], pairs[i + 1]);
            return h;
        }

        private static string Path(string path, params string[] query)
        {
            StringBuilder sb = new StringBuilder(path);
            for (int i = 0; i + 1 < query.Length; i += 2)
                sb.Append(i == 0 ? '?' : '&').Append(query[i]).Append('=').Append(Uri.EscapeDataString(query[i + 1]));
            return sb.ToString();
        }

        private static byte[] Gunzip(byte[] data)
        {
            using MemoryStream input = new MemoryStream(data);
            using GZipStream gz = new GZipStream(input, CompressionMode.Decompress);
            using MemoryStream output = new MemoryStream();
            gz.CopyTo(output);
            return output.ToArray();
        }

        private static async Task<Raw> Get(ProxyHarness h, string path, params string[] headers)
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url(path));
            for (int i = 0; i + 1 < headers.Length; i += 2) req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
            return await Read(req).ConfigureAwait(false);
        }

        private static async Task<Raw> Mgmt(ProxyHarness h, string method, string path, object? body)
        {
            using HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl("/_sb/v1.0" + path));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "sbadmin");
            if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body, body.GetType()), Encoding.UTF8, "application/json");
            return await Read(req).ConfigureAwait(false);
        }

        private static async Task<Raw> Read(HttpRequestMessage req)
        {
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            Raw r = new Raw { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false) };
            foreach (KeyValuePair<string, HeaderStringValues> kvp in resp.Headers.NonValidated) r.Headers[kvp.Key] = String.Join(", ", kvp.Value);
            foreach (KeyValuePair<string, HeaderStringValues> kvp in resp.Content.Headers.NonValidated) r.Headers[kvp.Key] = String.Join(", ", kvp.Value);
            return r;
        }

        /// <summary>
        /// A gateway with one endpoint ("cache", caching enabled, every GET and POST path) in front of a
        /// <see cref="CacheTestOrigin"/>.
        /// </summary>
        private static TestCaseDescriptor Rig(string suiteId, string caseId, string name, Action<ApiEndpoint>? mutate, Func<ProxyHarness, CacheTestOrigin, Task> body, bool management = false, Action<SwitchboardSettings>? configure = null)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    CacheTestOrigin origin = new CacheTestOrigin("c1");
                    ProxyHarness harness = RigHarness(origin, mutate, management, configure);
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        await body(harness, origin).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                        origin.Dispose();
                    }
                });
        }

        /// <summary>
        /// The gateway of <see cref="Rig"/>, not yet started.
        /// </summary>
        private static ProxyHarness RigHarness(CacheTestOrigin origin, Action<ApiEndpoint>? mutate, bool management, Action<SwitchboardSettings>? configure)
        {
            return new ProxyHarness(new List<string> { "Server 1" }, enableManagement: management, configure: settings =>
            {
                ApiEndpoint ep = V6IntKit.Endpoint("cache", "c1", "/{*rest}");
                V6IntKit.Routes(ep, "POST", "/{*rest}");
                V6IntKit.Routes(ep, "HEAD", "/{*rest}");
                ep.Cache = new CachePolicy { Enabled = true };
                mutate?.Invoke(ep);
                settings.Endpoints.Clear();
                settings.Endpoints.Add(ep);
                settings.Origins.Add(new OriginServer
                {
                    Identifier = "c1",
                    Name = "c1",
                    Hostname = "127.0.0.1",
                    Port = origin.Port,
                    Ssl = false,
                    HealthCheckIntervalMs = 60000,
                    HealthyThreshold = 1,
                    MaxParallelRequests = 100,
                    RateLimitRequestsThreshold = 1000
                });
                configure?.Invoke(settings);
            });
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Sums the Switchboard cache instruments' measurements for the "cache-metrics" endpoint while alive.
        /// </summary>
        private sealed class CacheMetrics : IDisposable
        {
            private readonly MeterListener _Listener = new MeterListener();
            private readonly ConcurrentQueue<(string Name, double Value, Dictionary<string, string> Tags)> _Samples = new ConcurrentQueue<(string, double, Dictionary<string, string>)>();

            public CacheMetrics()
            {
                _Listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name.StartsWith("switchboard_cache_", StringComparison.Ordinal))
                        l.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => Add(instrument.Name, value, tags));
                _Listener.Start();
            }

            public double Sum(string name, string? tag, string? value)
            {
                return _Samples.Where(x => x.Name == name
                    && x.Tags.TryGetValue("endpoint", out string? ep) && ep == "cache-metrics"
                    && (tag == null || (x.Tags.TryGetValue(tag, out string? v) && v == value))).Sum(x => x.Value);
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }

            private void Add(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
            {
                Dictionary<string, string> t = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object?> kvp in tags) t[kvp.Key] = kvp.Value?.ToString() ?? "";
                _Samples.Enqueue((name, value, t));
            }
        }

        private sealed class Raw
        {
            public int Status { get; set; } = 0;

            public byte[] Body { get; set; } = Array.Empty<byte>();

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string Text => Encoding.UTF8.GetString(Body);
        }

        /// <summary>
        /// Answers the PepperX REST calls the store makes, from memory.
        /// </summary>
        private sealed class FakePepperX : HttpMessageHandler
        {
            public int ContainerCreates { get; private set; }

            public string? LastTtl { get; private set; }

            public bool Fail { get; set; }

            private readonly Dictionary<string, byte[]> _Objects = new Dictionary<string, byte[]>(StringComparer.Ordinal);

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (Fail) throw new HttpRequestException("connection refused");
                string path = request.RequestUri!.AbsolutePath;
                string? key = null;
                string query = request.RequestUri.Query;
                if (query.StartsWith("?key=", StringComparison.Ordinal)) key = Uri.UnescapeDataString(query.Substring(5));

                if (request.Method == HttpMethod.Put && path == "/v1.0/containers")
                {
                    ContainerCreates++;
                    return new HttpResponseMessage(HttpStatusCode.Created);
                }
                if (path == "/v1.0/containers/sb/object" && key != null)
                {
                    if (request.Method == HttpMethod.Put)
                    {
                        LastTtl = request.Headers.TryGetValues("x-pepperx-ttl-seconds", out IEnumerable<string>? v) ? v.First() : null;
                        _Objects[key] = await request.Content!.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                        return new HttpResponseMessage(HttpStatusCode.Created);
                    }
                    if (request.Method == HttpMethod.Get)
                    {
                        if (!_Objects.TryGetValue(key, out byte[]? data)) return new HttpResponseMessage(HttpStatusCode.NotFound);
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
                    }
                    if (request.Method == HttpMethod.Delete)
                    {
                        return new HttpResponseMessage(_Objects.Remove(key) ? HttpStatusCode.NoContent : HttpStatusCode.NotFound);
                    }
                }
                if (request.Method == HttpMethod.Post && path == "/v1.0/containers/sb/objects/enumerate")
                {
                    using JsonDocument q = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                    string prefix = q.RootElement.TryGetProperty("Prefix", out JsonElement p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";
                    var objects = _Objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Select(k => new { Key = k }).ToList();
                    string json = JsonSerializer.Serialize(new { Success = true, EndOfResults = true, ContinuationToken = (string?)null, Objects = objects });
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                }
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }
        }

        #endregion
    }
}
