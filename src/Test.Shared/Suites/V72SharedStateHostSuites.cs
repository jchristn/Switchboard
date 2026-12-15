#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using SyslogLogging;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.SharedState;
    using Test.Shared.Harness;
    using Touchstone.Core;

    using static Test.Shared.PolicyTestKit;

    /// <summary>
    /// 7.2.0 SB-1: a shared state store supplied by the host (<see cref="SwitchboardHostOptions.SharedStateStore"/> and
    /// <see cref="SwitchboardHostOptions.LearnedAffinityStore"/>), the adapter that bounds and wraps it, and the learned
    /// affinity options for store failure (<see cref="AffinityPolicy.LearnedOnStoreFailure"/>), unavailable origins
    /// (<see cref="AffinityPolicy.LearnedOnOriginUnavailable"/>), and refresh cost
    /// (<see cref="AffinityPolicy.LearnedRefreshIntervalSeconds"/>). <see cref="Unit"/> is network-free;
    /// <see cref="Integration"/> runs two gateways (replicas) on one host store in front of two origins that issue and
    /// require a session header.
    /// </summary>
    public static class V72SharedStateHostSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get
            {
                return new List<TestSuiteDescriptor> { UnitSuite() };
            }
        }

        /// <summary>
        /// Integration suites (loopback ports, no Docker).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get
            {
                return new List<TestSuiteDescriptor> { IntegrationSuite() };
            }
        }

        #endregion

        #region Private-Members

        private const string SessionHeader = "Session-Id";
        private const string AdminToken = "sbadmin";

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            const string s = "V72Unit_HostSharedState";
            return new TestSuiteDescriptor(
                suiteId: s,
                displayName: "V7.2 Unit: host shared state store and learned affinity options (SB-1)",
                cases: new List<TestCaseDescriptor>
                {
                    AsyncCase(s, "HostStoreForBoth", "a host store serves shared rate limits and learned affinity; SharedState.Store is ignored", async () =>
                    {
                        DictionarySharedStateStore host = new DictionarySharedStateStore();
                        SwitchboardSettings settings = new SwitchboardSettings();
                        settings.SharedState.Store = SharedStateStoreEnum.Redis;
                        settings.SharedState.Redis.Endpoint = "127.0.0.1:1";
                        using GatewayService gateway = NewGateway(settings);
                        ISharedStateStore store = SharedStateBootstrap.Start(settings, gateway, null, host, null, 500);
                        try
                        {
                            Check.True(ReferenceEquals(store, gateway.SharedRateLimiter.Store), "rate limits use the returned store");
                            Check.True(ReferenceEquals(store, gateway.LearnedAffinity.Store), "learned affinity uses the same store");
                            Check.True(ReferenceEquals(host, HostOf(store)), "the store wraps the host store, not Redis");
                            Check.Equal("dictionary", store.Name, "named after the host store");

                            RateLimitPolicy limit = new RateLimitPolicy { Enabled = true, PermitLimit = 5, WindowSeconds = 60, Scope = RateLimitScopeEnum.Shared };
                            RateLimitDecision decision = await gateway.SharedRateLimiter.TryAcquireAsync("ep", "client", limit);
                            Check.True(decision.Allowed, "allowed");
                            Check.True(host.Increments > 0, "the rate limit counted in the host store");

                            Check.True(await gateway.LearnedAffinity.LearnAsync(LearningEndpoint(), "o1", "s-1", null, null), "learned");
                            Check.Equal(1, host.CountKeys("aff|"), "the learned entry is in the host store");
                        }
                        finally
                        {
                            SharedStateBootstrap.Stop(store);
                        }
                        Check.Equal(0, host.DisposeCount, "stop does not dispose the host store");
                    }),
                    AsyncCase(s, "AffinityStoreOnly", "LearnedAffinityStore alone moves only learned affinity", async () =>
                    {
                        DictionarySharedStateStore host = new DictionarySharedStateStore { Name = "sessions" };
                        SwitchboardSettings settings = new SwitchboardSettings();
                        using GatewayService gateway = NewGateway(settings);
                        ISharedStateStore store = SharedStateBootstrap.Start(settings, gateway, null, null, host, 500);
                        try
                        {
                            Check.Equal("memory", store.Name, "rate limits stay on the store named by the settings");
                            Check.True(ReferenceEquals(store, gateway.SharedRateLimiter.Store), "rate limiter store");
                            Check.True(ReferenceEquals(host, HostOf(gateway.LearnedAffinity.Store)), "learned affinity uses the host store");
                            await gateway.LearnedAffinity.LearnAsync(LearningEndpoint(), "o1", "s-1", null, null);
                            Check.Equal(1, host.CountKeys("aff|"), "learned into the host store");
                            RateLimitPolicy limit = new RateLimitPolicy { Enabled = true, PermitLimit = 5, WindowSeconds = 60, Scope = RateLimitScopeEnum.Shared };
                            await gateway.SharedRateLimiter.TryAcquireAsync("ep", "client", limit);
                            Check.Equal(0, host.Increments, "rate limits never reach the affinity store");
                        }
                        finally
                        {
                            SharedStateBootstrap.Stop(gateway.LearnedAffinity.Store);
                            SharedStateBootstrap.Stop(store);
                        }
                        Check.Equal(0, host.DisposeCount, "never disposed");
                    }),
                    Case(s, "SameStoreTwice", "the same host store for both options is wrapped once", () =>
                    {
                        DictionarySharedStateStore host = new DictionarySharedStateStore();
                        SwitchboardSettings settings = new SwitchboardSettings();
                        using GatewayService gateway = NewGateway(settings);
                        ISharedStateStore store = SharedStateBootstrap.Start(settings, gateway, null, host, host, 500);
                        Check.True(ReferenceEquals(store, gateway.LearnedAffinity.Store), "one wrapper");
                        SharedStateBootstrap.Stop(store);
                        Check.Equal(0, host.DisposeCount, "never disposed");
                    }),
                    AsyncCase(s, "AdapterTimeout", "a store that never completes fails within SharedStateStoreTimeoutMs", async () =>
                    {
                        DictionarySharedStateStore host = new DictionarySharedStateStore { Hang = true };
                        HostSharedStateStore adapter = new HostSharedStateStore(host, 100);
                        DateTime start = DateTime.UtcNow;
                        SharedStateStoreException? caught = null;
                        try { await adapter.GetAsync("aff|ep|digest"); }
                        catch (SharedStateStoreException e) { caught = e; }
                        TimeSpan elapsed = DateTime.UtcNow - start;
                        Check.True(caught != null, "failed with SharedStateStoreException");
                        Check.Equal("get", caught!.Operation, "operation named");
                        Check.True(caught.Message.Contains("timed out", StringComparison.Ordinal), "says it timed out");
                        Check.True(elapsed.TotalMilliseconds < 3000, "bounded (took " + elapsed.TotalMilliseconds + " ms)");
                        Check.False(await adapter.PingAsync(), "ping reports false instead of throwing");
                        Check.Equal(50, new HostSharedStateStore(host, 1).TimeoutMs, "timeout clamped up");
                        Check.Equal(60000, new HostSharedStateStore(host, Int32.MaxValue).TimeoutMs, "timeout clamped down");
                    }),
                    AsyncCase(s, "AdapterConvertsExceptions", "an InvalidOperationException becomes SharedStateStoreException without the host's message", async () =>
                    {
                        DictionarySharedStateStore host = new DictionarySharedStateStore { Name = "kv", Fail = true };
                        HostSharedStateStore adapter = new HostSharedStateStore(host, 500);
                        foreach (string op in new[] { "get", "set", "expire", "setnx", "incr", "del" })
                        {
                            SharedStateStoreException? caught = null;
                            try
                            {
                                switch (op)
                                {
                                    case "get": await adapter.GetAsync("aff|secret-key"); break;
                                    case "set": await adapter.SetAsync("aff|secret-key", "v", TimeSpan.FromSeconds(1)); break;
                                    case "expire": await adapter.RefreshAsync("aff|secret-key", TimeSpan.FromSeconds(1)); break;
                                    case "setnx": await adapter.SetIfAbsentAsync("aff|secret-key", "v", TimeSpan.FromSeconds(1)); break;
                                    case "incr": await adapter.IncrementAsync("aff|secret-key", 1, TimeSpan.FromSeconds(1)); break;
                                    default: await adapter.DeleteAsync("aff|secret-key"); break;
                                }
                            }
                            catch (SharedStateStoreException e) { caught = e; }
                            Check.True(caught != null, op + ": converted");
                            Check.Equal(op, caught!.Operation, op + ": operation");
                            Check.Equal("kv", caught.Store, op + ": store");
                            Check.False(caught.Message.Contains("secret-key", StringComparison.Ordinal), op + ": no key or host message");
                            Check.True(caught.InnerException == null, op + ": the host exception is not attached");
                        }
                        Check.False(adapter.IsAvailable, "IsAvailable read through");
                        Check.True(adapter.IsShared, "IsShared read through");
                    }),
                    AsyncCase(s, "AdapterCallerCancellation", "caller cancellation stays OperationCanceledException", async () =>
                    {
                        DictionarySharedStateStore host = new DictionarySharedStateStore { DelayMs = 10000 };
                        HostSharedStateStore adapter = new HostSharedStateStore(host, 60000);
                        using CancellationTokenSource cts = new CancellationTokenSource(100);
                        bool cancelled = false;
                        try { await adapter.GetAsync("k", cts.Token); }
                        catch (OperationCanceledException) { cancelled = true; }
                        Check.True(cancelled, "cancelled, not a store failure");

                        host.Hang = true;
                        using CancellationTokenSource cts2 = new CancellationTokenSource(100);
                        cancelled = false;
                        try { await adapter.SetAsync("k", "v", TimeSpan.FromSeconds(1), cts2.Token); }
                        catch (OperationCanceledException) { cancelled = true; }
                        Check.True(cancelled, "a store that ignores its token is still cancelled by the caller");

                        cancelled = false;
                        try { await adapter.DeleteAsync("k", new CancellationToken(true)); }
                        catch (OperationCanceledException) { cancelled = true; }
                        Check.True(cancelled, "an already-cancelled token");
                    }),
                    Case(s, "AdapterDisposeNoop", "Dispose of the adapter and of its telemetry wrapper does not reach the host store", () =>
                    {
                        DictionarySharedStateStore host = new DictionarySharedStateStore();
                        HostSharedStateStore adapter = new HostSharedStateStore(host, 500);
                        adapter.Dispose();
                        new InstrumentedSharedStateStore(new HostSharedStateStore(host, 500)).Dispose();
                        Check.Equal(0, host.DisposeCount, "not disposed");
                    }),
                    Case(s, "NameSanitization", "Name becomes [a-z0-9_-]{1,32}, else host", () =>
                    {
                        Check.Equal("host", HostSharedStateStore.SanitizeName(null), "null");
                        Check.Equal("host", HostSharedStateStore.SanitizeName(""), "empty");
                        Check.Equal("host", HostSharedStateStore.SanitizeName("   "), "white space");
                        Check.Equal("my-kv_1", HostSharedStateStore.SanitizeName("My-KV_1"), "lower case");
                        Check.Equal("host", HostSharedStateStore.SanitizeName("kv store"), "space");
                        Check.Equal("host", HostSharedStateStore.SanitizeName("kv:main"), "colon");
                        Check.Equal("host", HostSharedStateStore.SanitizeName("kvé"), "non-ASCII");
                        string longName = new string('a', 40);
                        Check.Equal(new string('a', 32), HostSharedStateStore.SanitizeName(longName), "cut to 32");
                        Check.Equal("host:my-kv_1", HostSharedStateStore.DisplayName(new DictionarySharedStateStore { Name = "My-KV_1" }), "display name");
                        Check.True(HostSharedStateStore.DisplayName(null) == null, "no store, no display name");
                        Check.Equal("host", new HostSharedStateStore(new DictionarySharedStateStore { Name = "" }, 500).Name, "adapter name");
                        Check.Equal("host", new InstrumentedSharedStateStore(new HostSharedStateStore(new DictionarySharedStateStore { Name = "bad name" }, 500)).Name, "telemetry label");
                    }),
                    Case(s, "ValidatorFollowsIsShared", "SharedStateNotShared follows IsShared of the effective store, for both overloads", () =>
                    {
                        ApiEndpointConfig config = new ApiEndpointConfig { Identifier = "e" };
                        config.Affinity.LearnFromResponseHeader = "Session-Id";
                        config.RateLimit.Enabled = true;
                        config.RateLimit.Scope = RateLimitScopeEnum.Shared;
                        Check.Equal(2, SharedStateValidator.Warnings(false, config).Count, "not shared: both warned");
                        Check.Equal(0, SharedStateValidator.Warnings(true, config).Count, "shared: none");
                        Check.Equal(2, SharedStateValidator.Warnings(SharedStateStoreEnum.Memory, config).Count, "enum overload: Memory");
                        Check.Equal(0, SharedStateValidator.Warnings(SharedStateStoreEnum.Redis, config).Count, "enum overload: Redis");
                        Check.Equal(1, SharedStateValidator.Warnings(true, false, config).Count, "affinity store not shared");
                        Check.True(SharedStateValidator.Warnings(true, false, config)[0].StartsWith("Affinity.", StringComparison.Ordinal), "the affinity warning");
                        Check.True(SharedStateValidator.Warnings(false, true, config)[0].StartsWith("RateLimit.", StringComparison.Ordinal), "the rate limit warning");

                        SwitchboardSettings memory = new SwitchboardSettings();
                        Check.Equal(0, ValidateOne(config, memory, true, true).Count(i => i.Code == SharedStateValidator.WarningCode), "a shared host store over Memory settings: no warning");
                        SwitchboardSettings redis = new SwitchboardSettings();
                        redis.SharedState.Store = SharedStateStoreEnum.Redis;
                        Check.Equal(2, ValidateOne(config, redis, false, false).Count(i => i.Code == SharedStateValidator.WarningCode), "an unshared host store over Redis settings: warned");
                        Check.Equal(2, ValidateOne(config, memory, null, null).Count(i => i.Code == SharedStateValidator.WarningCode), "no host store: from the settings, as before");
                    }),
                    Case(s, "RefreshIntervalClamp", "LearnedRefreshIntervalSeconds is clamped to 0 through 302400", () =>
                    {
                        AffinityPolicy a = new AffinityPolicy();
                        Check.Equal(0, a.LearnedRefreshIntervalSeconds, "default 0");
                        a.LearnedRefreshIntervalSeconds = -5;
                        Check.Equal(0, a.LearnedRefreshIntervalSeconds, "clamped up");
                        a.LearnedRefreshIntervalSeconds = Int32.MaxValue;
                        Check.Equal(302400, a.LearnedRefreshIntervalSeconds, "clamped down");
                    }),
                    Case(s, "RefreshIntervalValidation", "InvalidLearnedRefreshInterval when the interval is not under half the TTL", () =>
                    {
                        AffinityPolicy a = new AffinityPolicy { LearnedTtlSeconds = 300 };
                        a.LearnedRefreshIntervalSeconds = 149;
                        Check.Equal(0, PolicyValidator.ValidateLearnedRefreshInterval(a).Count, "149 of 300 is fine");
                        a.LearnedRefreshIntervalSeconds = 150;
                        Check.Equal(1, PolicyValidator.ValidateLearnedRefreshInterval(a).Count, "150 of 300 is not under half");
                        a.LearnedRefreshIntervalSeconds = 0;
                        Check.Equal(0, PolicyValidator.ValidateLearnedRefreshInterval(a).Count, "0 is always fine");
                        a.LearnedTtlSeconds = 1;
                        a.LearnedRefreshIntervalSeconds = 1;
                        Check.Equal(1, PolicyValidator.ValidateLearnedRefreshInterval(a).Count, "1 of 1");

                        ApiEndpointConfig config = new ApiEndpointConfig { Identifier = "e" };
                        config.Affinity.LearnFromResponseHeader = "Session-Id";
                        config.Affinity.LearnedRefreshIntervalSeconds = 200;
                        List<ConfigurationIssue> issues = ValidateOne(config, new SwitchboardSettings(), true, true);
                        ConfigurationIssue? issue = issues.FirstOrDefault(i => i.Code == PolicyValidator.InvalidLearnedRefreshIntervalCode);
                        Check.True(issue != null, "reported by /config/validate with its own code");
                        Check.False(issue!.IsWarning, "an error");
                        Check.False(issues.Any(i => i.Code == "InvalidEndpointPolicy"), "not also reported as InvalidEndpointPolicy");
                        Check.Equal(0, PolicyValidator.ValidateEndpoint(config).Count, "ValidateEndpoint leaves it to its own code");
                    }),
                    AsyncCase(s, "RefreshIntervalOneWrite", "N hits inside the interval make one store write", async () =>
                    {
                        ManualClock clock = new ManualClock();
                        DictionarySharedStateStore host = new DictionarySharedStateStore(clock.Func());
                        LearnedAffinityService svc = new LearnedAffinityService(new HostSharedStateStore(host, 500), null, clock.Func());
                        ApiEndpoint ep = LearningEndpoint();
                        ep.Affinity.LearnedTtlSeconds = 300;
                        ep.Affinity.LearnedRefreshIntervalSeconds = 60;
                        // Recorded by another replica: this one has not written it.
                        await host.SetAsync(SharedStateKeys.Affinity("mcp", "s-1"), "o2", TimeSpan.FromSeconds(300));
                        int before = host.Refreshes;
                        OriginSelection hit = new OriginSelection { Reason = SelectionReasonEnum.Learned };
                        for (int i = 0; i < 10; i++)
                        {
                            Check.True(await svc.OnSelectedAsync(ep, "s-1", "o2", hit, false), "hit " + i);
                            clock.Advance(5);
                        }
                        await Task.Delay(50);
                        Check.Equal(1, host.Refreshes - before, "one write for ten hits within 60 seconds");

                        clock.Advance(20);
                        Check.True(await svc.OnSelectedAsync(ep, "s-1", "o2", hit, false), "hit after the interval");
                        await Task.Delay(50);
                        Check.Equal(2, host.Refreshes - before, "the interval passed: written again");

                        ep.Affinity.LearnedRefreshIntervalSeconds = 0;
                        for (int i = 0; i < 3; i++) await svc.OnSelectedAsync(ep, "s-1", "o2", hit, false);
                        await Task.Delay(50);
                        Check.Equal(5, host.Refreshes - before, "0 writes on every hit, as in 7.1.0");

                        ep.Affinity.LearnedRefreshIntervalSeconds = 200;
                        for (int i = 0; i < 3; i++) await svc.OnSelectedAsync(ep, "s-1", "o2", hit, false);
                        await Task.Delay(50);
                        Check.Equal(8, host.Refreshes - before, "an interval not under half the TTL is not used");

                        svc.MaxTrackedSessions = 0;
                        ep.Affinity.LearnedRefreshIntervalSeconds = 60;
                        await host.SetAsync(SharedStateKeys.Affinity("mcp", "s-2"), "o1", TimeSpan.FromSeconds(300));
                        int untrackedBefore = host.Refreshes;
                        for (int i = 0; i < 3; i++) await svc.OnSelectedAsync(ep, "s-2", "o1", hit, false);
                        await Task.Delay(50);
                        Check.Equal(3, host.Refreshes - untrackedBefore, "untracked keys refresh on every hit");
                    }),
                    AsyncCase(s, "StoreFailureBalance", "Balance: a failing store is a miss", async () =>
                    {
                        DictionarySharedStateStore host = new DictionarySharedStateStore();
                        LearnedAffinityService svc = new LearnedAffinityService(new HostSharedStateStore(host, 500));
                        ApiEndpoint ep = LearningEndpoint();
                        await svc.LearnAsync(ep, "o1", "s-1", null, null);
                        host.Fail = true;
                        LearnedLookup lookup = await svc.LookupForRequestAsync(ep, "s-1");
                        Check.True(lookup.Origin == null, "miss");
                        Check.True(lookup.StoreFailed, "failure noted");
                        Check.False(lookup.Reject, "not rejected");
                        Check.False(lookup.FromLocalMemory, "not from memory");
                        host.Fail = false;
                        host.Available = false;
                        int gets = host.Gets;
                        Check.Equal("o1", (await svc.LookupForRequestAsync(ep, "s-1")).Origin, "Balance still asks a store that reports itself unavailable, as 7.1.0 did");
                        Check.Equal(gets + 1, host.Gets, "asked");
                    }),
                    AsyncCase(s, "StoreFailureLocalFallback", "LocalFallback: this instance's own unexpired entries route through a store failure", async () =>
                    {
                        ManualClock clock = new ManualClock();
                        DictionarySharedStateStore host = new DictionarySharedStateStore(clock.Func());
                        LearnedAffinityService svc = new LearnedAffinityService(new HostSharedStateStore(host, 500), null, clock.Func());
                        ApiEndpoint ep = LearningEndpoint();
                        ep.Affinity.LearnedOnStoreFailure = LearnedStoreFailureEnum.LocalFallback;
                        ep.Affinity.LearnedTtlSeconds = 60;
                        await svc.LearnAsync(ep, "o1", "s-1", null, null);
                        host.Fail = true;

                        LearnedLookup lookup = await svc.LookupForRequestAsync(ep, "s-1");
                        Check.Equal("o1", lookup.Origin, "routed from memory");
                        Check.True(lookup.FromLocalMemory && lookup.StoreFailed, "marked as a local fallback");
                        Check.True(await svc.OnSelectedForRequestAsync(ep, "s-1", lookup, new OriginSelection { Reason = SelectionReasonEnum.Learned }, false), "counted as a hit (outcome local_fallback)");
                        Check.True((await svc.LookupForRequestAsync(ep, "s-9")).Origin == null, "an unknown key balances");

                        Check.False(await svc.LearnAsync(ep, "o2", "s-2", null, null), "the store write fails");
                        Check.Equal("o2", (await svc.LookupForRequestAsync(ep, "s-2")).Origin, "but the instance remembers it");

                        clock.Advance(61);
                        Check.True((await svc.LookupForRequestAsync(ep, "s-1")).Origin == null, "an expired local entry is not used");

                        host.Fail = false;
                        host.Available = false;
                        await svc.LearnAsync(ep, "o1", "s-3", null, null);
                        int gets = host.Gets;
                        LearnedLookup unavailable = await svc.LookupForRequestAsync(ep, "s-3");
                        Check.True(unavailable.StoreFailed && unavailable.FromLocalMemory, "IsAvailable false counts as a failure");
                        Check.Equal(gets, host.Gets, "without asking the store");
                    }),
                    AsyncCase(s, "StoreFailureReject503", "Reject503: a keyed lookup with a failing store asks for a 503", async () =>
                    {
                        DictionarySharedStateStore host = new DictionarySharedStateStore();
                        LearnedAffinityService svc = new LearnedAffinityService(new HostSharedStateStore(host, 500));
                        ApiEndpoint ep = LearningEndpoint();
                        ep.Affinity.LearnedOnStoreFailure = LearnedStoreFailureEnum.Reject503;
                        Check.False((await svc.LookupForRequestAsync(ep, "s-1")).Reject, "a working store never rejects");
                        Check.False((await svc.LookupForRequestAsync(ep, null)).Reject, "no key, no lookup");
                        host.Fail = true;
                        Check.True((await svc.LookupForRequestAsync(ep, "s-1")).Reject, "rejected while failing");
                        Check.False((await svc.LookupForRequestAsync(ep, null)).Reject, "a request without a key is unaffected");
                        host.Fail = false;
                        host.Available = false;
                        Check.True((await svc.LookupForRequestAsync(ep, "s-1")).Reject, "rejected while unavailable");
                        host.Hang = true;
                        host.Available = true;
                        LearnedAffinityService bounded = new LearnedAffinityService(new HostSharedStateStore(host, 100));
                        DateTime start = DateTime.UtcNow;
                        Check.True((await bounded.LookupForRequestAsync(ep, "s-1")).Reject, "a timeout is a failure");
                        Check.True((DateTime.UtcNow - start).TotalSeconds < 3, "bounded");
                    }),
                    AsyncCase(s, "ClientCancellationNotAFailure", "client cancellation during a lookup throws instead of counting as a store failure", async () =>
                    {
                        DictionarySharedStateStore host = new DictionarySharedStateStore { DelayMs = 10000 };
                        LearnedAffinityService svc = new LearnedAffinityService(new HostSharedStateStore(host, 60000));
                        ApiEndpoint ep = LearningEndpoint();
                        ep.Affinity.LearnedOnStoreFailure = LearnedStoreFailureEnum.Reject503;
                        using CancellationTokenSource cts = new CancellationTokenSource(100);
                        bool cancelled = false;
                        try { await svc.LookupForRequestAsync(ep, "s-1", cts.Token); }
                        catch (OperationCanceledException) { cancelled = true; }
                        Check.True(cancelled, "cancelled, not rejected");
                    }),
                    AsyncCase(s, "OriginUnavailableForgetKeep", "LearnedOnOriginUnavailable: Forget removes the entry, Keep leaves it", async () =>
                    {
                        foreach (LearnedUnavailableEnum mode in new[] { LearnedUnavailableEnum.Forget, LearnedUnavailableEnum.Keep })
                        {
                            DictionarySharedStateStore host = new DictionarySharedStateStore();
                            LearnedAffinityService svc = new LearnedAffinityService(new HostSharedStateStore(host, 500));
                            ApiEndpoint ep = LearningEndpoint();
                            ep.Affinity.LearnedOnOriginUnavailable = mode;
                            await svc.LearnAsync(ep, "o1", "s-1", null, null);
                            LearnedLookup lookup = await svc.LookupForRequestAsync(ep, "s-1");
                            OriginSelection fallback = new OriginSelection { Reason = SelectionReasonEnum.LoadBalancer, LearnedOriginUnavailable = true };
                            Check.False(await svc.OnSelectedForRequestAsync(ep, "s-1", lookup, fallback, false), mode + ": not a hit");
                            int expected = mode == LearnedUnavailableEnum.Forget ? 0 : 1;
                            Check.Equal(expected, host.CountKeys("aff|"), mode + ": entries left");
                            Check.Equal(mode == LearnedUnavailableEnum.Forget ? null : "o1", await svc.LookupAsync("mcp", "s-1"), mode + ": lookup afterwards");
                        }
                    }),
                    Case(s, "Defaults", "a new AffinityPolicy and SwitchboardHostOptions keep the 7.1.0 behavior", () =>
                    {
                        AffinityPolicy a = new AffinityPolicy();
                        Check.Equal(LearnedStoreFailureEnum.Balance, a.LearnedOnStoreFailure, "store failure");
                        Check.Equal(LearnedUnavailableEnum.Forget, a.LearnedOnOriginUnavailable, "origin unavailable");
                        Check.Equal(0, a.LearnedRefreshIntervalSeconds, "refresh interval");
                        SwitchboardHostOptions o = new SwitchboardHostOptions();
                        Check.True(o.SharedStateStore == null, "no host store");
                        Check.True(o.LearnedAffinityStore == null, "no affinity store");
                        Check.Equal(500, o.SharedStateStoreTimeoutMs, "timeout");
                        o.SharedStateStoreTimeoutMs = 1;
                        Check.Equal(50, o.SharedStateStoreTimeoutMs, "clamped up");
                        o.SharedStateStoreTimeoutMs = 1000000;
                        Check.Equal(60000, o.SharedStateStoreTimeoutMs, "clamped down");

                        AffinityPolicy old = JsonSerializer.Deserialize<AffinityPolicy>("{\"LearnFromResponseHeader\":\"Session-Id\",\"LearnedTtlSeconds\":60}")!;
                        Check.Equal(LearnedStoreFailureEnum.Balance, old.LearnedOnStoreFailure, "7.1.0 JSON: store failure default");
                        Check.Equal(LearnedUnavailableEnum.Forget, old.LearnedOnOriginUnavailable, "7.1.0 JSON: unavailable default");
                        Check.Equal(0, old.LearnedRefreshIntervalSeconds, "7.1.0 JSON: refresh default");

                        AffinityPolicy set = JsonSerializer.Deserialize<AffinityPolicy>("{\"LearnedOnStoreFailure\":\"LocalFallback\",\"LearnedOnOriginUnavailable\":\"Keep\",\"LearnedRefreshIntervalSeconds\":30}")!;
                        Check.Equal(LearnedStoreFailureEnum.LocalFallback, set.LearnedOnStoreFailure, "string enum read");
                        Check.Equal(LearnedUnavailableEnum.Keep, set.LearnedOnOriginUnavailable, "string enum read");
                        string json = JsonSerializer.Serialize(set);
                        Check.True(json.Contains("\"LocalFallback\"", StringComparison.Ordinal) && json.Contains("\"Keep\"", StringComparison.Ordinal), "written as strings");
                        Check.Equal(LearnedStoreFailureEnum.Reject503, JsonSerializer.Deserialize<AffinityPolicy>("{\"LearnedOnStoreFailure\":\"Reject503\"}")!.LearnedOnStoreFailure, "Reject503");

                        ApiEndpoint ep = new ApiEndpoint { Identifier = "e" };
                        ep.Affinity.LearnedOnStoreFailure = LearnedStoreFailureEnum.Reject503;
                        ep.Affinity.LearnedOnOriginUnavailable = LearnedUnavailableEnum.Keep;
                        ep.Affinity.LearnedRefreshIntervalSeconds = 20;
                        ApiEndpointConfig config = new ApiEndpointConfig { Identifier = "e" };
                        PolicyCloner.CopyEndpointPolicies(ep, config);
                        Check.Equal(LearnedStoreFailureEnum.Reject503, config.Affinity.LearnedOnStoreFailure, "cloned store failure");
                        Check.Equal(LearnedUnavailableEnum.Keep, config.Affinity.LearnedOnOriginUnavailable, "cloned unavailable");
                        Check.Equal(20, config.Affinity.LearnedRefreshIntervalSeconds, "cloned refresh");
                    }),
                    AsyncCase(s, "SampleKeyValueStore", "the guide's KeyValueSharedStateStore keeps the store contract over a key-value client", async () =>
                    {
                        ManualClock clock = new ManualClock();
                        FakeKeyValueClient kv = new FakeKeyValueClient(clock.Func());
                        ISharedStateStore store = new InstrumentedSharedStateStore(new HostSharedStateStore(new SampleGateway.KeyValueSharedStateStore(kv), 500));
                        Check.Equal("kv", store.Name, "name");
                        Check.True(store.IsShared && store.IsAvailable, "shared and available");
                        Check.True(await store.PingAsync(), "ping");
                        await store.SetAsync("aff|ep|d", "o1", TimeSpan.FromSeconds(10));
                        Check.Equal("o1", await store.GetAsync("aff|ep|d"), "get");
                        Check.True(kv.Keys.All(k => k.StartsWith("gateway-prod:", StringComparison.Ordinal)), "the host prefixes its keys");
                        Check.False(await store.SetIfAbsentAsync("aff|ep|d", "o2", TimeSpan.FromSeconds(10)), "setnx on a present key");
                        Check.Equal(1L, await store.IncrementAsync("rl|c", 1, TimeSpan.FromSeconds(10)), "counter created");
                        clock.Advance(6);
                        Check.Equal(2L, await store.IncrementAsync("rl|c", 1, TimeSpan.FromSeconds(10)), "counter incremented");
                        clock.Advance(5);
                        Check.Equal(1L, await store.IncrementAsync("rl|c", 1, TimeSpan.FromSeconds(10)), "the first expiry was kept, not extended");
                        Check.True(await store.DeleteAsync("aff|ep|d"), "deleted");
                        Check.True(await store.GetAsync("aff|ep|d") == null, "gone");
                        kv.Connected = false;
                        Check.False(store.IsAvailable, "IsAvailable follows the client");
                        Check.False(await store.PingAsync(), "ping fails quietly");
                    }),
                    Case(s, "TelemetryLabels", "the new outcome and rejection labels", () =>
                    {
                        Check.Equal("local_fallback", Switchboard.Core.Telemetry.SharedStateTelemetry.LearnedOutcome.LocalFallback, "outcome");
                        Check.Equal("affinity_store_unavailable", Switchboard.Core.Telemetry.TelemetryLabels.Policy.AffinityStoreUnavailable, "rejection policy");
                    })
                });
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            const string s = "V72Int_HostSharedState";
            return new TestSuiteDescriptor(
                suiteId: s,
                displayName: "V7.2 Integration: learned affinity across replicas on a host store (SB-1)",
                cases: new List<TestCaseDescriptor>
                {
                    ReplicasCase(s, "SessionFollowsAcrossReplicas", "a session opened through replica 1 reaches its origin through either replica (50 alternating requests, no 404)", shared: true, null, async r =>
                    {
                        (string session, string issuer) = await r.InitializeAsync(r.H1, null);
                        int notFound = 0;
                        for (int i = 0; i < 50; i++)
                        {
                            V6Response resp = await CallAsync(i % 2 == 0 ? r.H2 : r.H1, HttpMethod.Get, session);
                            if (resp.Status == 404) notFound++;
                            else Check.Equal(issuer, resp.Header("X-Origin"), "request " + i);
                        }
                        Check.Equal(0, notFound, "no misrouted request");
                        Check.Equal(1, r.Store!.CountKeys("aff|"), "one entry in the host store");
                    }),
                    ReplicasCase(s, "MemoryStoresMisroute", "the same with Memory stores misroutes some requests (the test is sensitive)", shared: false, null, async r =>
                    {
                        (string session, _) = await r.InitializeAsync(r.H1, null);
                        int notFound = 0;
                        for (int i = 0; i < 50; i++)
                        {
                            V6Response resp = await CallAsync(i % 2 == 0 ? r.H2 : r.H1, HttpMethod.Get, session);
                            if (resp.Status == 404) notFound++;
                        }
                        Check.True(notFound > 0, "replica 2 learned nothing, so some requests reached the wrong origin (" + notFound + " of 50)");
                    }),
                    ReplicasCase(s, "UnhealthyOnOneReplicaForget", "Forget: an origin unhealthy on replica 2 only removes the entry for both", shared: true, ep => ep.Affinity.LearnedOnOriginUnavailable = LearnedUnavailableEnum.Forget, async r =>
                    {
                        (string session, _) = await r.InitializeAsync(r.H1, "o1");
                        r.O1.SetHealthy(2, false);
                        await WaitForHealthAsync(r.H2, "o1", false);
                        V6Response moved = await CallAsync(r.H2, HttpMethod.Get, session);
                        Check.Equal("o2", moved.Header("X-Origin"), "replica 2 balanced to the other origin");
                        Check.Equal(0, r.Store!.CountKeys("aff|"), "the entry was removed from the shared store");
                        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < 4; i++) seen.Add((await CallAsync(r.H1, HttpMethod.Get, session)).Header("X-Origin") ?? "");
                        Check.Equal(2, seen.Count, "replica 1 balances the session now");
                    }),
                    ReplicasCase(s, "UnhealthyOnOneReplicaKeep", "Keep: an origin unhealthy on replica 2 only keeps the entry; replica 1 still routes to it", shared: true, ep => ep.Affinity.LearnedOnOriginUnavailable = LearnedUnavailableEnum.Keep, async r =>
                    {
                        (string session, _) = await r.InitializeAsync(r.H1, "o1");
                        r.O1.SetHealthy(2, false);
                        await WaitForHealthAsync(r.H2, "o1", false);
                        V6Response moved = await CallAsync(r.H2, HttpMethod.Get, session);
                        Check.Equal("o2", moved.Header("X-Origin"), "replica 2 balanced to the other origin");
                        Check.Equal(1, r.Store!.CountKeys("aff|"), "the entry is kept");
                        for (int i = 0; i < 6; i++)
                        {
                            V6Response resp = await CallAsync(r.H1, HttpMethod.Get, session);
                            V6IntKit.Status(200, resp, "replica 1 request " + i);
                            Check.Equal("o1", resp.Header("X-Origin"), "replica 1 still routes to the origin " + i);
                        }
                        r.O1.SetHealthy(2, true);
                        await WaitForHealthAsync(r.H2, "o1", true);
                        Check.Equal("o1", (await CallAsync(r.H2, HttpMethod.Get, session)).Header("X-Origin"), "replica 2 returns the session to its origin once it recovers");
                    }),
                    ReplicasCase(s, "DrainingPinsHoldThenMove", "a draining origin keeps its pins until Affinity.DrainTimeoutMs, then they move", shared: true, ep => ep.Affinity.DrainTimeoutMs = 3000, async r =>
                    {
                        (string session, _) = await r.InitializeAsync(r.H1, "o1");
                        await r.H2.Daemon!.Origins.DrainAsync("o1");
                        V6Response held = await CallAsync(r.H2, HttpMethod.Get, session);
                        V6IntKit.Status(200, held, "pinned while draining");
                        Check.Equal("o1", held.Header("X-Origin"), "the pin holds");
                        await Task.Delay(4000);
                        V6Response moved = await CallAsync(r.H2, HttpMethod.Get, session);
                        Check.Equal("o2", moved.Header("X-Origin"), "after the deadline the pin moves");
                        Check.Equal(0, r.Store!.CountKeys("aff|"), "and the entry is gone (Forget)");
                    }),
                    ReplicasCase(s, "StoreFailingBalance", "Balance: with the store failing, keyed requests are balanced", shared: true, null, async r =>
                    {
                        (string session, _) = await r.InitializeAsync(r.H1, null);
                        r.Store!.Fail = true;
                        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < 4; i++) seen.Add((await CallAsync(r.H1, HttpMethod.Get, session)).Header("X-Origin") ?? "");
                        Check.Equal(2, seen.Count, "both origins reached");
                    }),
                    ReplicasCase(s, "StoreFailingLocalFallback", "LocalFallback: with the store failing, the replica that learned the session keeps routing it", shared: true, ep => ep.Affinity.LearnedOnStoreFailure = LearnedStoreFailureEnum.LocalFallback, async r =>
                    {
                        (string session, string issuer) = await r.InitializeAsync(r.H1, null);
                        r.Store!.Fail = true;
                        for (int i = 0; i < 10; i++)
                        {
                            V6Response resp = await CallAsync(r.H1, HttpMethod.Get, session);
                            V6IntKit.Status(200, resp, "request " + i);
                            Check.Equal(issuer, resp.Header("X-Origin"), "routed from memory " + i);
                        }
                        V6Response unkeyed = await r.PostAsync(r.H2);
                        V6IntKit.Status(200, unkeyed, "an unkeyed request on the other replica");
                    }),
                    ReplicasCase(s, "StoreFailingReject503", "Reject503: with the store failing, keyed requests get 503 with Retry-After, unkeyed ones 200", shared: true, ep => ep.Affinity.LearnedOnStoreFailure = LearnedStoreFailureEnum.Reject503, async r =>
                    {
                        (string session, _) = await r.InitializeAsync(r.H1, null);
                        r.Store!.Fail = true;
                        for (int i = 0; i < 3; i++)
                        {
                            V6Response rejected = await CallAsync(i % 2 == 0 ? r.H1 : r.H2, HttpMethod.Get, session);
                            V6IntKit.Status(503, rejected, "keyed request " + i);
                            Check.Equal("1", rejected.Header("Retry-After"), "Retry-After");
                            Check.True(rejected.Header("X-Origin") == null, "never reached an origin");
                        }
                        V6IntKit.Status(200, await r.PostAsync(r.H1), "unkeyed request");
                        r.Store.Fail = false;
                        V6IntKit.Status(200, await CallAsync(r.H2, HttpMethod.Get, session), "the store is back: routed again");
                    }),
                    ReplicasCase(s, "DeleteRemovesEntry", "DELETE with the session value removes the entry from the shared store", shared: true, null, async r =>
                    {
                        (string session, string issuer) = await r.InitializeAsync(r.H1, null);
                        Check.Equal(1, r.Store!.CountKeys("aff|"), "recorded");
                        V6Response del = await CallAsync(r.H2, HttpMethod.Delete, session);
                        V6IntKit.Status(200, del, "DELETE proxied");
                        Check.Equal(issuer, del.Header("X-Origin"), "to the issuer");
                        Check.Equal(0, r.Store.CountKeys("aff|"), "removed");
                    }),
                    ReplicasCase(s, "StopAndDisposeLeaveStoreUsable", "StopAsync and Dispose leave the host store usable and undisposed", shared: true, null, async r =>
                    {
                        await r.InitializeAsync(r.H1, null);
                        await r.H1.Daemon!.StopAsync();
                        Check.Equal(0, r.Store!.DisposeCount, "StopAsync did not dispose it");
                        r.H1.Dispose();
                        Check.Equal(0, r.Store.DisposeCount, "Dispose did not dispose it");
                        await r.Store.SetAsync("k", "v", TimeSpan.FromSeconds(10));
                        Check.Equal("v", await r.Store.GetAsync("k"), "still usable");
                        Check.Equal(1, r.Store.CountKeys("aff|"), "entries kept");
                        V6Response other = await r.PostAsync(r.H2);
                        V6IntKit.Status(200, other, "the other replica still uses it");
                    }),
                    new TestCaseDescriptor(suiteId: s, caseId: "ManagementReportsHostStore", displayName: "GET /settings reports host:<Name> and the note; /config/validate judges sharing by the host store", executeAsync: async ct =>
                    {
                        using SessionOrigin o1 = new SessionOrigin("o1");
                        using SessionOrigin o2 = new SessionOrigin("o2");
                        DictionarySharedStateStore store = new DictionarySharedStateStore { Name = "Kv-Main", IsShared = false };
                        using ProxyHarness h = Replica(o1, o2, store, 1, null, management: true);
                        await h.StartAsync(ct);
                        V6Response settings = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/settings"), HttpMethod.Get, null, null, "Authorization", "Bearer " + AdminToken);
                        V6IntKit.Status(200, settings, "GET /settings");
                        using (JsonDocument doc = JsonDocument.Parse(settings.Body))
                        {
                            Check.Equal("host:kv-main", doc.RootElement.GetProperty("sharedStateStoreInUse").GetString(), "store reported");
                            Check.Equal("host:kv-main", doc.RootElement.GetProperty("learnedAffinityStoreInUse").GetString(), "affinity store reported");
                            Check.True((doc.RootElement.GetProperty("restartRequiredNote").GetString() ?? "").Contains("host:kv-main", StringComparison.Ordinal), "the note names the store");
                        }
                        V6Response validate = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/config/validate"), HttpMethod.Post, null, null, "Authorization", "Bearer " + AdminToken);
                        V6IntKit.Status(200, validate, "POST /config/validate");
                        Check.True(validate.Body.Contains(SharedStateValidator.WarningCode, StringComparison.Ordinal), "an unshared host store warns");
                    }),
                    new TestCaseDescriptor(suiteId: s, caseId: "ManagementWithoutHostStore", displayName: "without a host store GET /settings is unchanged and a shared host store does not warn", executeAsync: async ct =>
                    {
                        using SessionOrigin o1 = new SessionOrigin("o1");
                        using SessionOrigin o2 = new SessionOrigin("o2");
                        using (ProxyHarness plain = Replica(o1, o2, null, 1, null, management: true))
                        {
                            await plain.StartAsync(ct);
                            V6Response settings = await V6IntKit.SendUrlAsync(plain.ManagementUrl("/_sb/v1.0/settings"), HttpMethod.Get, null, null, "Authorization", "Bearer " + AdminToken);
                            V6IntKit.Status(200, settings, "GET /settings");
                            Check.False(settings.Body.Contains("sharedStateStoreInUse", StringComparison.Ordinal), "no store field");
                            Check.False(settings.Body.Contains("restartRequiredNote", StringComparison.Ordinal), "no note");
                        }
                        using (ProxyHarness shared = Replica(o1, o2, new DictionarySharedStateStore(), 1, null, management: true))
                        {
                            await shared.StartAsync(ct);
                            V6Response validate = await V6IntKit.SendUrlAsync(shared.ManagementUrl("/_sb/v1.0/config/validate"), HttpMethod.Post, null, null, "Authorization", "Bearer " + AdminToken);
                            V6IntKit.Status(200, validate, "POST /config/validate");
                            Check.False(validate.Body.Contains(SharedStateValidator.WarningCode, StringComparison.Ordinal), "a shared host store over Memory settings does not warn");
                        }
                    })
                });
        }

        #endregion

        #region Helpers

        private static GatewayService NewGateway(SwitchboardSettings settings)
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            return new GatewayService(settings, new SwitchboardCallbacks(), logging, new SerializationHelper.Serializer());
        }

        private static ISharedStateStore? HostOf(ISharedStateStore store)
        {
            ISharedStateStore inner = store is InstrumentedSharedStateStore instrumented ? instrumented.Inner : store;
            return inner is HostSharedStateStore adapter ? adapter.Inner : null;
        }

        private static ApiEndpoint LearningEndpoint()
        {
            ApiEndpoint ep = new ApiEndpoint
            {
                Identifier = "mcp",
                LoadBalancing = LoadBalancingMode.RoundRobin,
                OriginServers = new List<string> { "o1", "o2" }
            };
            ep.Affinity.LearnFromResponseHeader = SessionHeader;
            return ep;
        }

        private static List<ConfigurationIssue> ValidateOne(ApiEndpointConfig endpoint, SwitchboardSettings settings, bool? storeShared, bool? affinityShared)
        {
            return ConfigurationValidator.Validate(
                new List<ApiEndpointConfig> { endpoint },
                new List<OriginServerConfig>(),
                new List<EndpointRoute> { new EndpointRoute(endpoint.Identifier, "GET", "/x") },
                new List<EndpointOriginMapping>(),
                new List<TcpEndpointConfig>(),
                settings,
                new SwitchboardCallbacks(),
                storeShared,
                affinityShared);
        }

        // Two replicas (gateways) in front of the same two origins. With shared true both use one DictionarySharedStateStore
        // as their host store; with false each builds its own Memory store from the settings.
        private static TestCaseDescriptor ReplicasCase(string suiteId, string caseId, string name, bool shared, Action<ApiEndpoint>? policy, Func<Replicas, Task> body)
        {
            return new TestCaseDescriptor(suiteId: suiteId, caseId: caseId, displayName: name, executeAsync: async ct =>
            {
                using SessionOrigin o1 = new SessionOrigin("o1");
                using SessionOrigin o2 = new SessionOrigin("o2");
                DictionarySharedStateStore? store = shared ? new DictionarySharedStateStore() : null;
                using ProxyHarness h1 = Replica(o1, o2, store, 1, policy);
                using ProxyHarness h2 = Replica(o1, o2, store, 2, policy);
                await h1.StartAsync(ct).ConfigureAwait(false);
                await h2.StartAsync(ct).ConfigureAwait(false);
                await body(new Replicas(h1, h2, o1, o2, store)).ConfigureAwait(false);
                if (store != null) Check.Equal(0, store.DisposeCount, "no replica disposed the host store");
            });
        }

        private static ProxyHarness Replica(SessionOrigin o1, SessionOrigin o2, DictionarySharedStateStore? store, int replica, Action<ApiEndpoint>? policy, bool management = false)
        {
            SwitchboardHostOptions? options = store == null ? null : new SwitchboardHostOptions
            {
                SharedStateStore = store,
                SettingsFilePath = null
            };
            return new ProxyHarness(V6IntKit.Names(2), enableManagement: management, hostOptions: options, configure: settings =>
            {
                ApiEndpoint ep = V6IntKit.Endpoint("mcp", "o1", "/mcp");
                V6IntKit.Routes(ep, "POST", "/mcp");
                V6IntKit.Routes(ep, "DELETE", "/mcp");
                ep.OriginServers = new List<string> { "o1", "o2" };
                ep.Affinity.LearnFromResponseHeader = SessionHeader;
                policy?.Invoke(ep);
                settings.Endpoints.Clear();
                settings.Endpoints.Add(ep);
                settings.Origins[0].Port = o1.Port;
                settings.Origins[1].Port = o2.Port;
                foreach (OriginServer o in settings.Origins)
                {
                    o.HealthyThreshold = 1;
                    o.UnhealthyThreshold = 1;
                    o.MaxFailures = 0;
                    o.HealthCheckUrl = "/health" + replica;
                }
            });
        }

        private static async Task<V6Response> CallAsync(ProxyHarness h, HttpMethod method, string session)
        {
            return await V6IntKit.SendAsync(h, method, "/mcp", null, null, SessionHeader, session).ConfigureAwait(false);
        }

        private static async Task WaitForHealthAsync(ProxyHarness h, string originId, bool healthy)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                OriginServer? o = h.Settings.Origins.FirstOrDefault(x => x.Identifier == originId);
                if (o != null && o.Healthy == healthy) return;
                await Task.Delay(100).ConfigureAwait(false);
            }
            throw new TimeoutException("origin " + originId + " did not become " + (healthy ? "healthy" : "unhealthy"));
        }

        #endregion

        #region Private-Classes

        private sealed class Replicas
        {
            public ProxyHarness H1 { get; }
            public ProxyHarness H2 { get; }
            public SessionOrigin O1 { get; }
            public SessionOrigin O2 { get; }
            public DictionarySharedStateStore? Store { get; }

            public Replicas(ProxyHarness h1, ProxyHarness h2, SessionOrigin o1, SessionOrigin o2, DictionarySharedStateStore? store)
            {
                H1 = h1;
                H2 = h2;
                O1 = o1;
                O2 = o2;
                Store = store;
            }

            // An unkeyed request: a POST without a session opens one.
            public Task<V6Response> PostAsync(ProxyHarness h)
            {
                return V6IntKit.SendAsync(h, HttpMethod.Post, "/mcp", null, "{}");
            }

            // Open a session through a replica, on a given origin when one is named (round robin reaches it within two
            // tries). Returns the session value and the origin that issued it.
            public async Task<(string Session, string Issuer)> InitializeAsync(ProxyHarness h, string? wantOrigin)
            {
                for (int i = 0; i < 6; i++)
                {
                    V6Response init = await PostAsync(h).ConfigureAwait(false);
                    V6IntKit.Status(200, init, "initialize");
                    string? session = init.Header(SessionHeader);
                    string? issuer = init.Header("X-Origin");
                    Check.True(session != null && issuer != null, "initialize issued a session");
                    if (wantOrigin == null || issuer == wantOrigin) return (session!, issuer!);
                }
                throw new InvalidOperationException("no session was issued by " + wantOrigin);
            }
        }

        // A key-value client for the guide's KeyValueSharedStateStore: values with optional expiry, on a manual clock.
        private sealed class FakeKeyValueClient : SampleGateway.IKeyValueClient
        {
            public bool Connected { get; set; } = true;
            public bool IsConnected => Connected;
            public IEnumerable<string> Keys { get { lock (_Lock) return _Values.Keys.ToList(); } }

            private readonly object _Lock = new object();
            private readonly Dictionary<string, (string Value, DateTime? Expires)> _Values = new Dictionary<string, (string Value, DateTime? Expires)>(StringComparer.Ordinal);
            private readonly Func<DateTime> _Clock;

            public FakeKeyValueClient(Func<DateTime> clock)
            {
                _Clock = clock;
            }

            public Task<string?> GetAsync(string key, CancellationToken token)
            {
                lock (_Lock) return Task.FromResult(Live(key) ? _Values[key].Value : (string?)null);
            }

            public Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken token)
            {
                lock (_Lock) _Values[key] = (value, _Clock() + ttl);
                return Task.CompletedTask;
            }

            public Task<bool> SetIfNotExistsAsync(string key, string value, TimeSpan ttl, CancellationToken token)
            {
                lock (_Lock)
                {
                    if (Live(key)) return Task.FromResult(false);
                    _Values[key] = (value, _Clock() + ttl);
                    return Task.FromResult(true);
                }
            }

            public Task<long> IncrementAsync(string key, long amount, CancellationToken token)
            {
                lock (_Lock)
                {
                    long current = Live(key) ? Int64.Parse(_Values[key].Value) : 0;
                    DateTime? expires = Live(key) ? _Values[key].Expires : null;
                    _Values[key] = ((current + amount).ToString(), expires);
                    return Task.FromResult(current + amount);
                }
            }

            public Task<bool> ExpireIfNoExpiryAsync(string key, TimeSpan ttl, CancellationToken token)
            {
                lock (_Lock)
                {
                    if (!Live(key) || _Values[key].Expires != null) return Task.FromResult(false);
                    _Values[key] = (_Values[key].Value, _Clock() + ttl);
                    return Task.FromResult(true);
                }
            }

            public Task<bool> ExpireAsync(string key, TimeSpan ttl, CancellationToken token)
            {
                lock (_Lock)
                {
                    if (!Live(key)) return Task.FromResult(false);
                    _Values[key] = (_Values[key].Value, _Clock() + ttl);
                    return Task.FromResult(true);
                }
            }

            public Task<bool> DeleteAsync(string key, CancellationToken token)
            {
                lock (_Lock) return Task.FromResult(_Values.Remove(key));
            }

            public Task PingAsync(CancellationToken token)
            {
                if (!Connected) throw new InvalidOperationException("not connected");
                return Task.CompletedTask;
            }

            private bool Live(string key)
            {
                if (!_Values.TryGetValue(key, out (string Value, DateTime? Expires) v)) return false;
                if (v.Expires != null && v.Expires <= _Clock())
                {
                    _Values.Remove(key);
                    return false;
                }
                return true;
            }
        }

        // An origin that issues a session on POST /mcp without a Session-Id, answers requests that carry a session it
        // issued (DELETE ends it), and answers 404 for any other session. Every response names the origin in X-Origin.
        // GET /health1 and /health2 are the health checks of replica 1 and 2, so a test can fail one replica's view only.
        private sealed class SessionOrigin : IDisposable
        {
            public string Name { get; }
            public int Port => _Origin.Port;

            private readonly ScriptedOrigin _Origin;
            private readonly ConcurrentDictionary<string, bool> _Sessions = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
            private readonly ConcurrentDictionary<int, bool> _Down = new ConcurrentDictionary<int, bool>();
            private int _Next;

            public SessionOrigin(string name)
            {
                Name = name;
                _Origin = new ScriptedOrigin(name);
                _Origin.Map("/mcp", Handle);
                _Origin.Map("/health1", _ => Health(1));
                _Origin.Map("/health2", _ => Health(2));
            }

            public void SetHealthy(int replica, bool healthy)
            {
                _Down[replica] = !healthy;
            }

            public void Dispose()
            {
                _Origin.Dispose();
            }

            private ScriptedResponse Health(int replica)
            {
                bool down = _Down.TryGetValue(replica, out bool d) && d;
                return ScriptedResponse.Text(down ? 503 : 200, "text/plain", down ? "down" : "ok");
            }

            private ScriptedResponse Handle(string head)
            {
                string method = head.Split(' ')[0];
                string? session = ScriptedOrigin.HeaderValue(head, SessionHeader);
                if (session == null)
                {
                    if (method != "POST") return ScriptedResponse.Text(404, "text/plain", "no session").With("X-Origin", Name);
                    string issued = Name + "-" + Interlocked.Increment(ref _Next);
                    _Sessions[issued] = true;
                    return ScriptedResponse.Text(200, "text/plain", Name).With(SessionHeader, issued).With("X-Origin", Name);
                }
                if (!_Sessions.ContainsKey(session)) return ScriptedResponse.Text(404, "text/plain", "unknown session").With("X-Origin", Name);
                if (method == "DELETE") _Sessions.TryRemove(session, out _);
                return ScriptedResponse.Text(200, "text/plain", Name).With("X-Origin", Name);
            }
        }

        #endregion
    }
}
