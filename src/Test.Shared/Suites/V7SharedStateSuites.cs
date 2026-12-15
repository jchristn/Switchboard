namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Threading.Tasks;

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
    /// v7 shared state (S1), shared rate limits (S2), and learned affinity (A1). <see cref="Unit"/> holds network-free
    /// suites; <see cref="Integration"/> boots gateways (see V7SharedStateSuites.Integration.cs), and
    /// <see cref="Stores"/> runs against Redis and PepperX in Docker (see V7SharedStateSuites.Stores.cs).
    /// </summary>
    public static partial class V7SharedStateSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    StoreUnitSuite(),
                    RateLimitUnitSuite(),
                    LearnedAffinityUnitSuite()
                };
            }
        }

        #endregion

        #region Store-Unit

        private static TestSuiteDescriptor StoreUnitSuite()
        {
            const string s = "V7_SharedStateUnit";
            return new TestSuiteDescriptor(
                suiteId: s,
                displayName: "V7 Unit: shared state store, keys, settings, and validation",
                cases: new List<TestCaseDescriptor>
                {
                    AsyncCase(s, "MemoryGetSetExpiry", "memory store: set, get, overwrite, expiry, delete", async () =>
                    {
                        ManualClock clock = new ManualClock();
                        using MemorySharedStateStore store = new MemorySharedStateStore(1000, clock.Func());
                        Check.True(await store.GetAsync("k") == null, "absent");
                        await store.SetAsync("k", "v1", TimeSpan.FromSeconds(10));
                        Check.Equal("v1", await store.GetAsync("k"), "read back");
                        await store.SetAsync("k", "v2", TimeSpan.FromSeconds(10));
                        Check.Equal("v2", await store.GetAsync("k"), "overwritten");
                        clock.Advance(9);
                        Check.Equal("v2", await store.GetAsync("k"), "alive before ttl");
                        clock.Advance(2);
                        Check.True(await store.GetAsync("k") == null, "expired after ttl");
                        await store.SetAsync("d", "x", TimeSpan.FromSeconds(10));
                        Check.True(await store.DeleteAsync("d"), "deleted");
                        Check.False(await store.DeleteAsync("d"), "second delete finds nothing");
                        Check.True(store.IsAvailable && !store.IsShared, "memory is available and not shared");
                    }),
                    AsyncCase(s, "MemorySetIfAbsent", "memory store: set-if-absent writes once, and again after expiry", async () =>
                    {
                        ManualClock clock = new ManualClock();
                        using MemorySharedStateStore store = new MemorySharedStateStore(1000, clock.Func());
                        Check.True(await store.SetIfAbsentAsync("k", "a", TimeSpan.FromSeconds(5)), "first write");
                        Check.False(await store.SetIfAbsentAsync("k", "b", TimeSpan.FromSeconds(5)), "second refused");
                        Check.Equal("a", await store.GetAsync("k"), "first value kept");
                        clock.Advance(6);
                        Check.True(await store.SetIfAbsentAsync("k", "c", TimeSpan.FromSeconds(5)), "written after expiry");
                    }),
                    AsyncCase(s, "RefreshExtendsOnly", "refresh restarts the time-to-live of a value that is there and creates nothing, in the memory store and in the interface's default implementation", async () =>
                    {
                        ManualClock clock = new ManualClock();
                        foreach (ISharedStateStore store in new ISharedStateStore[] { new MemorySharedStateStore(100, clock.Func()), new MinimalSharedStateStore(clock.Func()) })
                        {
                            await store.SetAsync("k", "v", TimeSpan.FromSeconds(10));
                            clock.Advance(8);
                            Check.True(await store.RefreshAsync("k", TimeSpan.FromSeconds(10)), store.Name + ": refreshed");
                            clock.Advance(8);
                            Check.Equal("v", await store.GetAsync("k"), store.Name + ": still there");
                            clock.Advance(3);
                            Check.False(await store.RefreshAsync("k", TimeSpan.FromSeconds(10)), store.Name + ": expired");
                            Check.True(await store.GetAsync("k") == null, store.Name + ": not brought back");
                            bool thrown = false;
                            try { await store.RefreshAsync("k", TimeSpan.Zero); }
                            catch (ArgumentOutOfRangeException) { thrown = true; }
                            Check.True(thrown || store is MinimalSharedStateStore, store.Name + ": time-to-live must be positive");
                        }
                    }),
                    AsyncCase(s, "MemoryIncrementKeepsExpiry", "memory store: increment creates with ttl, later increments keep the expiry, negative amounts", async () =>
                    {
                        ManualClock clock = new ManualClock();
                        using MemorySharedStateStore store = new MemorySharedStateStore(1000, clock.Func());
                        Check.Equal(1L, await store.IncrementAsync("c", 1, TimeSpan.FromSeconds(10)), "new counter");
                        clock.Advance(6);
                        Check.Equal(3L, await store.IncrementAsync("c", 2, TimeSpan.FromSeconds(10)), "added");
                        Check.Equal(2L, await store.IncrementAsync("c", -1, TimeSpan.FromSeconds(10)), "negative");
                        clock.Advance(5);
                        Check.Equal(1L, await store.IncrementAsync("c", 1, TimeSpan.FromSeconds(10)), "the first expiry held: a new counter");
                        await store.SetAsync("text", "abc", TimeSpan.FromSeconds(10));
                        await Check.ThrowsAsync<SharedStateStoreException>(() => store.IncrementAsync("text", 1, TimeSpan.FromSeconds(10)), "increment of text");
                    }),
                    AsyncCase(s, "MemoryArguments", "memory store: null keys and non-positive ttl are rejected", async () =>
                    {
                        using MemorySharedStateStore store = new MemorySharedStateStore(1000);
                        await Check.ThrowsAsync<ArgumentNullException>(() => store.GetAsync(null!), "null key");
                        await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => store.SetAsync("k", "v", TimeSpan.Zero), "zero ttl");
                        await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => store.IncrementAsync("k", 1, TimeSpan.FromSeconds(-1)), "negative ttl");
                        Check.Throws<ArgumentOutOfRangeException>(() => new MemorySharedStateStore(0), "zero capacity");
                    }),
                    AsyncCase(s, "MemoryEviction", "memory store: at capacity, expired keys go first, then the soonest to expire", async () =>
                    {
                        ManualClock clock = new ManualClock();
                        using MemorySharedStateStore store = new MemorySharedStateStore(10, clock.Func());
                        for (int i = 0; i < 10; i++) await store.SetAsync("k" + i, "v", TimeSpan.FromSeconds(i < 3 ? 1 : 100 + i));
                        clock.Advance(2);
                        await store.SetAsync("new1", "v", TimeSpan.FromSeconds(500));
                        Check.Equal(8, store.Count, "three expired keys removed to make room");
                        await store.SetAsync("new2", "v", TimeSpan.FromSeconds(500));
                        await store.SetAsync("new3", "v", TimeSpan.FromSeconds(500));
                        Check.Equal(10, store.Count, "full again");
                        await store.SetAsync("new4", "v", TimeSpan.FromSeconds(500));
                        Check.True(store.Count <= 10, "never above capacity");
                        Check.True(await store.GetAsync("k3") == null, "the soonest to expire was evicted");
                        Check.Equal("v", await store.GetAsync("k9"), "a later key is kept");
                        Check.Equal("v", await store.GetAsync("new4"), "the new key is there");
                    }),
                    Case(s, "KeysHideClientValues", "keys hold a digest of client values, never the values", () =>
                    {
                        string session = "mcp-session-0123456789abcdef";
                        string aff = SharedStateKeys.Affinity("ep1", session);
                        Check.False(aff.Contains(session, StringComparison.Ordinal), "affinity key hides the value");
                        Check.True(aff.StartsWith("aff|ep1|", StringComparison.Ordinal), "affinity key layout");
                        Check.Equal(aff, SharedStateKeys.Affinity("ep1", session), "stable");
                        Check.False(aff == SharedStateKeys.Affinity("ep2", session), "per endpoint");
                        string rl = SharedStateKeys.RateLimit("ep1", 60, "203.0.113.9", 42);
                        Check.False(rl.Contains("203.0.113.9", StringComparison.Ordinal), "rate limit key hides the client");
                        Check.True(rl.StartsWith("rl|ep1|60|", StringComparison.Ordinal) && rl.EndsWith("|42", StringComparison.Ordinal), "rate limit key layout");
                        Check.Equal(32, SharedStateKeys.Digest("x").Length, "digest length");
                    }),
                    Case(s, "SettingsDefaultsAndClamps", "SharedState settings: defaults, clamps, null sections", () =>
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        Check.Equal(SharedStateStoreEnum.Memory, settings.SharedState.Store, "default store");
                        Check.Equal(1000000, settings.SharedState.MemoryMaxEntries, "default capacity");
                        Check.Equal("switchboard-state:", settings.SharedState.Redis.KeyPrefix, "default prefix");
                        Check.Equal(500, settings.SharedState.Redis.TimeoutMs, "default timeout");
                        settings.SharedState.MemoryMaxEntries = 1;
                        Check.Equal(1000, settings.SharedState.MemoryMaxEntries, "capacity clamped");
                        settings.SharedState.PepperX.TimeoutMs = 1;
                        Check.Equal(50, settings.SharedState.PepperX.TimeoutMs, "timeout clamped");
                        settings.SharedState.Redis.Database = 999;
                        Check.Equal(255, settings.SharedState.Redis.Database, "database clamped");
                        settings.SharedState.Redis.KeyPrefix = " ";
                        Check.Equal("switchboard-state:", settings.SharedState.Redis.KeyPrefix, "blank prefix restores the default");
                        settings.SharedState = null!;
                        Check.True(settings.SharedState != null, "null section replaced");
                    }),
                    Case(s, "SettingsJson", "SharedState and the new policy fields round-trip through JSON with enum names", () =>
                    {
                        string json = "{\"SharedState\":{\"Store\":\"PepperX\",\"PepperX\":{\"Endpoint\":\"px:6379\",\"KeyPrefix\":\"p:\"}}}";
                        SwitchboardSettings settings = JsonSerializer.Deserialize<SwitchboardSettings>(json)!;
                        Check.Equal(SharedStateStoreEnum.PepperX, settings.SharedState.Store, "store");
                        Check.Equal("px:6379", settings.SharedState.PepperX.Endpoint, "endpoint");
                        Check.Equal("p:", settings.SharedState.PepperX.KeyPrefix, "prefix");

                        RateLimitPolicy rl = JsonSerializer.Deserialize<RateLimitPolicy>("{\"Enabled\":true,\"Scope\":\"Shared\",\"OnStoreFailure\":\"FailOpen\"}")!;
                        Check.Equal(RateLimitScopeEnum.Shared, rl.Scope, "scope");
                        Check.Equal(RateLimitStoreFailureEnum.FailOpen, rl.OnStoreFailure, "on store failure");
                        Check.Contains(JsonSerializer.Serialize(new RateLimitPolicy()), "\"Scope\":\"Instance\"", "scope serialized by name");
                        Check.Contains(JsonSerializer.Serialize(new RateLimitPolicy()), "\"OnStoreFailure\":\"LocalFallback\"", "default failure behavior");

                        AffinityPolicy aff = JsonSerializer.Deserialize<AffinityPolicy>("{\"LearnFromResponseHeader\":\"MCP-Session-Id\",\"LearnedTtlSeconds\":3600}")!;
                        Check.Equal("MCP-Session-Id", aff.LearnFromResponseHeader, "header");
                        Check.Equal(3600, aff.LearnedTtlSeconds, "ttl");
                        Check.Equal(300, new AffinityPolicy().LearnedTtlSeconds, "default ttl matches the PepperX session idle timeout");
                        aff.LearnedTtlSeconds = 0;
                        Check.Equal(1, aff.LearnedTtlSeconds, "ttl clamped up");
                        aff.LearnedTtlSeconds = Int32.MaxValue;
                        Check.Equal(604800, aff.LearnedTtlSeconds, "ttl clamped down");
                        aff.LearnFromResponseHeader = "  ";
                        Check.True(aff.LearnFromResponseHeader == null, "blank header disables learning");
                    }),
                    Case(s, "PolicyClonerCopiesFields", "PolicyCloner copies the new rate limit and affinity fields", () =>
                    {
                        ApiEndpoint ep = new ApiEndpoint { Identifier = "e" };
                        ep.RateLimit.Scope = RateLimitScopeEnum.Shared;
                        ep.RateLimit.OnStoreFailure = RateLimitStoreFailureEnum.FailOpen;
                        ep.Affinity.LearnFromResponseHeader = "Mcp-Session-Id";
                        ep.Affinity.LearnedTtlSeconds = 42;
                        ApiEndpointConfig config = new ApiEndpointConfig { Identifier = "e" };
                        PolicyCloner.CopyEndpointPolicies(ep, config);
                        Check.Equal(RateLimitScopeEnum.Shared, config.RateLimit.Scope, "scope");
                        Check.Equal(RateLimitStoreFailureEnum.FailOpen, config.RateLimit.OnStoreFailure, "failure behavior");
                        Check.Equal("Mcp-Session-Id", config.Affinity.LearnFromResponseHeader, "header");
                        Check.Equal(42, config.Affinity.LearnedTtlSeconds, "ttl");
                    }),
                    Case(s, "ValidatorHeaderName", "PolicyValidator rejects an invalid LearnFromResponseHeader", () =>
                    {
                        ApiEndpointConfig config = new ApiEndpointConfig { Identifier = "e" };
                        config.Affinity.LearnFromResponseHeader = "bad header";
                        List<string> errors = PolicyValidator.ValidateEndpoint(config, new List<string>()).ToList();
                        Check.True(errors.Any(e => e.Contains("LearnFromResponseHeader", StringComparison.Ordinal)), "error reported");
                        config.Affinity.LearnFromResponseHeader = "Mcp-Session-Id";
                        Check.False(PolicyValidator.ValidateEndpoint(config, new List<string>()).Any(e => e.Contains("LearnFromResponseHeader", StringComparison.Ordinal)), "valid name accepted");
                    }),
                    Case(s, "MemoryStoreWarnings", "learned affinity and Shared scope warn with the Memory store only", () =>
                    {
                        ApiEndpointConfig config = new ApiEndpointConfig { Identifier = "e" };
                        Check.Equal(0, SharedStateValidator.Warnings(SharedStateStoreEnum.Memory, config).Count, "nothing to warn about");
                        config.Affinity.LearnFromResponseHeader = "Mcp-Session-Id";
                        config.RateLimit.Enabled = true;
                        config.RateLimit.Scope = RateLimitScopeEnum.Shared;
                        Check.Equal(2, SharedStateValidator.Warnings(SharedStateStoreEnum.Memory, config).Count, "both warned with Memory");
                        Check.Equal(0, SharedStateValidator.Warnings(SharedStateStoreEnum.Redis, config).Count, "Redis shares");
                        Check.Equal(0, SharedStateValidator.Warnings(SharedStateStoreEnum.PepperX, config).Count, "PepperX shares");
                    }),
                    Case(s, "PepperXPasswordWarns", "a password for the PepperX store warns, since PepperX does not check it", () =>
                    {
                        SharedStateSettings settings = new SharedStateSettings();
                        Check.Equal(0, SharedStateValidator.StoreWarnings(null).Count, "null settings");
                        Check.Equal(0, SharedStateValidator.StoreWarnings(settings).Count, "memory store");
                        settings.Store = SharedStateStoreEnum.PepperX;
                        Check.Equal(0, SharedStateValidator.StoreWarnings(settings).Count, "PepperX without a password");
                        settings.PepperX.Password = "secret-value";
                        List<string> warnings = SharedStateValidator.StoreWarnings(settings);
                        Check.Equal(1, warnings.Count, "PepperX with a password");
                        Check.True(warnings[0].Contains("SharedState.PepperX.Password", StringComparison.Ordinal), "names the field");
                        Check.False(warnings[0].Contains("secret-value", StringComparison.Ordinal), "never the password itself");
                        settings.Store = SharedStateStoreEnum.Redis;
                        settings.Redis.Password = "secret-value";
                        Check.Equal(0, SharedStateValidator.StoreWarnings(settings).Count, "Redis checks its password");
                    }),
                    Case(s, "FactoryCreatesInstrumentedStores", "the factory wraps each store with telemetry and names it", () =>
                    {
                        SharedStateSettings settings = new SharedStateSettings();
                        using (ISharedStateStore memory = SharedStateStoreFactory.Create(settings, null))
                        {
                            Check.True(memory is InstrumentedSharedStateStore, "instrumented");
                            Check.Equal("memory", memory.Name, "memory name");
                        }
                        settings.Store = SharedStateStoreEnum.Redis;
                        using (ISharedStateStore redis = SharedStateStoreFactory.Create(settings, null))
                        {
                            Check.Equal("redis", redis.Name, "redis name");
                            Check.True(redis.IsShared, "redis is shared");
                            Check.False(redis.IsAvailable, "not connected before first use");
                        }
                        settings.Store = SharedStateStoreEnum.PepperX;
                        using (ISharedStateStore pepperx = SharedStateStoreFactory.Create(settings, null))
                            Check.Equal("pepperx", pepperx.Name, "pepperx name");
                    })
                });
        }

        #endregion

        #region Rate-Limit-Unit

        private static RateLimitPolicy SharedPolicy(int limit, int windowSeconds, RateLimitStoreFailureEnum onFailure = RateLimitStoreFailureEnum.LocalFallback)
        {
            return new RateLimitPolicy
            {
                Enabled = true,
                PermitLimit = limit,
                WindowSeconds = windowSeconds,
                Scope = RateLimitScopeEnum.Shared,
                OnStoreFailure = onFailure
            };
        }

        private static TestSuiteDescriptor RateLimitUnitSuite()
        {
            const string s = "V7_SharedRateLimitUnit";
            return new TestSuiteDescriptor(
                suiteId: s,
                displayName: "V7 Unit: shared rate limits (sliding window, failure behavior, headers)",
                cases: new List<TestCaseDescriptor>
                {
                    AsyncCase(s, "LimitAndHeaders", "admits PermitLimit requests in a window, then 429 values: Remaining 0, Retry-After at least 1", async () =>
                    {
                        ManualClock clock = new ManualClock { Now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc) };
                        FaultySharedStateStore store = new FaultySharedStateStore(clock.Func());
                        SharedRateLimiter limiter = new SharedRateLimiter(store, new RateLimiter(clock.Func()), null, clock.Func());
                        RateLimitPolicy policy = SharedPolicy(5, 60);
                        for (int i = 1; i <= 5; i++)
                        {
                            RateLimitDecision d = await limiter.TryAcquireAsync("ep", "client", policy);
                            Check.True(d.Allowed && d.Enforced, "request " + i + " allowed");
                            Check.Equal(5, d.Limit, "limit");
                            Check.Equal(5 - i, d.Remaining, "remaining after " + i);
                            Check.Equal(60, d.ResetSeconds, "reset at the window end");
                        }
                        RateLimitDecision rejected = await limiter.TryAcquireAsync("ep", "client", policy);
                        Check.False(rejected.Allowed, "sixth rejected");
                        Check.Equal(0, rejected.Remaining, "none remaining");
                        Check.True(rejected.RetryAfterSeconds >= 1 && rejected.RetryAfterSeconds <= 120, "retry-after in range: " + rejected.RetryAfterSeconds);
                        Check.True((await limiter.TryAcquireAsync("ep", "other", policy)).Allowed, "another partition is separate");
                        Check.True((await limiter.TryAcquireAsync("ep2", "client", policy)).Allowed, "another endpoint is separate");
                    }),
                    AsyncCase(s, "RejectionsDoNotCount", "a rejected request gives its increment back", async () =>
                    {
                        ManualClock clock = new ManualClock { Now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc) };
                        FaultySharedStateStore store = new FaultySharedStateStore(clock.Func());
                        SharedRateLimiter limiter = new SharedRateLimiter(store, new RateLimiter(clock.Func()), null, clock.Func());
                        RateLimitPolicy policy = SharedPolicy(2, 10);
                        await limiter.TryAcquireAsync("ep", "c", policy);
                        await limiter.TryAcquireAsync("ep", "c", policy);
                        for (int i = 0; i < 20; i++) Check.False((await limiter.TryAcquireAsync("ep", "c", policy)).Allowed, "hammering is rejected");
                        long windowIndex = (long)(clock.Now - DateTime.UnixEpoch).TotalMilliseconds / 10000;
                        string counter = (await store.GetAsync(SharedStateKeys.RateLimit("ep", 10, "c", windowIndex)))!;
                        Check.Equal("2", counter, "only admitted requests counted");
                    }),
                    AsyncCase(s, "SlidingWindow", "the previous window's count fades over the current window", async () =>
                    {
                        ManualClock clock = new ManualClock { Now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc) };
                        FaultySharedStateStore store = new FaultySharedStateStore(clock.Func());
                        SharedRateLimiter limiter = new SharedRateLimiter(store, new RateLimiter(clock.Func()), null, clock.Func());
                        RateLimitPolicy policy = SharedPolicy(10, 60);
                        for (int i = 0; i < 10; i++) Check.True((await limiter.TryAcquireAsync("ep", "c", policy)).Allowed, "fill window " + i);
                        Check.False((await limiter.TryAcquireAsync("ep", "c", policy)).Allowed, "full");

                        // Start of the next window: the previous 10 still weigh almost fully.
                        clock.Advance(61);
                        RateLimitDecision early = await limiter.TryAcquireAsync("ep", "c", policy);
                        Check.False(early.Allowed, "a fixed window would reset here; the sliding window does not");
                        Check.True(early.RetryAfterSeconds >= 1 && early.RetryAfterSeconds <= 60, "retry within the window: " + early.RetryAfterSeconds);

                        // Halfway: the previous window counts 5, so 5 more fit.
                        clock.Advance(29);
                        int admitted = 0;
                        for (int i = 0; i < 10; i++) if ((await limiter.TryAcquireAsync("ep", "c", policy)).Allowed) admitted++;
                        Check.True(admitted >= 4 && admitted <= 5, "about half the limit admitted halfway through: " + admitted);

                        // Two windows later, everything has faded.
                        clock.Advance(120);
                        Check.Equal(9, (await limiter.TryAcquireAsync("ep", "c", policy)).Remaining, "full limit again");
                    }),
                    Case(s, "RetryAfterMath", "Retry-After is when the estimate leaves room for one more request", () =>
                    {
                        Check.Equal(1, SharedRateLimiter.RetryAfterSeconds(0, 9, 10, 0.5, 60), "room now: minimum 1");
                        Check.Equal(6, SharedRateLimiter.RetryAfterSeconds(10, 0, 10, 0.0, 60), "previous window 10 must fade to 9: 10% of 60 s");
                        Check.Equal(66, SharedRateLimiter.RetryAfterSeconds(0, 10, 10, 0.0, 60), "current window full: 60 s to its end, then 10% of the next");
                    }),
                    AsyncCase(s, "TwoInstancesOneLimit", "two limiters on one store enforce one limit", async () =>
                    {
                        ManualClock clock = new ManualClock { Now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc) };
                        FaultySharedStateStore store = new FaultySharedStateStore(clock.Func());
                        SharedRateLimiter a = new SharedRateLimiter(store, new RateLimiter(clock.Func()), null, clock.Func());
                        SharedRateLimiter b = new SharedRateLimiter(store, new RateLimiter(clock.Func()), null, clock.Func());
                        RateLimitPolicy policy = SharedPolicy(6, 60);
                        int allowed = 0;
                        for (int i = 0; i < 10; i++)
                        {
                            SharedRateLimiter which = i % 2 == 0 ? a : b;
                            if ((await which.TryAcquireAsync("ep", "c", policy)).Allowed) allowed++;
                        }
                        Check.Equal(6, allowed, "six across both instances");
                    }),
                    AsyncCase(s, "LocalFallback", "store failure with LocalFallback: the per-instance token bucket decides, headers stay", async () =>
                    {
                        ManualClock clock = new ManualClock { Now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc) };
                        FaultySharedStateStore store = new FaultySharedStateStore(clock.Func()) { Fail = true };
                        RateLimiter local = new RateLimiter(clock.Func());
                        SharedRateLimiter limiter = new SharedRateLimiter(store, local, null, clock.Func());
                        RateLimitPolicy policy = SharedPolicy(3, 60);
                        for (int i = 0; i < 3; i++)
                        {
                            RateLimitDecision d = await limiter.TryAcquireAsync("ep", "c", policy);
                            Check.True(d.Allowed && d.Enforced, "local allows " + i);
                            Check.True(d.StoreFallback, "decided without the store " + i);
                        }
                        RateLimitDecision over = await limiter.TryAcquireAsync("ep", "c", policy);
                        Check.False(over.Allowed, "local bucket enforces the limit");
                        Check.True(over.RetryAfterSeconds >= 1, "Retry-After from the bucket");
                        Check.Equal(1, local.PartitionCount, "the local limiter was used");
                    }),
                    AsyncCase(s, "FailOpen", "store failure with FailOpen: allowed and not enforced (no headers)", async () =>
                    {
                        FaultySharedStateStore store = new FaultySharedStateStore() { Fail = true };
                        SharedRateLimiter limiter = new SharedRateLimiter(store, new RateLimiter());
                        RateLimitPolicy policy = SharedPolicy(1, 60, RateLimitStoreFailureEnum.FailOpen);
                        for (int i = 0; i < 5; i++)
                        {
                            RateLimitDecision d = await limiter.TryAcquireAsync("ep", "c", policy);
                            Check.True(d.Allowed, "allowed " + i);
                            Check.False(d.Enforced, "not enforced");
                            Check.True(d.StoreFallback, "decided without the store");
                        }
                    }),
                    AsyncCase(s, "SkipStoreAfterFailure", "after a failure the store is skipped briefly, then tried again", async () =>
                    {
                        ManualClock clock = new ManualClock { Now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc) };
                        FaultySharedStateStore store = new FaultySharedStateStore(clock.Func()) { Fail = true };
                        SharedRateLimiter limiter = new SharedRateLimiter(store, new RateLimiter(clock.Func()), null, clock.Func()) { RetryAfterFailureMs = 1000 };
                        RateLimitPolicy policy = SharedPolicy(100, 60);
                        await limiter.TryAcquireAsync("ep", "c", policy);
                        int afterFirst = store.Operations;
                        store.Fail = false;
                        await limiter.TryAcquireAsync("ep", "c", policy);
                        Check.Equal(afterFirst, store.Operations, "store skipped within the back-off");
                        clock.Advance(2);
                        RateLimitDecision d = await limiter.TryAcquireAsync("ep", "c", policy);
                        Check.True(store.Operations > afterFirst, "store tried again after the back-off");
                        Check.Equal(99, d.Remaining, "counted in the store");
                    })
                });
        }

        #endregion

        #region Learned-Affinity-Unit

        private static List<OriginServer> HealthyOrigins(params string[] ids)
        {
            List<OriginServer> ret = new List<OriginServer>();
            foreach (string id in ids)
            {
                OriginServer o = new OriginServer { Identifier = id, Name = id, Hostname = "127.0.0.1", Port = 8000 };
                o.Healthy = true;
                ret.Add(o);
            }
            return ret;
        }

        private static ApiEndpoint LearningEndpoint(params string[] originIds)
        {
            ApiEndpoint ep = new ApiEndpoint
            {
                Identifier = "mcp",
                LoadBalancing = LoadBalancingMode.RoundRobin,
                OriginServers = originIds.ToList()
            };
            ep.Affinity.LearnFromResponseHeader = "Mcp-Session-Id";
            return ep;
        }

        private static TestSuiteDescriptor LearnedAffinityUnitSuite()
        {
            const string s = "V7_LearnedAffinityUnit";
            return new TestSuiteDescriptor(
                suiteId: s,
                displayName: "V7 Unit: affinity learned from a response header",
                cases: new List<TestCaseDescriptor>
                {
                    Case(s, "SelectorPrefersLearned", "the learned origin wins over round robin, priority, cookie, and rendezvous", () =>
                    {
                        ApiEndpoint ep = LearningEndpoint("a", "b", "c");
                        ep.StickySessionEnabled = true;
                        List<OriginServer> origins = HealthyOrigins("a", "b", "c");
                        for (int i = 0; i < 6; i++)
                        {
                            OriginSelection sel = OriginSelector.SelectOrigin(ep, origins, Facts(), "a", "c", null, new Random(i), DateTime.UtcNow);
                            Check.Equal("c", sel.Origin?.Identifier, "learned origin " + i);
                            Check.Equal(SelectionReasonEnum.Learned, sel.Reason, "reason");
                            Check.False(sel.LearnedOriginUnavailable, "not flagged");
                        }
                    }),
                    Case(s, "SelectorUnavailable", "an unhealthy, excluded, or unbound learned origin falls back and is flagged", () =>
                    {
                        ApiEndpoint ep = LearningEndpoint("a", "b");
                        List<OriginServer> origins = HealthyOrigins("a", "b");
                        origins[1].Healthy = false;
                        OriginSelection down = OriginSelector.SelectOrigin(ep, origins, Facts(), null, "b", null, new Random(1), DateTime.UtcNow);
                        Check.Equal("a", down.Origin?.Identifier, "fell back to the healthy origin");
                        Check.True(down.LearnedOriginUnavailable, "flagged unavailable");

                        origins[1].Healthy = true;
                        OriginSelection excluded = OriginSelector.SelectOrigin(ep, origins, Facts(), null, "b", new HashSet<string> { "b" }, new Random(1), DateTime.UtcNow);
                        Check.Equal("a", excluded.Origin?.Identifier, "retry excludes the learned origin");
                        Check.True(excluded.LearnedOriginUnavailable, "flagged on retry");

                        OriginSelection unbound = OriginSelector.SelectOrigin(ep, origins, Facts(), null, "gone", null, new Random(1), DateTime.UtcNow);
                        Check.True(unbound.LearnedOriginUnavailable, "an origin no longer bound is unavailable");
                    }),
                    Case(s, "SelectorPinningFirst", "a matching pinning rule still comes first", () =>
                    {
                        ApiEndpoint ep = LearningEndpoint("a", "b");
                        ep.PinningRules = new List<PinningRule>
                        {
                            new PinningRule { KeySource = RequestKeySourceEnum.Header, KeyName = "X-Tenant", Origin = "a", Values = new List<string> { "t1" } }
                        };
                        OriginSelection sel = OriginSelector.SelectOrigin(ep, HealthyOrigins("a", "b"), Facts(Nvc("X-Tenant", "t1")), null, "b", null, new Random(1), DateTime.UtcNow);
                        Check.Equal("a", sel.Origin?.Identifier, "pinned");
                        Check.Equal(SelectionReasonEnum.Pinned, sel.Reason, "reason");
                    }),
                    Case(s, "RequestKey", "the request key comes from KeySource, else the header named by LearnFromResponseHeader", () =>
                    {
                        ApiEndpoint ep = LearningEndpoint("a");
                        Check.Equal("s-1", LearnedAffinityService.ResolveRequestKey(ep, Facts(Nvc("mcp-session-id", "s-1"))), "same-named request header, any case");
                        Check.True(LearnedAffinityService.ResolveRequestKey(ep, Facts()) == null, "no header, no key (no client IP fallback)");
                        ep.Affinity.KeySource = RequestKeySourceEnum.Header;
                        ep.Affinity.KeyName = "X-Session";
                        Check.Equal("s-2", LearnedAffinityService.ResolveRequestKey(ep, Facts(Nvc("X-Session", "s-2", "Mcp-Session-Id", "s-1"))), "KeySource wins");
                        ep.Affinity.LearnFromResponseHeader = null;
                        Check.True(LearnedAffinityService.ResolveRequestKey(ep, Facts(Nvc("X-Session", "s-2"))) == null, "disabled");
                    }),
                    AsyncCase(s, "LearnLookupRefreshForget", "learn, look up, refresh on a hit, forget", async () =>
                    {
                        ManualClock clock = new ManualClock();
                        FaultySharedStateStore store = new FaultySharedStateStore(clock.Func());
                        LearnedAffinityService svc = new LearnedAffinityService(store);
                        ApiEndpoint ep = LearningEndpoint("a", "b");
                        ep.Affinity.LearnedTtlSeconds = 10;

                        Check.True(await svc.LearnAsync(ep, "b", "sess-1", null, null), "learned");
                        Check.False(await svc.LearnAsync(ep, "b", null, null, null), "no header, nothing learned");
                        Check.Equal("b", await svc.LookupAsync("mcp", "sess-1"), "looked up");
                        Check.True(await svc.LookupAsync("other", "sess-1") == null, "per endpoint");

                        clock.Advance(8);
                        OriginSelection hit = new OriginSelection { Reason = SelectionReasonEnum.Learned };
                        Check.True(await svc.OnSelectedAsync(ep, "sess-1", "b", hit, false), "hit");
                        await Task.Delay(50);
                        clock.Advance(8);
                        Check.Equal("b", await svc.LookupAsync("mcp", "sess-1"), "the hit started the ttl again");
                        Check.False(await svc.LearnAsync(ep, "b", "sess-1", "sess-1", "b"), "an echo of the same value on the same origin is not rewritten");

                        clock.Advance(11);
                        Check.True(await svc.LookupAsync("mcp", "sess-1") == null, "expired after the ttl");

                        await svc.LearnAsync(ep, "a", "sess-2", null, null);
                        Check.True(await svc.ForgetAsync("mcp", "sess-2"), "forgotten");
                        Check.True(await svc.LookupAsync("mcp", "sess-2") == null, "gone");
                    }),
                    AsyncCase(s, "UnavailableRemovesEntry", "origin_unavailable removes the entry; a miss leaves the store alone", async () =>
                    {
                        FaultySharedStateStore store = new FaultySharedStateStore();
                        LearnedAffinityService svc = new LearnedAffinityService(store);
                        ApiEndpoint ep = LearningEndpoint("a", "b");
                        await svc.LearnAsync(ep, "b", "sess-1", null, null);
                        OriginSelection fallback = new OriginSelection { Reason = SelectionReasonEnum.LoadBalancer, LearnedOriginUnavailable = true };
                        Check.False(await svc.OnSelectedAsync(ep, "sess-1", "b", fallback, false), "not a hit");
                        Check.True(await svc.LookupAsync("mcp", "sess-1") == null, "entry removed");
                        Check.False(await svc.OnSelectedAsync(ep, "sess-9", null, fallback, false), "miss");
                    }),
                    AsyncCase(s, "DeleteDoesNotRefresh", "a DELETE hit does not write the entry again", async () =>
                    {
                        FaultySharedStateStore store = new FaultySharedStateStore();
                        LearnedAffinityService svc = new LearnedAffinityService(store);
                        ApiEndpoint ep = LearningEndpoint("a");
                        await svc.LearnAsync(ep, "a", "sess-1", null, null);
                        int before = store.Operations;
                        await svc.OnSelectedAsync(ep, "sess-1", "a", new OriginSelection { Reason = SelectionReasonEnum.Learned }, true);
                        await Task.Delay(50);
                        Check.Equal(before, store.Operations, "no refresh write");
                    }),
                    AsyncCase(s, "LateRefreshDoesNotRestore", "a refresh still on its way to the store when another instance handles the session's DELETE does not bring the entry back (7.4.1)", async () =>
                    {
                        FaultySharedStateStore store = new FaultySharedStateStore();
                        LearnedAffinityService a = new LearnedAffinityService(store);
                        LearnedAffinityService b = new LearnedAffinityService(store);
                        ApiEndpoint ep = LearningEndpoint("a", "b");
                        await a.LearnAsync(ep, "b", "sess-1", null, null);
                        TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        store.HoldRefresh = release.Task;
                        Check.True(await a.OnSelectedAsync(ep, "sess-1", "b", new OriginSelection { Reason = SelectionReasonEnum.Learned }, false), "hit on instance A, refresh held");
                        Check.Equal(1L, a.CountSessionsByOrigin()["b"], "A tracks the session");
                        Check.True(await b.ForgetAsync("mcp", "sess-1"), "DELETE on instance B");
                        release.SetResult();
                        Check.True(await V6IntKit.WaitUntilAsync(() => a.CountSessionsByOrigin().Count == 0, 10000), "A forgets it too once its refresh finds nothing");
                        Check.True(await a.LookupAsync("mcp", "sess-1") == null, "still deleted for A");
                        Check.True(await b.LookupAsync("mcp", "sess-1") == null, "still deleted for B");
                    }),
                    AsyncCase(s, "StoreFailureIsAMiss", "store failures never throw: lookups miss, writes are skipped", async () =>
                    {
                        FaultySharedStateStore store = new FaultySharedStateStore { Fail = true };
                        LearnedAffinityService svc = new LearnedAffinityService(store);
                        ApiEndpoint ep = LearningEndpoint("a");
                        Check.True(await svc.LookupAsync("mcp", "sess-1") == null, "lookup misses");
                        Check.False(await svc.LearnAsync(ep, "a", "sess-1", null, null), "write skipped");
                        Check.False(await svc.ForgetAsync("mcp", "sess-1"), "delete skipped");
                    })
                });
        }

        #endregion
    }
}
