namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core.Policies;
    using Touchstone.Core;

    /// <summary>
    /// Network-free unit tests for the v6 traffic policies: the token-bucket <see cref="RateLimiter"/> and
    /// <see cref="RateLimitPolicy"/>, the sliding-window <see cref="RetryBudget"/>, <see cref="RetryPolicy"/>
    /// (retryable statuses and backoff), <see cref="TimeoutPolicy"/>, and <see cref="StatusCodeSet"/>.
    /// Time is driven by a manual clock so every refill and window calculation is deterministic.
    /// </summary>
    public static class V6TrafficUnitSuites
    {
        #region Public-Members

        /// <summary>
        /// All traffic unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    RateLimiterSuite(),
                    RetrySuite(),
                    TimeoutAndStatusSuite()
                };
            }
        }

        #endregion

        #region Private-Members

        private const string RateSuiteId = "V6Unit_RateLimiter";
        private const string RetrySuiteId = "V6Unit_Retry";
        private const string TimeoutSuiteId = "V6Unit_TimeoutStatusCodes";

        #endregion

        #region Suites

        private static TestSuiteDescriptor RateLimiterSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                R("PolicyDefaults", "RateLimitPolicy defaults: disabled, 100 per 60s, burst 0, ClientIp, headers on", () =>
                {
                    RateLimitPolicy p = new RateLimitPolicy();
                    Check.False(p.Enabled, "Enabled");
                    Check.Equal(100, p.PermitLimit, "PermitLimit");
                    Check.Equal(60, p.WindowSeconds, "WindowSeconds");
                    Check.Equal(0, p.Burst, "Burst");
                    Check.Equal(RequestKeySourceEnum.ClientIp, p.KeySource, "KeySource");
                    Check.True(p.KeyName == null, "KeyName null");
                    Check.True(p.IncludeHeaders, "IncludeHeaders");
                    Check.Equal(100, p.EffectiveBurst, "EffectiveBurst defaults to PermitLimit");
                }),

                R("EffectiveBurstUsesBurstWhenSet", "EffectiveBurst is Burst when greater than zero (larger or smaller than PermitLimit)", () =>
                {
                    Check.Equal(25, new RateLimitPolicy { PermitLimit = 10, Burst = 25 }.EffectiveBurst, "burst above permit");
                    Check.Equal(3, new RateLimitPolicy { PermitLimit = 10, Burst = 3 }.EffectiveBurst, "burst below permit");
                    Check.Equal(10, new RateLimitPolicy { PermitLimit = 10, Burst = 0 }.EffectiveBurst, "zero burst uses permit");
                    Check.Equal(10, new RateLimitPolicy { PermitLimit = 10, Burst = -5 }.EffectiveBurst, "negative burst clamps to 0, uses permit");
                }),

                R("NullPolicyThrows", "TryAcquire with a null policy throws ArgumentNullException", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    Check.Throws<ArgumentNullException>(() => rl.TryAcquire("s", "k", null!), "null policy");
                }),

                R("NullClockThrows", "Constructing with a null clock throws ArgumentNullException", () =>
                {
                    Check.Throws<ArgumentNullException>(() => new RateLimiter(null!), "null clock");
                }),

                R("FirstRequestValues", "First request: allowed, Limit=capacity, Remaining=capacity-1, Reset=time to refill one token", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    RateLimitDecision d = rl.TryAcquire("ep", "k", Policy(10, 10));
                    Check.True(d.Allowed, "allowed");
                    Check.Equal(10, d.Limit, "limit");
                    Check.Equal(9, d.Remaining, "remaining");
                    Check.Equal(1, d.ResetSeconds, "reset (1 missing token at 1 token/s)");
                    Check.Equal(0, d.RetryAfterSeconds, "retry-after is 0 when allowed");
                    Check.Equal("k", d.Key, "key echoed");
                }),

                R("ExhaustExactlyCapacity", "Exactly PermitLimit requests pass instantly; the next is rejected", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    RateLimitPolicy p = Policy(10, 10);
                    for (int i = 0; i < 10; i++)
                    {
                        RateLimitDecision ok = rl.TryAcquire("ep", "k", p);
                        Check.True(ok.Allowed, "request " + (i + 1) + " allowed");
                        Check.Equal(9 - i, ok.Remaining, "remaining after request " + (i + 1));
                        Check.Equal(i + 1, ok.ResetSeconds, "reset after request " + (i + 1));
                    }
                    RateLimitDecision denied = rl.TryAcquire("ep", "k", p);
                    Check.False(denied.Allowed, "11th rejected");
                    Check.Equal(0, denied.Remaining, "remaining 0");
                    Check.Equal(1, denied.RetryAfterSeconds, "retry-after 1s at 1 token/s");
                    Check.Equal(10, denied.ResetSeconds, "reset 10s to full");
                    Check.Equal(10, denied.Limit, "limit");
                }),

                R("RefillAfterWait", "Tokens refill continuously at PermitLimit/WindowSeconds", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RateLimiter rl = new RateLimiter(clock.Func());
                    RateLimitPolicy p = Policy(10, 10);
                    Drain(rl, "ep", "k", p, 10);
                    clock.Advance(0.5);
                    RateLimitDecision half = rl.TryAcquire("ep", "k", p);
                    Check.False(half.Allowed, "half a token is not enough");
                    Check.Equal(1, half.RetryAfterSeconds, "retry-after rounds up and is at least 1");
                    clock.Advance(0.5);
                    Check.True(rl.TryAcquire("ep", "k", p).Allowed, "a full token after 1s");
                    Check.False(rl.TryAcquire("ep", "k", p).Allowed, "and only one");
                    clock.Advance(3);
                    int allowed = Drain(rl, "ep", "k", p, 20);
                    Check.Equal(3, allowed, "3 tokens after 3s");
                }),

                R("RetryAfterSlowRate", "Retry-After and Reset reflect slow refill rates exactly (1 per 4s)", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RateLimiter rl = new RateLimiter(clock.Func());
                    RateLimitPolicy p = Policy(1, 4);
                    RateLimitDecision first = rl.TryAcquire("ep", "k", p);
                    Check.True(first.Allowed, "first allowed");
                    Check.Equal(4, first.ResetSeconds, "reset 4s");
                    RateLimitDecision d = rl.TryAcquire("ep", "k", p);
                    Check.False(d.Allowed, "second rejected");
                    Check.Equal(4, d.RetryAfterSeconds, "retry-after 4s");
                    Check.Equal(4, d.ResetSeconds, "reset 4s");
                    clock.Advance(2);
                    d = rl.TryAcquire("ep", "k", p);
                    Check.False(d.Allowed, "still rejected after 2s");
                    Check.Equal(2, d.RetryAfterSeconds, "retry-after 2s");
                    Check.Equal(2, d.ResetSeconds, "reset 2s");
                    clock.Advance(2);
                    Check.True(rl.TryAcquire("ep", "k", p).Allowed, "allowed after 4s total");
                }),

                R("BurstAbovePermit", "Burst above PermitLimit allows a larger initial burst; refill rate still PermitLimit/Window", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RateLimiter rl = new RateLimiter(clock.Func());
                    RateLimitPolicy p = Policy(2, 1, 5);
                    RateLimitDecision first = rl.TryAcquire("ep", "k", p);
                    Check.Equal(5, first.Limit, "limit is burst");
                    Check.Equal(4, first.Remaining, "remaining");
                    Check.Equal(4, Drain(rl, "ep", "k", p, 10), "4 more of the burst");
                    RateLimitDecision d = rl.TryAcquire("ep", "k", p);
                    Check.False(d.Allowed, "6th rejected");
                    Check.Equal(1, d.RetryAfterSeconds, "retry-after ceil(0.5s)=1");
                    Check.Equal(3, d.ResetSeconds, "reset ceil(5/2)=3");
                    clock.Advance(0.5);
                    Check.True(rl.TryAcquire("ep", "k", p).Allowed, "one token after 0.5s at 2/s");
                }),

                R("BurstBelowPermit", "Burst below PermitLimit caps the bucket capacity", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RateLimiter rl = new RateLimiter(clock.Func());
                    RateLimitPolicy p = Policy(100, 1, 2);
                    Check.Equal(2, Drain(rl, "ep", "k", p, 10), "only 2 instantly");
                    clock.Advance(60);
                    Check.Equal(2, Drain(rl, "ep", "k", p, 10), "refill capped at 2 even after a long idle period");
                }),

                R("RefillCappedAtCapacity", "A long idle period never accumulates more than capacity", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RateLimiter rl = new RateLimiter(clock.Func());
                    RateLimitPolicy p = Policy(5, 1);
                    Drain(rl, "ep", "k", p, 5);
                    clock.Advance(1000);
                    Check.Equal(5, Drain(rl, "ep", "k", p, 50), "capacity 5");
                }),

                R("PerKeyIsolation", "Different keys in one scope have independent buckets", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    RateLimitPolicy p = Policy(2, 60);
                    Drain(rl, "ep", "alice", p, 2);
                    Check.False(rl.TryAcquire("ep", "alice", p).Allowed, "alice exhausted");
                    Check.True(rl.TryAcquire("ep", "bob", p).Allowed, "bob unaffected");
                    Check.Equal(2, rl.PartitionCount, "two partitions");
                }),

                R("PerScopeIsolation", "The same key in different scopes has independent buckets", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    RateLimitPolicy p = Policy(1, 60);
                    Check.True(rl.TryAcquire("ep1", "k", p).Allowed, "ep1 first");
                    Check.False(rl.TryAcquire("ep1", "k", p).Allowed, "ep1 exhausted");
                    Check.True(rl.TryAcquire("ep2", "k", p).Allowed, "ep2 independent");
                }),

                R("KeysCaseSensitive", "Partition keys are ordinal (case-sensitive)", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    RateLimitPolicy p = Policy(1, 60);
                    Check.True(rl.TryAcquire("ep", "Key", p).Allowed, "Key");
                    Check.True(rl.TryAcquire("ep", "key", p).Allowed, "key is a different partition");
                }),

                R("NullScopeAndKey", "Null scope and key are treated as empty strings", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    RateLimitPolicy p = Policy(1, 60);
                    RateLimitDecision d = rl.TryAcquire(null!, null!, p);
                    Check.True(d.Allowed, "first allowed");
                    Check.Equal("", d.Key, "null key reported as empty");
                    Check.False(rl.TryAcquire("", "", p).Allowed, "empty scope/key shares the bucket");
                }),

                R("SignatureChangeResets", "Changing PermitLimit resets the bucket to the new capacity", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    Drain(rl, "ep", "k", Policy(5, 60), 5);
                    Check.False(rl.TryAcquire("ep", "k", Policy(5, 60)).Allowed, "exhausted under old policy");
                    Check.Equal(3, Drain(rl, "ep", "k", Policy(3, 60), 10), "new capacity 3 available after limit change");
                }),

                R("WindowChangeResets", "Changing WindowSeconds resets the bucket", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    Drain(rl, "ep", "k", Policy(2, 60), 2);
                    Check.Equal(2, Drain(rl, "ep", "k", Policy(2, 30), 10), "window change refills");
                }),

                R("BurstChangeResets", "Changing Burst resets the bucket", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    Drain(rl, "ep", "k", Policy(2, 60), 2);
                    Check.Equal(4, Drain(rl, "ep", "k", Policy(2, 60, 4), 10), "burst change refills to new capacity");
                }),

                R("EquivalentPolicyNoReset", "A new policy object with equal values (or Burst equal to PermitLimit) does not reset", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    Drain(rl, "ep", "k", Policy(3, 60), 3);
                    Check.False(rl.TryAcquire("ep", "k", Policy(3, 60)).Allowed, "equal values keep state");
                    Check.False(rl.TryAcquire("ep", "k", Policy(3, 60, 3)).Allowed, "burst==permit has the same signature");
                    RateLimitPolicy other = Policy(3, 60);
                    other.KeySource = RequestKeySourceEnum.Header;
                    other.IncludeHeaders = false;
                    Check.False(rl.TryAcquire("ep", "k", other).Allowed, "non-limit fields do not reset");
                }),

                R("ResetScope", "Reset(scope) removes only that scope's partitions (prefix-safe)", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    RateLimitPolicy p = Policy(1, 60);
                    rl.TryAcquire("a", "k1", p);
                    rl.TryAcquire("a", "k2", p);
                    rl.TryAcquire("ab", "k1", p);
                    rl.TryAcquire("b", "k1", p);
                    Check.Equal(4, rl.PartitionCount, "4 partitions");
                    rl.Reset("a");
                    Check.Equal(2, rl.PartitionCount, "scope a removed, ab and b kept");
                    Check.True(rl.TryAcquire("a", "k1", p).Allowed, "a/k1 fresh");
                    Check.False(rl.TryAcquire("ab", "k1", p).Allowed, "ab/k1 still exhausted");
                    Check.False(rl.TryAcquire("b", "k1", p).Allowed, "b/k1 still exhausted");
                }),

                R("ResetUnknownScope", "Reset of an unknown scope is a no-op", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    rl.TryAcquire("a", "k", Policy(1, 60));
                    rl.Reset("zzz");
                    Check.Equal(1, rl.PartitionCount, "unchanged");
                }),

                R("ResetAll", "Reset() clears every partition", () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    RateLimitPolicy p = Policy(1, 60);
                    rl.TryAcquire("a", "k", p);
                    rl.TryAcquire("b", "k", p);
                    rl.Reset();
                    Check.Equal(0, rl.PartitionCount, "cleared");
                    Check.True(rl.TryAcquire("a", "k", p).Allowed, "fresh after reset");
                }),

                R("MaxPartitionsClamp", "MaxPartitions defaults to 100,000 and is clamped to a minimum of 100", () =>
                {
                    RateLimiter rl = new RateLimiter();
                    Check.Equal(100000, rl.MaxPartitions, "default");
                    rl.MaxPartitions = 5;
                    Check.Equal(100, rl.MaxPartitions, "min 100");
                    rl.MaxPartitions = -1;
                    Check.Equal(100, rl.MaxPartitions, "negative clamps to 100");
                    rl.MaxPartitions = 250000;
                    Check.Equal(250000, rl.MaxPartitions, "large values kept");
                }),

                R("SweepRemovesIdle", "Partitions idle more than an hour are swept on a later request", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RateLimiter rl = new RateLimiter(clock.Func());
                    RateLimitPolicy p = Policy(1, 60);
                    rl.TryAcquire("ep", "old", p);
                    clock.Advance(3601);
                    rl.TryAcquire("ep", "new", p);
                    Check.Equal(1, rl.PartitionCount, "idle partition swept");
                }),

                R("SweepKeepsRecent", "Partitions idle exactly one hour (or less) are kept", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RateLimiter rl = new RateLimiter(clock.Func());
                    RateLimitPolicy p = Policy(1, 60);
                    rl.TryAcquire("ep", "old", p);
                    clock.Advance(3600);
                    rl.TryAcquire("ep", "new", p);
                    Check.Equal(2, rl.PartitionCount, "not yet stale");
                }),

                R("SweepOverCapacityEvictsOldest", "Over MaxPartitions the oldest ~10% are evicted; recent partitions keep their state", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RateLimiter rl = new RateLimiter(clock.Func());
                    rl.MaxPartitions = 100;
                    RateLimitPolicy p = Policy(1, 3600);
                    for (int i = 0; i < 100; i++)
                    {
                        rl.TryAcquire("ep", "k" + i, p);
                        clock.Advance(0.01);
                    }
                    Check.Equal(100, rl.PartitionCount, "100 partitions before eviction");
                    rl.TryAcquire("ep", "k100", p);
                    Check.Equal(90, rl.PartitionCount, "11 oldest evicted, 1 added");
                    Check.True(rl.TryAcquire("ep", "k0", p).Allowed, "oldest (evicted) partition starts fresh");
                    Check.False(rl.TryAcquire("ep", "k50", p).Allowed, "recent partition kept its exhausted state");
                }),

                R("ClockBackwardsSafe", "A clock that moves backwards never adds tokens or throws", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RateLimiter rl = new RateLimiter(clock.Func());
                    RateLimitPolicy p = Policy(2, 1);
                    Drain(rl, "ep", "k", p, 2);
                    clock.Advance(-30);
                    RateLimitDecision d = rl.TryAcquire("ep", "k", p);
                    Check.False(d.Allowed, "still rejected");
                    Check.True(d.RetryAfterSeconds >= 1, "retry-after positive");
                }),

                AR("ConcurrentAcquires", "Concurrent acquires on one partition never exceed capacity", async () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    RateLimitPolicy p = Policy(100, 3600);
                    int allowed = 0;
                    List<Task> tasks = new List<Task>();
                    for (int t = 0; t < 8; t++)
                    {
                        tasks.Add(Task.Run(() =>
                        {
                            for (int i = 0; i < 250; i++)
                                if (rl.TryAcquire("ep", "shared", p).Allowed) Interlocked.Increment(ref allowed);
                        }));
                    }
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                    Check.Equal(100, allowed, "exactly capacity allowed across 2000 concurrent attempts");
                }),

                AR("ConcurrentManyKeys", "Concurrent acquires on distinct keys each get their own capacity", async () =>
                {
                    RateLimiter rl = new RateLimiter(new PolicyTestKit.ManualClock().Func());
                    RateLimitPolicy p = Policy(5, 3600);
                    int allowed = 0;
                    List<Task> tasks = new List<Task>();
                    for (int t = 0; t < 10; t++)
                    {
                        string key = "key-" + t;
                        tasks.Add(Task.Run(() =>
                        {
                            for (int i = 0; i < 20; i++)
                                if (rl.TryAcquire("ep", key, p).Allowed) Interlocked.Increment(ref allowed);
                        }));
                    }
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                    Check.Equal(50, allowed, "5 per key x 10 keys");
                    Check.Equal(10, rl.PartitionCount, "10 partitions");
                })
            };

            // Clamping table: property, input, expected.
            AddClampRows(cases, RateSuiteId, "PermitLimit", new int[] { -5, 0, 1, 50, 1000000, 1000001, Int32.MaxValue }, new int[] { 1, 1, 1, 50, 1000000, 1000000, 1000000 }, v => new RateLimitPolicy { PermitLimit = v }.PermitLimit);
            AddClampRows(cases, RateSuiteId, "WindowSeconds", new int[] { -1, 0, 1, 3600, 86400, 86401 }, new int[] { 1, 1, 1, 3600, 86400, 86400 }, v => new RateLimitPolicy { WindowSeconds = v }.WindowSeconds);
            AddClampRows(cases, RateSuiteId, "Burst", new int[] { -1, 0, 7, 1000000, 1000001 }, new int[] { 0, 0, 7, 1000000, 1000000 }, v => new RateLimitPolicy { Burst = v }.Burst);

            return new TestSuiteDescriptor(RateSuiteId, "v6 Rate Limiter (unit)", cases);
        }

        private static TestSuiteDescriptor RetrySuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                T("PolicyDefaults", "RetryPolicy defaults", () =>
                {
                    RetryPolicy p = new RetryPolicy();
                    Check.Equal(0, p.RetryOnStatusCodes.Count, "no codes");
                    Check.Equal(0, p.BackoffBaseMs, "BackoffBaseMs");
                    Check.Equal(2000, p.BackoffMaxMs, "BackoffMaxMs");
                    Check.True(p.Jitter, "Jitter");
                    Check.Equal(0, p.BudgetPercent, "BudgetPercent");
                    Check.Equal(3, p.BudgetMinRetries, "BudgetMinRetries");
                    Check.Equal(10, p.BudgetWindowSeconds, "BudgetWindowSeconds");
                    Check.True(p.RespectRetryAfter, "RespectRetryAfter");
                    Check.Equal(2000, p.MaxRetryAfterMs, "MaxRetryAfterMs");
                }),

                T("NullStatusListBecomesEmpty", "Setting RetryOnStatusCodes to null yields an empty list", () =>
                {
                    RetryPolicy p = new RetryPolicy { RetryOnStatusCodes = null! };
                    Check.True(p.RetryOnStatusCodes != null && p.RetryOnStatusCodes.Count == 0, "empty list");
                }),

                T("Legacy5xxTable", "Without listed codes, any 5xx is retryable only when RetryOn5xx is true", () =>
                {
                    RetryPolicy p = new RetryPolicy();
                    int[] yes = new int[] { 500, 502, 503, 504, 599 };
                    int[] no = new int[] { 200, 301, 404, 429, 499, 600 };
                    foreach (int s in yes)
                    {
                        Check.True(p.IsRetryableStatus(s, true), s + " retryable with RetryOn5xx");
                        Check.False(p.IsRetryableStatus(s, false), s + " not retryable without RetryOn5xx");
                    }
                    foreach (int s in no) Check.False(p.IsRetryableStatus(s, true), s + " never retryable under legacy rule");
                }),

                T("ExplicitListOverrides", "An explicit status list replaces the 5xx rule regardless of RetryOn5xx", () =>
                {
                    RetryPolicy p = new RetryPolicy { RetryOnStatusCodes = new List<int> { 429, 503 } };
                    Check.True(p.IsRetryableStatus(429, false), "429 listed (RetryOn5xx false)");
                    Check.True(p.IsRetryableStatus(503, true), "503 listed");
                    Check.False(p.IsRetryableStatus(500, true), "500 not listed even with RetryOn5xx");
                    Check.False(p.IsRetryableStatus(502, true), "502 not listed");
                    Check.False(p.IsRetryableStatus(200, true), "200 not listed");
                }),

                T("BackoffDisabled", "BackoffBaseMs 0 or retry number below 1 yields no delay", () =>
                {
                    RetryPolicy p = new RetryPolicy();
                    Check.Equal(0, p.ComputeBackoffMs(1, new Random(1)), "base 0");
                    Check.Equal(0, p.ComputeBackoffMs(5, null), "base 0, null rng");
                    RetryPolicy q = new RetryPolicy { BackoffBaseMs = 100, Jitter = false };
                    Check.Equal(0, q.ComputeBackoffMs(0, null), "retry 0");
                    Check.Equal(0, q.ComputeBackoffMs(-3, null), "negative retry");
                }),

                T("BackoffExponentialTable", "Without jitter, backoff doubles per retry and caps at BackoffMaxMs", () =>
                {
                    RetryPolicy p = new RetryPolicy { BackoffBaseMs = 100, BackoffMaxMs = 2000, Jitter = false };
                    int[] expected = new int[] { 100, 200, 400, 800, 1600, 2000, 2000 };
                    for (int i = 0; i < expected.Length; i++)
                        Check.Equal(expected[i], p.ComputeBackoffMs(i + 1, new Random(1)), "retry " + (i + 1));
                    Check.Equal(2000, p.ComputeBackoffMs(1000, null), "huge retry number stays capped");
                    Check.Equal(2000, p.ComputeBackoffMs(Int32.MaxValue, null), "int.MaxValue retry number stays capped");
                }),

                T("BackoffMaxBelowBase", "When BackoffMaxMs is below BackoffBaseMs the base acts as the cap", () =>
                {
                    RetryPolicy p = new RetryPolicy { BackoffBaseMs = 500, BackoffMaxMs = 100, Jitter = false };
                    Check.Equal(500, p.ComputeBackoffMs(1, null), "first");
                    Check.Equal(500, p.ComputeBackoffMs(4, null), "fourth");
                }),

                T("BackoffMaxZero", "BackoffMaxMs 0 still returns the base delay", () =>
                {
                    RetryPolicy p = new RetryPolicy { BackoffBaseMs = 250, BackoffMaxMs = 0, Jitter = false };
                    Check.Equal(250, p.ComputeBackoffMs(3, null), "base acts as cap");
                }),

                T("BackoffLargeValues", "Base and max at 60,000 never overflow", () =>
                {
                    RetryPolicy p = new RetryPolicy { BackoffBaseMs = 60000, BackoffMaxMs = 60000, Jitter = false };
                    Check.Equal(60000, p.ComputeBackoffMs(25, null), "capped");
                }),

                T("JitterNullRng", "With jitter enabled but no random source, the un-jittered value is returned", () =>
                {
                    RetryPolicy p = new RetryPolicy { BackoffBaseMs = 100, Jitter = true };
                    Check.Equal(400, p.ComputeBackoffMs(3, null), "no rng");
                }),

                T("JitterBounds", "Equal jitter keeps each delay within [capped/2, capped] and spans the range", () =>
                {
                    RetryPolicy p = new RetryPolicy { BackoffBaseMs = 100, BackoffMaxMs = 2000, Jitter = true };
                    Random rng = new Random(12345);
                    int[] caps = new int[] { 100, 200, 400, 800, 1600, 2000 };
                    for (int r = 0; r < caps.Length; r++)
                    {
                        int min = Int32.MaxValue;
                        int max = Int32.MinValue;
                        for (int i = 0; i < 3000; i++)
                        {
                            int d = p.ComputeBackoffMs(r + 1, rng);
                            Check.True(d >= caps[r] / 2 && d <= caps[r], "retry " + (r + 1) + " delay " + d + " within bounds");
                            if (d < min) min = d;
                            if (d > max) max = d;
                        }
                        if (r == 0)
                        {
                            Check.Equal(50, min, "lower bound reachable");
                            Check.Equal(100, max, "upper bound reachable");
                        }
                    }
                }),

                T("JitterOddCap", "Jitter with an odd cap uses integer half (101 -> [50,101])", () =>
                {
                    RetryPolicy p = new RetryPolicy { BackoffBaseMs = 101, Jitter = true };
                    Random rng = new Random(7);
                    for (int i = 0; i < 2000; i++)
                    {
                        int d = p.ComputeBackoffMs(1, rng);
                        Check.True(d >= 50 && d <= 101, "delay " + d);
                    }
                }),

                T("JitterDeterministicWithSeed", "Same seed yields the same jittered sequence", () =>
                {
                    RetryPolicy p = new RetryPolicy { BackoffBaseMs = 100, Jitter = true };
                    Random a = new Random(99);
                    Random b = new Random(99);
                    for (int i = 1; i <= 20; i++)
                        Check.Equal(p.ComputeBackoffMs(i, a), p.ComputeBackoffMs(i, b), "retry " + i);
                }),

                T("BudgetDisabledAlwaysAllows", "Budget disabled (0%) or null policy always allows retries", () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 0, BudgetMinRetries = 0 };
                    for (int i = 0; i < 500; i++) Check.True(b.TryAcquireRetry("ep", p), "disabled budget allows retry " + i);
                    for (int i = 0; i < 10; i++) Check.True(b.TryAcquireRetry("ep", null), "null policy allows");
                    b.RecordRequest("ep", null);
                }),

                T("BudgetNullClockThrows", "RetryBudget with a null clock throws", () =>
                {
                    Check.Throws<ArgumentNullException>(() => new RetryBudget(null!), "null clock");
                }),

                T("BudgetMinRetriesOnly", "With no requests, exactly BudgetMinRetries retries are allowed", () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 10, BudgetMinRetries = 3 };
                    for (int i = 0; i < 3; i++) Check.True(b.TryAcquireRetry("ep", p), "retry " + (i + 1));
                    Check.False(b.TryAcquireRetry("ep", p), "4th denied");
                    Check.False(b.TryAcquireRetry("ep", p), "still denied");
                }),

                T("BudgetMinZeroNoRequests", "BudgetMinRetries 0 with no requests denies every retry", () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 50, BudgetMinRetries = 0 };
                    Check.False(b.TryAcquireRetry("ep", p), "denied");
                }),

                T("BudgetPercentOfRequests", "Allowed retries = min + percent of requests in the window", () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 10, BudgetMinRetries = 3 };
                    for (int i = 0; i < 100; i++) b.RecordRequest("ep", p);
                    int granted = 0;
                    for (int i = 0; i < 50; i++) if (b.TryAcquireRetry("ep", p)) granted++;
                    Check.Equal(13, granted, "3 + 10% of 100");
                }),

                T("BudgetFractionalAllowance", "Fractional allowance rounds down (15 requests at 10% = 1.5 -> 1)", () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 10, BudgetMinRetries = 0 };
                    for (int i = 0; i < 15; i++) b.RecordRequest("ep", p);
                    Check.True(b.TryAcquireRetry("ep", p), "first");
                    Check.False(b.TryAcquireRetry("ep", p), "second exceeds 1.5");
                }),

                T("BudgetHundredPercent", "100% budget allows one retry per request (plus min)", () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 100, BudgetMinRetries = 1 };
                    for (int i = 0; i < 4; i++) b.RecordRequest("ep", p);
                    int granted = 0;
                    for (int i = 0; i < 20; i++) if (b.TryAcquireRetry("ep", p)) granted++;
                    Check.Equal(5, granted, "4 + 1");
                }),

                T("BudgetDeniedNotCounted", "A denied retry is not counted; new requests reopen the budget", () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 10, BudgetMinRetries = 0 };
                    for (int i = 0; i < 5; i++) Check.False(b.TryAcquireRetry("ep", p), "denied " + i);
                    for (int i = 0; i < 10; i++) b.RecordRequest("ep", p);
                    Check.True(b.TryAcquireRetry("ep", p), "one retry after 10 requests");
                    Check.False(b.TryAcquireRetry("ep", p), "then denied");
                }),

                T("BudgetRecordIgnoredWhenDisabled", "Requests recorded while disabled do not count once enabled", () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy off = new RetryPolicy { BudgetPercent = 0 };
                    for (int i = 0; i < 100; i++) b.RecordRequest("ep", off);
                    RetryPolicy on = new RetryPolicy { BudgetPercent = 50, BudgetMinRetries = 0 };
                    Check.False(b.TryAcquireRetry("ep", on), "nothing recorded while disabled");
                }),

                T("BudgetPerScope", "Budgets are tracked per scope; null scope is the empty scope", () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 10, BudgetMinRetries = 1 };
                    Check.True(b.TryAcquireRetry("a", p), "a first");
                    Check.False(b.TryAcquireRetry("a", p), "a exhausted");
                    Check.True(b.TryAcquireRetry("b", p), "b independent");
                    Check.True(b.TryAcquireRetry(null!, p), "null scope first");
                    Check.False(b.TryAcquireRetry("", p), "empty scope shares with null scope");
                }),

                T("BudgetWindowExpiry", "Retries expire after BudgetWindowSeconds (not before)", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RetryBudget b = new RetryBudget(clock.Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 10, BudgetMinRetries = 3, BudgetWindowSeconds = 10 };
                    for (int i = 0; i < 3; i++) b.TryAcquireRetry("ep", p);
                    Check.False(b.TryAcquireRetry("ep", p), "exhausted");
                    clock.Advance(9);
                    Check.False(b.TryAcquireRetry("ep", p), "still inside window at 9s");
                    clock.Advance(1);
                    Check.True(b.TryAcquireRetry("ep", p), "window slid past at 10s");
                }),

                T("BudgetLongGapClears", "A gap longer than the window clears all counts", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RetryBudget b = new RetryBudget(clock.Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 10, BudgetMinRetries = 2, BudgetWindowSeconds = 5 };
                    b.TryAcquireRetry("ep", p);
                    b.TryAcquireRetry("ep", p);
                    clock.Advance(1000);
                    Check.True(b.TryAcquireRetry("ep", p), "first after gap");
                    Check.True(b.TryAcquireRetry("ep", p), "second after gap");
                    Check.False(b.TryAcquireRetry("ep", p), "third denied");
                }),

                T("BudgetSlidingRequests", "Requests and retries slide out of the window second by second", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RetryBudget b = new RetryBudget(clock.Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 50, BudgetMinRetries = 0, BudgetWindowSeconds = 10 };
                    for (int i = 0; i < 4; i++) b.RecordRequest("ep", p);
                    Check.True(b.TryAcquireRetry("ep", p), "1 of 2");
                    Check.True(b.TryAcquireRetry("ep", p), "2 of 2");
                    Check.False(b.TryAcquireRetry("ep", p), "budget of 2 used");
                    clock.Advance(5);
                    b.RecordRequest("ep", p);
                    b.RecordRequest("ep", p);
                    Check.True(b.TryAcquireRetry("ep", p), "6 requests allow 3");
                    Check.False(b.TryAcquireRetry("ep", p), "3 used");
                    clock.Advance(5);
                    // The t0 second (4 requests, 2 retries) has left; 2 requests and 1 retry remain.
                    Check.False(b.TryAcquireRetry("ep", p), "2 requests allow 1, already used");
                    b.RecordRequest("ep", p);
                    b.RecordRequest("ep", p);
                    Check.True(b.TryAcquireRetry("ep", p), "4 requests allow 2");
                    Check.False(b.TryAcquireRetry("ep", p), "2 used");
                }),

                T("BudgetWindowSizeChange", "Changing BudgetWindowSeconds resets the scope's counters", () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy p10 = new RetryPolicy { BudgetPercent = 10, BudgetMinRetries = 2, BudgetWindowSeconds = 10 };
                    b.TryAcquireRetry("ep", p10);
                    b.TryAcquireRetry("ep", p10);
                    Check.False(b.TryAcquireRetry("ep", p10), "exhausted with 10s window");
                    RetryPolicy p20 = new RetryPolicy { BudgetPercent = 10, BudgetMinRetries = 2, BudgetWindowSeconds = 20 };
                    Check.True(b.TryAcquireRetry("ep", p20), "fresh counters after window change");
                    Check.True(b.TryAcquireRetry("ep", p20), "second");
                    Check.False(b.TryAcquireRetry("ep", p20), "third denied");
                }),

                T("BudgetWindowOneSecond", "A 1-second window resets every second", () =>
                {
                    PolicyTestKit.ManualClock clock = new PolicyTestKit.ManualClock();
                    RetryBudget b = new RetryBudget(clock.Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 1, BudgetMinRetries = 1, BudgetWindowSeconds = 1 };
                    Check.True(b.TryAcquireRetry("ep", p), "first");
                    Check.False(b.TryAcquireRetry("ep", p), "second same second");
                    clock.Advance(0.5);
                    Check.False(b.TryAcquireRetry("ep", p), "same second boundary");
                    clock.Advance(0.5);
                    Check.True(b.TryAcquireRetry("ep", p), "next second");
                }),

                AT("BudgetConcurrent", "Concurrent retry acquisitions never exceed the budget", async () =>
                {
                    RetryBudget b = new RetryBudget(new PolicyTestKit.ManualClock().Func());
                    RetryPolicy p = new RetryPolicy { BudgetPercent = 10, BudgetMinRetries = 5 };
                    for (int i = 0; i < 200; i++) b.RecordRequest("ep", p);
                    int granted = 0;
                    List<Task> tasks = new List<Task>();
                    for (int t = 0; t < 8; t++)
                    {
                        tasks.Add(Task.Run(() =>
                        {
                            for (int i = 0; i < 50; i++) if (b.TryAcquireRetry("ep", p)) Interlocked.Increment(ref granted);
                        }));
                    }
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                    Check.Equal(25, granted, "5 + 10% of 200");
                })
            };

            AddClampRows(cases, RetrySuiteId, "BackoffBaseMs", new int[] { -1, 0, 60000, 60001 }, new int[] { 0, 0, 60000, 60000 }, v => new RetryPolicy { BackoffBaseMs = v }.BackoffBaseMs);
            AddClampRows(cases, RetrySuiteId, "BackoffMaxMs", new int[] { -1, 0, 60000, 60001 }, new int[] { 0, 0, 60000, 60000 }, v => new RetryPolicy { BackoffMaxMs = v }.BackoffMaxMs);
            AddClampRows(cases, RetrySuiteId, "BudgetPercent", new int[] { -1, 0, 100, 101 }, new int[] { 0, 0, 100, 100 }, v => new RetryPolicy { BudgetPercent = v }.BudgetPercent);
            AddClampRows(cases, RetrySuiteId, "BudgetMinRetries", new int[] { -1, 0, 10000, 10001 }, new int[] { 0, 0, 10000, 10000 }, v => new RetryPolicy { BudgetMinRetries = v }.BudgetMinRetries);
            AddClampRows(cases, RetrySuiteId, "BudgetWindowSeconds", new int[] { -1, 0, 1, 3600, 3601 }, new int[] { 1, 1, 1, 3600, 3600 }, v => new RetryPolicy { BudgetWindowSeconds = v }.BudgetWindowSeconds);
            AddClampRows(cases, RetrySuiteId, "MaxRetryAfterMs", new int[] { -1, 0, 60000, 60001 }, new int[] { 0, 0, 60000, 60000 }, v => new RetryPolicy { MaxRetryAfterMs = v }.MaxRetryAfterMs);

            return new TestSuiteDescriptor(RetrySuiteId, "v6 Retry Policy and Budget (unit)", cases);
        }

        private static TestSuiteDescriptor TimeoutAndStatusSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                S("TimeoutDefaults", "TimeoutPolicy defaults are all zero (disabled)", () =>
                {
                    TimeoutPolicy t = new TimeoutPolicy();
                    Check.Equal(0, t.ConnectTimeoutMs, "connect");
                    Check.Equal(0, t.ResponseHeadersTimeoutMs, "response headers");
                    Check.Equal(0, t.IdleTimeoutMs, "idle");
                }),

                S("StatusParseNullEmpty", "Null, empty, whitespace, and comma-only lists fail with an 'empty' error", () =>
                {
                    string?[] inputs = new string?[] { null, "", "   ", ",", " , , " };
                    foreach (string? input in inputs)
                    {
                        bool ok = StatusCodeSet.TryParse(input, out StatusCodeSet? set, out string? error);
                        Check.False(ok, "'" + input + "' rejected");
                        Check.True(set == null, "set null");
                        Check.Contains(error ?? "", "empty", "error mentions empty");
                    }
                }),

                S("StatusParseSuccessNoError", "A successful parse returns a set and a null error", () =>
                {
                    Check.True(StatusCodeSet.TryParse("200", out StatusCodeSet? set, out string? error), "parsed");
                    Check.True(set != null, "set");
                    Check.True(error == null, "no error");
                }),

                S("StatusErrorMessages", "Error messages name the offending part", () =>
                {
                    StatusCodeSet.TryParse("200,abc", out _, out string? e1);
                    Check.Contains(e1 ?? "", "Invalid status code 'abc'", "single code error");
                    StatusCodeSet.TryParse("200-2x9", out _, out string? e2);
                    Check.Contains(e2 ?? "", "Invalid status code range '200-2x9'", "range error");
                    StatusCodeSet.TryParse("300-200", out _, out string? e3);
                    Check.Contains(e3 ?? "", "ends before it starts", "reversed range error");
                })
            };

            // EffectiveResponseHeadersTimeoutMs table: endpointTimeout, responseHeadersTimeout, expected.
            int[][] effective = new int[][]
            {
                new int[] { 0, 0, 0 },
                new int[] { -5, 0, 0 },
                new int[] { 1000, 0, 1000 },
                new int[] { 0, 500, 500 },
                new int[] { -1, 500, 500 },
                new int[] { 1000, 500, 500 },
                new int[] { 500, 1000, 500 },
                new int[] { 700, 700, 700 },
                new int[] { Int32.MaxValue, 3600000, 3600000 }
            };
            foreach (int[] row in effective)
            {
                int ep = row[0];
                int rh = row[1];
                int exp = row[2];
                cases.Add(S("Effective_" + ep + "_" + rh, "EffectiveResponseHeadersTimeoutMs(endpoint=" + ep + ", policy=" + rh + ") = " + exp, () =>
                {
                    TimeoutPolicy t = new TimeoutPolicy { ResponseHeadersTimeoutMs = rh };
                    Check.Equal(exp, t.EffectiveResponseHeadersTimeoutMs(ep), "effective");
                }));
            }

            AddClampRows(cases, TimeoutSuiteId, "ConnectTimeoutMs", new int[] { -1, 0, 600000, 600001 }, new int[] { 0, 0, 600000, 600000 }, v => new TimeoutPolicy { ConnectTimeoutMs = v }.ConnectTimeoutMs);
            AddClampRows(cases, TimeoutSuiteId, "ResponseHeadersTimeoutMs", new int[] { -1, 0, 3600000, 3600001 }, new int[] { 0, 0, 3600000, 3600000 }, v => new TimeoutPolicy { ResponseHeadersTimeoutMs = v }.ResponseHeadersTimeoutMs);
            AddClampRows(cases, TimeoutSuiteId, "IdleTimeoutMs", new int[] { -1, 0, 3600000, 3600001 }, new int[] { 0, 0, 3600000, 3600000 }, v => new TimeoutPolicy { IdleTimeoutMs = v }.IdleTimeoutMs);

            // StatusCodeSet success table: text, contained codes, excluded codes (space separated).
            string[][] good = new string[][]
            {
                new string[] { "Single", "200", "200", "199 201 0 -1" },
                new string[] { "Range", "200-299", "200 250 299", "199 300" },
                new string[] { "RangeAndCodes", "200-299,301,404", "200 299 301 404", "300 302 403 405 500" },
                new string[] { "Whitespace", " 200 , 404 ", "200 404", "201 403" },
                new string[] { "SpacesInRange", "200 - 204", "200 202 204", "205" },
                new string[] { "LowerBound", "100", "100", "99 101" },
                new string[] { "UpperBound", "599", "599", "598 600" },
                new string[] { "FullRange", "100-599", "100 350 599", "99 600" },
                new string[] { "DegenerateRange", "200-200", "200", "199 201" },
                new string[] { "EmptyPartsSkipped", "200,,404,", "200 404", "300" },
                new string[] { "Overlapping", "200-300,250-260,300", "200 255 300", "301" },
                new string[] { "Unordered", "500,200", "500 200", "300" }
            };
            foreach (string[] row in good)
            {
                string text = row[1];
                string[] inc = row[2].Split(' ');
                string[] exc = row[3].Split(' ');
                cases.Add(S("Parse_" + row[0], "StatusCodeSet '" + text + "' parses; contains " + row[2] + "; excludes " + row[3], () =>
                {
                    Check.True(StatusCodeSet.TryParse(text, out StatusCodeSet? set, out string? error), "parsed: " + error);
                    foreach (string c in inc) Check.True(set!.Contains(Int32.Parse(c)), "contains " + c);
                    foreach (string c in exc) Check.False(set!.Contains(Int32.Parse(c)), "excludes " + c);
                }));
            }

            string[][] bad = new string[][]
            {
                new string[] { "BelowMin", "99" },
                new string[] { "AboveMax", "600" },
                new string[] { "Zero", "0" },
                new string[] { "Alpha", "abc" },
                new string[] { "Mixed", "2OO" },
                new string[] { "LeadingDash", "-200" },
                new string[] { "Plus", "+200" },
                new string[] { "TrailingDash", "200-" },
                new string[] { "Reversed", "300-200" },
                new string[] { "DoubleRange", "200-299-300" },
                new string[] { "RangeAboveMax", "500-600" },
                new string[] { "RangeBelowMin", "50-200" },
                new string[] { "Decimal", "200.5" },
                new string[] { "OneBadInList", "200,abc,404" },
                new string[] { "Semicolon", "200;404" },
                new string[] { "InnerSpace", "2 00" },
                new string[] { "Overflow", "99999999999" }
            };
            foreach (string[] row in bad)
            {
                string text = row[1];
                cases.Add(S("Reject_" + row[0], "StatusCodeSet '" + text + "' is rejected with an error", () =>
                {
                    Check.False(StatusCodeSet.TryParse(text, out StatusCodeSet? set, out string? error), "rejected");
                    Check.True(set == null, "set null");
                    Check.True(!String.IsNullOrEmpty(error), "error message");
                }));
            }

            return new TestSuiteDescriptor(TimeoutSuiteId, "v6 Timeouts and Status Code Sets (unit)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor R(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(RateSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor AR(string caseId, string displayName, Func<Task> body)
        {
            return PolicyTestKit.AsyncCase(RateSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor T(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(RetrySuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor AT(string caseId, string displayName, Func<Task> body)
        {
            return PolicyTestKit.AsyncCase(RetrySuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor S(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(TimeoutSuiteId, caseId, displayName, body);
        }

        private static void AddClampRows(List<TestCaseDescriptor> cases, string suiteId, string property, int[] inputs, int[] expected, Func<int, int> apply)
        {
            for (int i = 0; i < inputs.Length; i++)
            {
                int input = inputs[i];
                int exp = expected[i];
                cases.Add(PolicyTestKit.Case(suiteId, "Clamp_" + property + "_" + i, property + " = " + input + " is stored as " + exp, () =>
                {
                    Check.Equal(exp, apply(input), property);
                }));
            }
        }

        private static RateLimitPolicy Policy(int permit, int window, int burst = 0)
        {
            return new RateLimitPolicy { Enabled = true, PermitLimit = permit, WindowSeconds = window, Burst = burst };
        }

        private static int Drain(RateLimiter rl, string scope, string key, RateLimitPolicy p, int attempts)
        {
            int allowed = 0;
            for (int i = 0; i < attempts; i++) if (rl.TryAcquire(scope, key, p).Allowed) allowed++;
            return allowed;
        }

        #endregion
    }
}
