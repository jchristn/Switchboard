#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.SharedState;
    using Switchboard.Core.Tcp;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Named analytics counters and the learned sessions gauge wired at their sources for the wave B surfaces
    /// (../../../archive/V7_ANALYTICS_PLAN.md AN-21, AN-22, AN-28, AN-31, AN-34): rate limit store fallbacks, cache keys purged,
    /// endpoint timeouts, backoff doublings, affinity hits, misses, cookie pins, pins moved by drains, and learned
    /// affinity sessions per origin; and for wave C (AN-51), server-sent events relayed.
    /// </summary>
    public static class V7AnalyticsCounterSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get { return new List<TestSuiteDescriptor> { UnitSuite() }; }
        }

        /// <summary>
        /// Integration suites (a real daemon and origins).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get { return new List<TestSuiteDescriptor> { IntegrationSuite() }; }
        }

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_AnalyticsCounters";
        private const string IntegrationSuiteId = "V7Int_AnalyticsCounters";

        private static readonly DateTime _Base = new DateTime(2026, 6, 1, 13, 47, 20, DateTimeKind.Utc);

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "CatalogHasPurgeCounter", "CacheKeysPurged is a counter kept by listener and endpoint", () =>
                {
                    AnalyticsCounterDefinition? purged = AnalyticsCounterNames.FindDefinition("cachekeyspurged");
                    Check.True(purged != null, "found case-insensitively");
                    Check.True(purged!.Dimensions.Contains(AnalyticsDimensionEnum.Listener) && purged.Dimensions.Contains(AnalyticsDimensionEnum.Endpoint), "listener and endpoint");
                    Check.True(AnalyticsCounterNames.All.Contains(AnalyticsCounterNames.CacheKeysPurged), "listed");
                    Check.Equal(GaugeScopeEnum.Instance, AnalyticsGaugeNames.Find(AnalyticsGaugeNames.AffinitySessions)!.Scope, "learned sessions are each instance's own view");
                }),

                PolicyTestKit.AsyncCase(s, "RateLimitStoreFallback", "A shared limit decided without the store is marked StoreFallback, for LocalFallback and FailOpen", async () =>
                {
                    FaultySharedStateStore store = new FaultySharedStateStore();
                    SharedRateLimiter limiter = new SharedRateLimiter(store, new RateLimiter());
                    RateLimitPolicy local = new RateLimitPolicy { Enabled = true, Scope = RateLimitScopeEnum.Shared, PermitLimit = 5, WindowSeconds = 60 };
                    RateLimitDecision ok = await limiter.TryAcquireAsync("ep", "k", local).ConfigureAwait(false);
                    Check.True(ok.Allowed && !ok.StoreFallback, "store answered");
                    store.Fail = true;
                    RateLimitDecision fallback = await limiter.TryAcquireAsync("ep", "k", local).ConfigureAwait(false);
                    Check.True(fallback.StoreFallback && fallback.Enforced, "LocalFallback decided per instance");
                    RateLimitPolicy open = new RateLimitPolicy { Enabled = true, Scope = RateLimitScopeEnum.Shared, PermitLimit = 5, WindowSeconds = 60, OnStoreFailure = RateLimitStoreFailureEnum.FailOpen };
                    RateLimitDecision failOpen = await limiter.TryAcquireAsync("ep2", "k", open).ConfigureAwait(false);
                    Check.True(failOpen.StoreFallback && !failOpen.Enforced && failOpen.Allowed, "FailOpen let through");
                    Check.False(new RateLimiter().TryAcquire("ep", "k", local).StoreFallback, "the per-instance limiter never falls back");
                }),

                PolicyTestKit.Case(s, "EndpointTimeoutKind", "A response headers timeout is TimeoutsTotal when the endpoint TimeoutMs was the limit, else TimeoutsFirstByte", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "ep", TimeoutMs = 5000 };
                    Check.True(GatewayService.IsEndpointTimeout(ep), "no ResponseHeadersTimeoutMs: TimeoutMs");
                    ep.Timeouts.ResponseHeadersTimeoutMs = 1000;
                    Check.False(GatewayService.IsEndpointTimeout(ep), "a smaller ResponseHeadersTimeoutMs");
                    ep.Timeouts.ResponseHeadersTimeoutMs = 9000;
                    Check.True(GatewayService.IsEndpointTimeout(ep), "TimeoutMs smaller");
                    ep.TimeoutMs = 0;
                    Check.False(GatewayService.IsEndpointTimeout(ep), "no TimeoutMs");
                }),

                PolicyTestKit.Case(s, "TcpEjectionAndBackoffCounted", "A TCP connect ejection counts Ejections, and one within the backoff window also BackoffDoublings", () =>
                {
                    AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                    OriginServer a = new OriginServer { Identifier = "k-analytics-backoff", Name = "k", Hostname = "127.0.0.1", Port = 9, Healthy = true };
                    a.MaxFailures = 1;
                    a.EjectionDurationMs = 1000;
                    Check.True(TcpOriginSelector.RecordConnectResult(a, false, null, recorder), "first ejection");
                    AnalyticsRollupSet first = recorder.Drain();
                    Check.Equal(1L, CounterSum(first, AnalyticsCounterNames.Ejections, "k-analytics-backoff"), "ejection counted");
                    Check.Equal(0L, CounterSum(first, AnalyticsCounterNames.BackoffDoublings, null), "no backoff yet");

                    lock (a.Lock)
                    {
                        a.EjectedUntilUtc = null;
                        a.EjectionEndedUtc = DateTime.UtcNow.AddSeconds(-1);
                    }
                    Check.True(TcpOriginSelector.RecordConnectResult(a, false, null, recorder), "ejected again");
                    AnalyticsRollupSet second = recorder.Drain();
                    Check.Equal(1L, CounterSum(second, AnalyticsCounterNames.Ejections, "k-analytics-backoff"), "second ejection");
                    Check.Equal(1L, CounterSum(second, AnalyticsCounterNames.BackoffDoublings, "k-analytics-backoff"), "backoff doubling counted");
                }),

                PolicyTestKit.AsyncCase(s, "LearnedSessionsTracked", "Learned sessions are counted per origin until their TTL ends or they are forgotten; values are never kept", async () =>
                {
                    DateTime now = _Base;
                    MemorySharedStateStore store = new MemorySharedStateStore(1000, () => now);
                    LearnedAffinityService service = new LearnedAffinityService(store, null, () => now);
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "mcp" };
                    ep.Affinity.LearnFromResponseHeader = "Mcp-Session-Id";
                    ep.Affinity.LearnedTtlSeconds = 60;

                    Check.True(await service.LearnAsync(ep, "o1", "session-a", null, null).ConfigureAwait(false), "learned a");
                    Check.True(await service.LearnAsync(ep, "o1", "session-b", null, null).ConfigureAwait(false), "learned b");
                    Check.True(await service.LearnAsync(ep, "o2", "session-c", null, null).ConfigureAwait(false), "learned c");
                    IReadOnlyDictionary<string, long> counts = service.CountSessionsByOrigin();
                    Check.Equal(2L, counts["o1"], "two on o1");
                    Check.Equal(1L, counts["o2"], "one on o2");

                    await service.ForgetAsync("mcp", "session-c").ConfigureAwait(false);
                    Check.False(service.CountSessionsByOrigin().ContainsKey("o2"), "forgotten");

                    now = _Base.AddSeconds(30);
                    OriginSelection hit = new OriginSelection { Reason = SelectionReasonEnum.Learned };
                    Check.True(await service.OnSelectedAsync(ep, "session-a", "o1", hit, false).ConfigureAwait(false), "hit refreshes the TTL");
                    now = _Base.AddSeconds(61);
                    counts = service.CountSessionsByOrigin();
                    Check.Equal(1L, counts["o1"], "b expired, a refreshed");

                    service.MaxTrackedSessions = 1;
                    Check.True(await service.LearnAsync(ep, "o2", "session-d", null, null).ConfigureAwait(false), "learned past the cap");
                    Check.False(service.CountSessionsByOrigin().ContainsKey("o2"), "not tracked past MaxTrackedSessions");
                }),

                PolicyTestKit.AsyncCase(s, "TcpSessionHistoryCounted", "The TCP session writer counts HistoryWritten, HistorySampledOut, and HistoryDisabled by listener and TCP endpoint", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                        SyslogLogging.LoggingModule logging = new SyslogLogging.LoggingModule();
                        logging.Settings.EnableConsole = false;
                        using (TcpSessionCaptureService svc = new TcpSessionCaptureService(settings, db.Client, logging, "unit:9000"))
                        {
                            svc.Analytics = recorder;
                            Check.True(svc.Submit(Session("l1", "t1"), HistoryDecisionEnum.Record), "kept");
                            Check.True(svc.Submit(Session("l1", "t1"), HistoryDecisionEnum.Record), "kept");
                            Check.False(svc.Submit(Session("l1", "t1"), HistoryDecisionEnum.SampledOut), "sampled out");
                            Check.False(svc.Submit(Session("l2", "t2"), HistoryDecisionEnum.Disabled), "disabled");
                            Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                        }

                        AnalyticsRollupSet set = recorder.Drain();
                        Check.Equal(2L, HistoryCounter(set, AnalyticsCounterNames.HistoryWritten, "l1", "t1"), "written");
                        Check.Equal(1L, HistoryCounter(set, AnalyticsCounterNames.HistorySampledOut, "l1", "t1"), "sampled out");
                        Check.Equal(1L, HistoryCounter(set, AnalyticsCounterNames.HistoryDisabled, "l2", "t2"), "disabled");
                        Check.Equal(0L, HistoryCounter(set, AnalyticsCounterNames.HistoryDropped, "l1", "t1"), "nothing dropped");
                        Check.True(set.Counters.Keys.Where(k => k.Name.StartsWith("History", StringComparison.Ordinal)).All(k => k.Endpoint == null && k.Origin == null), "no HTTP endpoint or origin");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),

                PolicyTestKit.Case(s, "LearnedSessionsRollUp", "Sessions on a DNS instance roll up to its origin for the AffinitySessions gauge", () =>
                {
                    Dictionary<string, long> sessions = new Dictionary<string, long> { { "api", 2 }, { "other", 1 } };
                    IReadOnlyDictionary<string, long> byOrigin = SwitchboardDaemon.AffinitySessionsByOrigin(sessions, new List<OriginServer> { new OriginServer { Identifier = "api" } });
                    Check.Equal(2L, byOrigin["api"], "origin kept");
                    Check.Equal(1L, byOrigin["other"], "unknown identifiers kept as they are");
                    Check.Equal(0, SwitchboardDaemon.AffinitySessionsByOrigin(new Dictionary<string, long>(), null).Count, "nothing learned");
                }),

                PolicyTestKit.Case(s, "SseEventCounterLineEndings", "SSE events are counted on blank lines after LF, CRLF, and CR line endings; leading blank lines are not events", () =>
                {
                    Check.Equal(2L, CountEvents("data: a\n\ndata: b\n\n"), "LF");
                    Check.Equal(2L, CountEvents("data: a\r\n\r\nevent: x\r\ndata: b\r\n\r\n"), "CRLF, a two-line event");
                    Check.Equal(2L, CountEvents("data: a\r\rdata: b\r\r"), "CR");
                    Check.Equal(1L, CountEvents("\n\n\r\ndata: a\n\n\n\n"), "blank lines before and after are not events");
                    Check.Equal(1L, CountEvents(": keepalive\n\n"), "a comment block ends at its blank line");
                    Check.Equal(0L, CountEvents("data: unterminated\n"), "an event without its blank line is not counted");
                    Check.Equal(0L, CountEvents(""), "empty");
                }),

                PolicyTestKit.Case(s, "SseEventCounterSplitReads", "An SSE event count does not depend on where the reads split the stream, CRLF pairs included", () =>
                {
                    byte[] stream = System.Text.Encoding.UTF8.GetBytes("id: 1\r\ndata: one\r\n\r\n: c\n\ndata: two\r\rdata: three\n\n");
                    for (int size = 1; size <= stream.Length; size++)
                    {
                        SseEventCounter counter = default;
                        for (int offset = 0; offset < stream.Length; offset += size)
                            counter.Observe(new ReadOnlySpan<byte>(stream, offset, Math.Min(size, stream.Length - offset)));
                        Check.Equal(4L, counter.Events, "reads of " + size + " bytes");
                    }
                }),

                PolicyTestKit.Case(s, "SseEventCounterNoAllocation", "Counting SSE events allocates nothing per read", () =>
                {
                    byte[] chunk = System.Text.Encoding.UTF8.GetBytes("data: payload\r\n\r\n");
                    SseEventCounter counter = default;
                    counter.Observe(chunk);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 1000; i++) counter.Observe(chunk);
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    Check.Equal(0L, allocated, "bytes allocated over 1000 reads");
                    Check.Equal(1001L, counter.Events, "every event counted");
                })
            };
            return new TestSuiteDescriptor(s, "v7 analytics counters at their sources (unit)", cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntegrationSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                V6IntKit.Case(s, "AffinityCookieCounters", "A new affinity cookie counts AffinityCookiePins; a request carrying it counts AffinityHits", 2, settings =>
                {
                    V6IntKit.Single(ep =>
                    {
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ep.Affinity.Cookie.Enabled = true;
                    })(settings);
                }, async h =>
                {
                    V6Response first = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                    V6IntKit.Status(200, first, "first");
                    string? setCookie = first.Header("Set-Cookie");
                    Check.True(!String.IsNullOrEmpty(setCookie), "cookie issued");
                    string cookie = setCookie!.Split(';')[0];
                    V6Response second = await V6IntKit.GetAsync(h, "/api/users", "Cookie", cookie).ConfigureAwait(false);
                    V6IntKit.Status(200, second, "second");
                    Check.Equal(first.OriginId, second.OriginId, "pinned");

                    AnalyticsRollupSet set = h.Daemon!.AnalyticsFlush.SnapshotUnflushed();
                    Check.Equal(1L, CounterSum(set, AnalyticsCounterNames.AffinityCookiePins, first.OriginId), "one pin issued");
                    Check.Equal(1L, CounterSum(set, AnalyticsCounterNames.AffinityHits, first.OriginId), "one hit");
                    Check.Equal(0L, CounterSum(set, AnalyticsCounterNames.AffinityMisses, null), "no miss");
                    Check.True(set.Counters.Keys.Where(k => k.Name == AnalyticsCounterNames.AffinityHits).All(k => k.Endpoint == "ep1" && k.Listener == "default"), "endpoint and listener");
                }),

                V6IntKit.Case(s, "AffinityMissAndDrain", "A cookie naming a draining origin past its drain timeout counts a miss and a pin moved by the drain", 2, settings =>
                {
                    V6IntKit.Single(ep =>
                    {
                        ep.OriginServers = new List<string> { "o1", "o2" };
                        ep.Affinity.Cookie.Enabled = true;
                        ep.Affinity.DrainTimeoutMs = 0;
                    })(settings);
                }, async h =>
                {
                    V6Response first = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                    string cookie = first.Header("Set-Cookie")!.Split(';')[0];
                    string pinned = first.OriginId!;
                    h.Settings.Origins.Single(o => o.Identifier == pinned).ApplyDrain(true, DateTime.UtcNow.AddMinutes(-1));
                    V6Response second = await V6IntKit.GetAsync(h, "/api/users", "Cookie", cookie).ConfigureAwait(false);
                    V6IntKit.Status(200, second, "moved");
                    Check.True(second.OriginId != pinned, "another origin");

                    AnalyticsRollupSet set = h.Daemon!.AnalyticsFlush.SnapshotUnflushed();
                    Check.Equal(1L, CounterSum(set, AnalyticsCounterNames.AffinityMisses, pinned), "miss against the pinned origin");
                    Check.Equal(1L, CounterSum(set, AnalyticsCounterNames.AffinityPinsMovedByDrain, pinned), "moved by the drain");
                }),

                V6IntKit.Case(s, "LearnedSessionsGauge", "A learned MCP session counts an AffinityHits on reuse and an AffinitySessions sample for its origin", 1, settings =>
                {
                    V6IntKit.Single(ep => ep.Affinity.LearnFromResponseHeader = "Mcp-Session-Id")(settings);
                }, async h =>
                {
                    h.Origins[0].ExtraResponseHeaders["Mcp-Session-Id"] = "session-1";
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "learned");
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users", "Mcp-Session-Id", "session-1").ConfigureAwait(false), "reused");
                    Check.Equal(1L, CounterSum(h.Daemon!.AnalyticsFlush.SnapshotUnflushed(), AnalyticsCounterNames.AffinityHits, "o1"), "learned hit");

                    Check.True(await h.Daemon.AnalyticsSampler.SampleAsync().ConfigureAwait(false), "sampled");
                    DateTime now = DateTime.UtcNow;
                    AnalyticsBucketQuery q = new AnalyticsBucketQuery { BucketMinutes = 1, FromUtc = AnalyticsTiers.Floor(now, 1).AddMinutes(-1), ToUtc = AnalyticsTiers.Floor(now, 1).AddMinutes(1) };
                    List<AnalyticsGaugeSample> samples = await h.Daemon.AnalyticsReader.ReadGaugeSamplesAsync(q, new List<string> { AnalyticsGaugeNames.AffinitySessions }).ConfigureAwait(false);
                    Check.Equal(1.0, samples.Where(x => x.Origin == "o1").Max(x => x.Last), "one session on o1");
                }),

                V6IntKit.Case(s, "TimeoutsByKind", "A slow origin past the endpoint TimeoutMs counts TimeoutsTotal; past ResponseHeadersTimeoutMs, TimeoutsFirstByte", 1, settings =>
                {
                    V6IntKit.Single(ep => ep.TimeoutMs = 300)(settings);
                }, async h =>
                {
                    h.Origins[0].ArtificialDelayMs = 2000;
                    V6IntKit.Status(504, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "endpoint timeout");
                    h.Settings.Endpoints[0].TimeoutMs = 30000;
                    h.Settings.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 300;
                    V6IntKit.Status(504, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "headers timeout");
                    AnalyticsRollupSet set = h.Daemon!.AnalyticsFlush.SnapshotUnflushed();
                    Check.Equal(1L, CounterSum(set, AnalyticsCounterNames.TimeoutsTotal, "o1"), "total");
                    Check.Equal(1L, CounterSum(set, AnalyticsCounterNames.TimeoutsFirstByte, "o1"), "first byte");
                }),

                V6IntKit.Case(s, "CacheKeysPurgedOnInvalidation", "A POST that succeeds invalidates the URL's cached entries and counts CacheKeysPurged", 1, settings =>
                {
                    V6IntKit.Single(ep => ep.Cache = new CachePolicy { Enabled = true, DefaultTtlSeconds = 60 })(settings);
                }, async h =>
                {
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "miss, stored");
                    V6Response hit = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                    Check.Equal("HIT", hit.Header("X-Cache"), "stored and served");
                    V6Response post = await V6IntKit.SendAsync(h, HttpMethod.Post, "/api/users", null, "{}").ConfigureAwait(false);
                    Check.True(post.Status >= 200 && post.Status < 400, "post succeeded");
                    AnalyticsRollupSet set = h.Daemon!.AnalyticsFlush.SnapshotUnflushed();
                    Check.True(set.Counters.Where(k => k.Key.Name == AnalyticsCounterNames.CacheKeysPurged && k.Key.Endpoint == "ep1" && k.Key.Listener == "default").Sum(k => k.Value) >= 1, "keys purged");
                }),

                V6IntKit.Case(s, "SseEventsRelayed", "An SSE stream relayed through the gateway counts SseEventsRelayed per listener and endpoint, one per event", 1, settings =>
                {
                    V6IntKit.Single(ep => V6IntKit.Routes(ep, "GET", "/api/events"))(settings);
                }, async h =>
                {
                    V6Response resp = await V6IntKit.GetAsync(h, "/api/events").ConfigureAwait(false);
                    V6IntKit.Status(200, resp, "stream");
                    int events = System.Text.RegularExpressions.Regex.Matches(resp.Body, "^data:", System.Text.RegularExpressions.RegexOptions.Multiline).Count;
                    Check.Equal(5, events, "the origin sends five events");
                    AnalyticsRollupSet set = h.Daemon!.AnalyticsFlush.SnapshotUnflushed();
                    Check.Equal(5L, CounterSum(set, AnalyticsCounterNames.SseEventsRelayed, null), "five events counted");
                    Check.True(set.Counters.Keys.Where(k => k.Name == AnalyticsCounterNames.SseEventsRelayed).All(k => k.Endpoint == "ep1" && k.Listener == "default"), "endpoint and listener");

                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "plain response");
                    Check.Equal(5L, CounterSum(h.Daemon.AnalyticsFlush.SnapshotUnflushed(), AnalyticsCounterNames.SseEventsRelayed, null), "a response that is not an event stream counts nothing");
                })
            };
            return new TestSuiteDescriptor(s, "v7 analytics counters at their sources (integration)", cases);
        }

        #endregion

        #region Private-Methods

        private static long CountEvents(string text)
        {
            SseEventCounter counter = default;
            counter.Observe(System.Text.Encoding.UTF8.GetBytes(text));
            return counter.Events;
        }

        private static long HistoryCounter(AnalyticsRollupSet set, string name, string listener, string tcpEndpoint)
        {
            return set.Counters.Where(kvp => kvp.Key.Name == name && kvp.Key.Listener == listener && kvp.Key.TcpEndpoint == tcpEndpoint).Sum(kvp => kvp.Value);
        }

        private static TcpSessionRecord Session(string listener, string tcpEndpoint)
        {
            DateTime now = DateTime.UtcNow;
            return new TcpSessionRecord
            {
                ListenerId = listener,
                TcpEndpointIdentifier = tcpEndpoint,
                ConnectedUtc = now.AddSeconds(-1),
                ClosedUtc = now
            };
        }

        private static long CounterSum(AnalyticsRollupSet set, string name, string? origin)
        {
            return set.Counters.Where(kvp => kvp.Key.Name == name && (origin == null || kvp.Key.Origin == origin)).Sum(kvp => kvp.Value);
        }

        #endregion
    }
}
