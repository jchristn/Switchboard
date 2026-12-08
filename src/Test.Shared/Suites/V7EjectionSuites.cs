namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Services;
    using Switchboard.Core.Tcp;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 item K1 (D25): early return from passive ejection once the active health check passes the healthy threshold,
    /// and ejection backoff for an origin ejected again soon after returning. The unit suite drives
    /// <see cref="PassiveEjection"/> with a fixed clock (early return, no early return without passing active checks,
    /// slow start after an early return, backoff doubling, its cap, the window reset, HealthFrom followers), the
    /// settings, persistence and migration, and the backoff counter. The integration suite ejects a real origin and
    /// watches its health check bring it back early, then ejects it again and checks the doubled ejection.
    /// </summary>
    public static class V7EjectionSuites
    {
        #region Private-Members

        private const string UnitSuiteId = "V7Unit_Ejection";
        private const string IntegrationSuiteId = "V7Int_Ejection";

        private static readonly DateTime T0 = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get { return new List<TestSuiteDescriptor> { UnitSuite() }; }
        }

        /// <summary>
        /// Integration suites (bind loopback ports).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get { return new List<TestSuiteDescriptor> { IntegrationSuite() }; }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Sync("SettingsDefaultsAndClamping", "MaxEjectionDurationMs defaults to 300000 and EjectionBackoffWindowMs to 60000; both clamp", () =>
                {
                    OriginServer o = new OriginServer();
                    Check.Equal(300000, o.MaxEjectionDurationMs, "cap default");
                    Check.Equal(60000, o.EjectionBackoffWindowMs, "window default");
                    o.MaxEjectionDurationMs = 1;
                    Check.Equal(1000, o.MaxEjectionDurationMs, "cap minimum");
                    o.MaxEjectionDurationMs = Int32.MaxValue;
                    Check.Equal(3600000, o.MaxEjectionDurationMs, "cap maximum");
                    o.EjectionBackoffWindowMs = -5;
                    Check.Equal(0, o.EjectionBackoffWindowMs, "window minimum");
                    o.EjectionBackoffWindowMs = Int32.MaxValue;
                    Check.Equal(3600000, o.EjectionBackoffWindowMs, "window maximum");

                    OriginServerConfig c = new OriginServerConfig("c");
                    Check.Equal(300000, c.MaxEjectionDurationMs, "config cap default");
                    Check.Equal(60000, c.EjectionBackoffWindowMs, "config window default");
                }),

                Sync("EarlyReturnAfterThreshold", "An ejected origin returns once HealthyThreshold active checks begun after the ejection pass in a row", () =>
                {
                    OriginServer a = Healthy("a");
                    a.HealthyThreshold = 3;
                    Eject(a, T0);
                    Check.False(Available(a, T0.AddSeconds(1)), "ejected");

                    Check.False(Probe(a, true, T0.AddSeconds(1)), "first pass");
                    Check.False(Probe(a, true, T0.AddSeconds(2)), "second pass");
                    Check.False(Available(a, T0.AddSeconds(2)), "still ejected below the threshold");
                    Check.True(Probe(a, true, T0.AddSeconds(3)), "third pass returns the origin");
                    Check.True(Available(a, T0.AddSeconds(3)), "back in rotation well before the 30 s window");
                    lock (a.Lock)
                    {
                        Check.True(a.EjectedUntilUtc == null, "ejection cleared");
                        Check.Equal(T0.AddSeconds(3), a.EjectionReturnedUtc!.Value, "return time kept for slow start");
                        Check.Equal(T0.AddSeconds(3), a.EjectionEndedUtc!.Value, "ejection end time");
                    }
                    Check.False(Probe(a, true, T0.AddSeconds(4)), "a check with no ejection returns nothing");
                }),

                Sync("FailedOrStaleChecksDoNotCount", "A failing check restarts the count, and a check begun before the ejection does not count", () =>
                {
                    OriginServer a = Healthy("a");
                    a.HealthyThreshold = 2;
                    Eject(a, T0);
                    Check.False(PassiveEjection.RecordHealthCheck(a, true, T0.AddMilliseconds(-200), T0.AddMilliseconds(100)), "probe begun before the ejection");
                    Check.False(Probe(a, true, T0.AddSeconds(1)), "first pass");
                    Check.False(Probe(a, false, T0.AddSeconds(2)), "a failure");
                    Check.False(Probe(a, true, T0.AddSeconds(3)), "count restarted");
                    Check.False(Available(a, T0.AddSeconds(3)), "still ejected");
                    Check.True(Probe(a, true, T0.AddSeconds(4)), "two passes in a row return it");
                }),

                Sync("NoEarlyReturnWithoutActiveCheck", "Without active health check results an ejected origin stays out for the whole ejection window", () =>
                {
                    OriginServer a = Healthy("a");
                    a.HealthyThreshold = 1;
                    Eject(a, T0);
                    Check.False(Available(a, T0.AddSeconds(29)), "still ejected after 29 s");
                    lock (a.Lock) Check.True(a.EjectionReturnedUtc == null, "no early return recorded");
                    Check.True(Available(a, T0.AddSeconds(30)), "back when the window ends");
                }),

                Sync("FollowersReturnWithSource", "An early return of a HealthFrom source returns its followers; passive failures on a follower eject the source", () =>
                {
                    OriginServer src = Healthy("src");
                    OriginServer f = Origin("f");
                    f.HealthFrom = "src";
                    OriginStateResolver.Resolve(new List<OriginServer> { src, f });
                    src.MaxFailures = 2;
                    src.HealthyThreshold = 2;

                    for (int i = 0; i < 2; i++)
                        lock (f.StateOwner.Lock) PassiveEjection.RecordOutcome(f.StateOwner, true, T0, out int _, out bool _);
                    Check.False(Available(f, T0.AddSeconds(1)), "follower out with the source");
                    Check.False(Available(src, T0.AddSeconds(1)), "source ejected");
                    Check.False(Probe(src, true, T0.AddSeconds(1)), "first pass");
                    Check.True(Probe(src, true, T0.AddSeconds(2)), "second pass");
                    Check.True(Available(f, T0.AddSeconds(2)) && Available(src, T0.AddSeconds(2)), "both back");
                }),

                Sync("SlowStartAfterEarlyReturn", "With SlowStartMs set, an origin that returns early ramps up instead of taking its full share", () =>
                {
                    OriginServer a = Healthy("a");
                    OriginServer b = Healthy("b");
                    a.SlowStartMs = 20000;
                    a.HealthyThreshold = 1;
                    lock (a.Lock) a.LastHealthyUtc = T0.AddHours(-1);
                    List<OriginServer> origins = new List<OriginServer> { a, b };
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "ep", LoadBalancing = LoadBalancingMode.Weighted, OriginServers = new List<string> { "a", "b" } };

                    Eject(a, T0);
                    Check.True(Probe(a, true, T0.AddSeconds(1)), "early return");
                    int justBack = Count(ep, origins, "a", T0.AddSeconds(1));
                    int later = Count(ep, origins, "a", T0.AddSeconds(30));
                    Check.True(justBack < 250, "ramping right after the return (a got " + justBack + " of 2000)");
                    Check.True(later > 800, "full share once slow start ends (a got " + later + " of 2000)");
                }),

                Sync("BackoffDoublesUpToCap", "Each ejection within the window of the last return doubles the ejection time, up to MaxEjectionDurationMs", () =>
                {
                    OriginServer a = Healthy("a");
                    a.EjectionDurationMs = 1000;
                    a.MaxEjectionDurationMs = 6000;
                    a.EjectionBackoffWindowMs = 10000;
                    int[] expected = new[] { 1000, 2000, 4000, 6000, 6000 };
                    DateTime now = T0;
                    for (int i = 0; i < expected.Length; i++)
                    {
                        Check.True(Fail(a, now, out int ms, out bool backedOff), "ejected " + i);
                        Check.Equal(expected[i], ms, "ejection " + i + " duration");
                        Check.Equal(i > 0, backedOff, "ejection " + i + " backed off");
                        lock (a.Lock) Check.Equal(now.AddMilliseconds(expected[i]), a.EjectedUntilUtc!.Value, "ejection " + i + " deadline");
                        now = now.AddMilliseconds(expected[i] + 5000);
                    }

                    Check.Equal(6000, PassiveEjection.Duration(1000, 6000, 30), "large level stays at the cap");
                    Check.Equal(5000, PassiveEjection.Duration(5000, 1000, 3), "cap below the base: the base");
                    Check.Equal(3600000, PassiveEjection.Duration(3600000, 3600000, PassiveEjection.MaxBackoffLevel), "no overflow at the limits");
                }),

                Sync("BackoffAfterEarlyReturn", "An origin ejected again soon after an early return is ejected for twice as long", () =>
                {
                    OriginServer a = Healthy("a");
                    a.HealthyThreshold = 1;
                    Eject(a, T0);
                    Check.True(Probe(a, true, T0.AddSeconds(2)), "early return");
                    Check.True(Fail(a, T0.AddSeconds(5), out int ms, out bool backedOff), "ejected again");
                    Check.True(backedOff, "backed off");
                    Check.Equal(60000, ms, "doubled");
                }),

                Sync("BackoffWindowReset", "An ejection after the window uses EjectionDurationMs again; a window of 0 disables backoff", () =>
                {
                    OriginServer a = Healthy("a");
                    a.EjectionDurationMs = 1000;
                    a.EjectionBackoffWindowMs = 10000;
                    Fail(a, T0, out int _, out bool _);
                    Fail(a, T0.AddSeconds(5), out int second, out bool _);
                    Check.Equal(2000, second, "doubled inside the window");
                    // The second ejection ended at T0 + 7 s; 10.001 s later is outside the window.
                    Check.True(Fail(a, T0.AddSeconds(7).AddMilliseconds(10001), out int third, out bool thirdBackedOff), "ejected after the window");
                    Check.Equal(1000, third, "back to the base");
                    Check.False(thirdBackedOff, "no backoff");
                    lock (a.Lock) Check.Equal(0, a.EjectionBackoffLevel, "level reset");

                    OriginServer b = Healthy("b");
                    b.EjectionDurationMs = 1000;
                    b.EjectionBackoffWindowMs = 0;
                    Fail(b, T0, out int _, out bool _);
                    Check.True(Fail(b, T0.AddSeconds(2), out int again, out bool againBackedOff), "ejected again");
                    Check.Equal(1000, again, "window 0: no backoff");
                    Check.False(againBackedOff, "not backed off");
                }),

                Sync("RetripWhileEjectedKeepsLevel", "Failures of requests in flight while ejected renew the ejection without doubling it", () =>
                {
                    OriginServer a = Healthy("a");
                    a.EjectionDurationMs = 1000;
                    Fail(a, T0, out int _, out bool _);
                    Check.True(Fail(a, T0.AddMilliseconds(500), out int ms, out bool backedOff), "renewed");
                    Check.Equal(1000, ms, "same duration");
                    Check.False(backedOff, "no backoff");
                }),

                Sync("SuccessResetsCounter", "A success clears the failure count and the ejection", () =>
                {
                    OriginServer a = Healthy("a");
                    a.MaxFailures = 2;
                    lock (a.Lock)
                    {
                        Check.False(PassiveEjection.RecordOutcome(a, true, T0, out int _, out bool _), "one failure");
                        PassiveEjection.RecordOutcome(a, false, T0, out int _, out bool _);
                        Check.False(PassiveEjection.RecordOutcome(a, true, T0, out int _, out bool _), "count restarted");
                        Check.True(PassiveEjection.RecordOutcome(a, true, T0, out int _, out bool _), "two in a row eject");
                        PassiveEjection.RecordOutcome(a, false, T0.AddSeconds(1), out int _, out bool _);
                        Check.True(a.EjectedUntilUtc == null, "a success clears the ejection");
                    }
                    a.MaxFailures = 0;
                    lock (a.Lock)
                        for (int i = 0; i < 10; i++)
                            Check.False(PassiveEjection.RecordOutcome(a, true, T0, out int _, out bool _), "MaxFailures 0 never ejects");
                }),

                Sync("BackoffCounted", "A backed-off TCP connect ejection is counted in switchboard_origin_ejection_backoffs_total", () =>
                {
                    OriginServer a = Healthy("k1-backoff-counted");
                    a.MaxFailures = 1;
                    a.EjectionDurationMs = 1000;
                    lock (a.Lock) a.EjectionEndedUtc = DateTime.UtcNow.AddSeconds(-1);
                    long counted = CounterSum("switchboard_origin_ejection_backoffs_total", a.Identifier, () =>
                    {
                        Check.True(TcpOriginSelector.RecordConnectResult(a, false, null), "ejected");
                    });
                    Check.Equal(1L, counted, "one backoff counted");
                    lock (a.Lock) Check.Equal(2000, (int)(a.EjectedUntilUtc!.Value - a.EjectedAtUtc!.Value).TotalMilliseconds, "doubled");
                }),

                Db("PersistRoundTrip", "MaxEjectionDurationMs and EjectionBackoffWindowMs round-trip through the database", async db =>
                {
                    OriginServerConfig c = new OriginServerConfig("p1") { Hostname = "h", Port = 1 };
                    await db.Client.OriginServers.CreateAsync(c);
                    OriginServerConfig read = (await db.Client.OriginServers.GetByIdentifierAsync("p1"))!;
                    Check.Equal(300000, read.MaxEjectionDurationMs, "cap default");
                    Check.Equal(60000, read.EjectionBackoffWindowMs, "window default");
                    read.MaxEjectionDurationMs = 120000;
                    read.EjectionBackoffWindowMs = 0;
                    await db.Client.OriginServers.UpdateAsync(read);
                    OriginServerConfig again = (await db.Client.OriginServers.GetByIdentifierAsync("p1"))!;
                    Check.Equal(120000, again.MaxEjectionDurationMs, "cap stored");
                    Check.Equal(0, again.EjectionBackoffWindowMs, "window stored");
                }),

                Db("MigrationAddsColumns", "A database without the backoff columns gains them once; old rows read the defaults", async db =>
                {
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("old") { Hostname = "h", Port = 3 });
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    await db.ExecuteRawAsync("ALTER TABLE origin_servers DROP COLUMN max_ejection_duration_ms").ConfigureAwait(false);
                    await db.ExecuteRawAsync("ALTER TABLE origin_servers DROP COLUMN ejection_backoff_window_ms").ConfigureAwait(false);

                    IDatabaseDriver driver = db.Lease.CreateDriver();
                    try
                    {
                        await driver.OpenAsync();
                        await driver.InitializeSchemaAsync();
                        await driver.InitializeSchemaAsync();
                        using (Switchboard.Core.Client.SwitchboardClient client = new Switchboard.Core.Client.SwitchboardClient(driver))
                        {
                            OriginServerConfig old = (await client.OriginServers.GetByIdentifierAsync("old"))!;
                            Check.Equal(300000, old.MaxEjectionDurationMs, "old row cap");
                            Check.Equal(60000, old.EjectionBackoffWindowMs, "old row window");
                        }
                    }
                    finally
                    {
                        await driver.CloseAsync();
                        driver.Dispose();
                        TestDatabaseLease.ClearPools();
                    }
                    Check.Equal(2L, await db.CountColumnsAsync("origin_servers", "max_ejection_duration_ms", "ejection_backoff_window_ms"), "columns added once");
                })
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v7 unit: passive ejection early return and backoff", cases: cases);
        }

        /// <summary>
        /// Build the integration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Int("EarlyReturnThenBackoff", "A passively ejected origin whose health check passes returns within a few intervals; ejected again, it is out twice as long", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, configure: settings =>
                    {
                        ApiEndpoint ep = settings.Endpoints[0];
                        ep.LoadBalancing = LoadBalancingMode.RoundRobin;
                        ep.MaxRetries = 0;
                        settings.Origins[0].MaxFailures = 3;
                        settings.Origins[0].EjectionDurationMs = 60000;
                        settings.Origins[0].MaxEjectionDurationMs = 600000;
                    });
                    long earlyReturns = 0;
                    long backoffs = 0;
                    using (MeterListener listener = CounterListener(
                        new[] { "switchboard_origin_ejection_early_returns_total", "switchboard_origin_ejection_backoffs_total" },
                        "Server 1",
                        (name, value) =>
                        {
                            if (name == "switchboard_origin_ejection_early_returns_total") Interlocked.Add(ref earlyReturns, value);
                            else Interlocked.Add(ref backoffs, value);
                        }))
                    {
                        try
                        {
                            await h.StartAsync(ct).ConfigureAwait(false);
                            OriginServer s1 = h.Settings.Origins[0];

                            h.Origins[0].ForcedStatusCode = 500;
                            await EjectAsync(h, s1).ConfigureAwait(false);
                            DateTime ejectedAt;
                            lock (s1.Lock) ejectedAt = s1.EjectedAtUtc!.Value;

                            // The health check (GET /) keeps passing; two checks (1 s apart) bring the origin back.
                            h.Origins[0].ForcedStatusCode = 0;
                            await WaitFor(() => { lock (s1.Lock) return s1.EjectedUntilUtc == null; }, "early return").ConfigureAwait(false);
                            DateTime returnedAt;
                            lock (s1.Lock) returnedAt = s1.EjectionReturnedUtc!.Value;
                            Check.True((returnedAt - ejectedAt).TotalSeconds < 15, "returned in " + (returnedAt - ejectedAt).TotalSeconds.ToString("F1") + " s, not 60 s");
                            await WaitFor(() => Interlocked.Read(ref earlyReturns) >= 1, "early return counted").ConfigureAwait(false);
                            Check.Equal(1L, Interlocked.Read(ref earlyReturns), "early return counted once");

                            h.Origins[0].ResetCounters();
                            for (int i = 0; i < 6; i++)
                                Check.Equal(200, await GetAsync(h).ConfigureAwait(false), "request " + i);
                            Check.True(h.Origins[0].RequestCount > 0, "the returned origin takes traffic");

                            // Ejected again within the backoff window: twice the ejection time.
                            h.Origins[0].ForcedStatusCode = 500;
                            await EjectAsync(h, s1).ConfigureAwait(false);
                            lock (s1.Lock)
                            {
                                Check.Equal(120000, (int)Math.Round((s1.EjectedUntilUtc!.Value - s1.EjectedAtUtc!.Value).TotalMilliseconds), "doubled ejection");
                                Check.Equal(1, s1.EjectionBackoffLevel, "one doubling");
                            }
                            // The counter is recorded just after the ejection is applied.
                            await WaitFor(() => Interlocked.Read(ref backoffs) >= 1, "backoff counted").ConfigureAwait(false);
                            Check.Equal(1L, Interlocked.Read(ref backoffs), "backoff counted once");
                        }
                        finally
                        {
                            h.Dispose();
                        }
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: IntegrationSuiteId, displayName: "v7 integration: passive ejection early return and backoff", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static OriginServer Origin(string id)
        {
            return new OriginServer { Identifier = id, Name = id, Hostname = "127.0.0.1", Port = 9 };
        }

        private static OriginServer Healthy(string id)
        {
            OriginServer o = Origin(id);
            o.Healthy = true;
            return o;
        }

        // Eject the origin at the given time with its MaxFailures consecutive failures.
        private static void Eject(OriginServer origin, DateTime nowUtc)
        {
            bool ejected = false;
            lock (origin.Lock)
            {
                for (int i = 0; i < origin.MaxFailures; i++)
                    ejected = PassiveEjection.RecordOutcome(origin, true, nowUtc, out int _, out bool _);
            }
            Check.True(ejected, "ejected");
        }

        private static bool Fail(OriginServer origin, DateTime nowUtc, out int durationMs, out bool backedOff)
        {
            bool ejected = false;
            durationMs = 0;
            backedOff = false;
            lock (origin.Lock)
            {
                for (int i = 0; i < origin.MaxFailures; i++)
                    ejected = PassiveEjection.RecordOutcome(origin, true, nowUtc, out durationMs, out backedOff);
            }
            return ejected;
        }

        // A check that began 100 ms before it completed.
        private static bool Probe(OriginServer origin, bool success, DateTime nowUtc)
        {
            lock (origin.Lock) return PassiveEjection.RecordHealthCheck(origin, success, nowUtc.AddMilliseconds(-100), nowUtc);
        }

        private static bool Available(OriginServer origin, DateTime nowUtc)
        {
            ApiEndpoint ep = new ApiEndpoint { Identifier = "ep", LoadBalancing = LoadBalancingMode.RoundRobin, OriginServers = new List<string> { origin.Identifier } };
            List<OriginServer> origins = new List<OriginServer> { origin };
            if (!ReferenceEquals(origin.StateOwner, origin)) origins.Add(origin.StateOwner);
            return OriginSelector.Select(ep, origins, null, null, null, new Random(1), nowUtc) != null;
        }

        private static int Count(ApiEndpoint ep, List<OriginServer> origins, string id, DateTime nowUtc)
        {
            Random rng = new Random(7);
            int count = 0;
            for (int i = 0; i < 2000; i++)
            {
                OriginServer? sel = OriginSelector.Select(ep, origins, null, null, null, rng, nowUtc);
                if (sel != null && sel.Identifier == id) count++;
            }
            return count;
        }

        private static long CounterSum(string name, string origin, Action action)
        {
            long total = 0;
            using (MeterListener listener = CounterListener(new[] { name }, origin, (n, value) => Interlocked.Add(ref total, value)))
            {
                action();
            }
            return Interlocked.Read(ref total);
        }

        private static MeterListener CounterListener(string[] names, string origin, Action<string, long> onMeasurement)
        {
            MeterListener listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && names.Contains(instrument.Name)) l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
            {
                foreach (KeyValuePair<string, object?> tag in tags)
                    if (tag.Key == "origin" && (tag.Value?.ToString() ?? "") == origin) onMeasurement(instrument.Name, measurement);
            });
            listener.Start();
            return listener;
        }

        private static async Task EjectAsync(ProxyHarness h, OriginServer origin)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (true)
            {
                lock (origin.Lock)
                {
                    if (origin.EjectedUntilUtc.HasValue && origin.EjectedUntilUtc.Value > DateTime.UtcNow) return;
                }
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for the ejection");
                await GetAsync(h).ConfigureAwait(false);
            }
        }

        private static async Task<int> GetAsync(ProxyHarness h)
        {
            using (HttpResponseMessage resp = await _Http.GetAsync(h.UrlForPath("/unauthenticated")).ConfigureAwait(false))
            {
                return (int)resp.StatusCode;
            }
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        private static TestCaseDescriptor Sync(string caseId, string displayName, Action body)
        {
            return new TestCaseDescriptor(
                suiteId: UnitSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: ct =>
                {
                    body();
                    return Task.CompletedTask;
                });
        }

        private static TestCaseDescriptor Db(string caseId, string displayName, Func<TempDatabase, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: UnitSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await body(db).ConfigureAwait(false);
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                });
        }

        private static TestCaseDescriptor Int(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: IntegrationSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: body);
        }

        #endregion
    }
}
