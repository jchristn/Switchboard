#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.1: a drain that starts while a request is between choosing its origin and being counted on it. Before, the drain
    /// could report no requests in flight and the origin still got that request.
    /// </summary>
    public static class V741DrainSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V741Unit_Drain";
        private const string IntSuiteId = "V741Int_Drain";

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(UnitSuiteId, "v7.4.1 drains and requests being assigned (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(UnitSuiteId, "MayStart", "A chosen origin that started draining takes no request, except a learned or cookie pin before the drain deadline", () =>
                {
                    DateTime now = DateTime.UtcNow;
                    OriginServer origin = new OriginServer { Identifier = "a", Hostname = "127.0.0.1", Port = 1 };
                    foreach (SelectionReasonEnum reason in Enum.GetValues<SelectionReasonEnum>())
                        Check.True(OriginSelector.MayStart(origin, reason, 0, now), "not draining: " + reason);

                    origin.ApplyDrain(true, now);
                    foreach (SelectionReasonEnum reason in Enum.GetValues<SelectionReasonEnum>())
                    {
                        bool pin = reason == SelectionReasonEnum.Learned || reason == SelectionReasonEnum.Cookie;
                        Check.Equal(pin, OriginSelector.MayStart(origin, reason, 5000, now.AddMilliseconds(4999)), "before the deadline: " + reason);
                        Check.False(OriginSelector.MayStart(origin, reason, 5000, now.AddMilliseconds(5000)), "at the deadline: " + reason);
                        Check.False(OriginSelector.MayStart(origin, reason, 0, now), "no drain timeout: " + reason);
                    }

                    origin.ApplyDrain(false, null);
                    origin.ApplyDrain(true, now, new OriginDrainOptions { DeadlineMs = 1000 });
                    Check.True(OriginSelector.MayStart(origin, SelectionReasonEnum.Learned, 60000, now.AddMilliseconds(999)), "the drain's own deadline, before");
                    Check.False(OriginSelector.MayStart(origin, SelectionReasonEnum.Learned, 60000, now.AddMilliseconds(1000)), "the drain's own deadline, at");
                }),
                PolicyTestKit.Case(UnitSuiteId, "InFlightNeverMissed", "InFlightRequests never reads 0 while a request moves from pending to active", () =>
                {
                    OriginServer origin = new OriginServer { Identifier = "a", Hostname = "127.0.0.1", Port = 1 };
                    const int Rounds = 20000;
                    int started = 0;
                    int moved = 0;
                    Thread mover = new Thread(() =>
                    {
                        for (int round = 1; round <= Rounds; round++)
                        {
                            SpinWait wait = default;
                            while (Volatile.Read(ref started) < round) wait.SpinOnce();
                            Interlocked.Increment(ref origin.ActiveRequests);
                            Interlocked.Decrement(ref origin.PendingRequests);
                            Volatile.Write(ref moved, round);
                        }
                    });
                    mover.Start();
                    int missed = 0;
                    for (int round = 1; round <= Rounds; round++)
                    {
                        Interlocked.Increment(ref origin.PendingRequests);
                        Volatile.Write(ref started, round);
                        SpinWait wait = default;
                        while (Volatile.Read(ref moved) < round)
                        {
                            if (origin.InFlightRequests < 1) missed++;
                            wait.SpinOnce();
                        }
                        Interlocked.Decrement(ref origin.ActiveRequests);
                    }
                    mover.Join();
                    Check.Equal(0, missed, "reads that missed the request");
                    Check.Equal(0L, origin.InFlightRequests, "every count given back");
                })
            });
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            return new TestSuiteDescriptor(IntSuiteId, "v7.4.1 drains and requests being assigned (" + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(IntSuiteId, "DrainDuringSelection", "An origin drained after a request chose it, but before the request started, does not get the request", executeAsync: DrainDuringSelectionAsync)
            });
        }

        // The learned entry names o1, which is draining, so the gateway falls back to o2 (priority 1) and deletes the entry.
        // The store drains o2 inside that delete: after the selection and before the request is counted on o2.
        private static async Task DrainDuringSelectionAsync(CancellationToken ct)
        {
            DictionarySharedStateStore store = new DictionarySharedStateStore();
            SwitchboardHostOptions options = new SwitchboardHostOptions { LearnedAffinityStore = store, SharedStateStoreTimeoutMs = 20000 };
            using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(3), hostOptions: options, configure: settings =>
            {
                ApiEndpoint ep = settings.Endpoints[0];
                ep.Affinity.LearnFromResponseHeader = "X-Session";
                ep.Affinity.DrainTimeoutMs = 0;
                ep.OriginBindings = new List<OriginBinding>
                {
                    new OriginBinding("o1") { Priority = 0 },
                    new OriginBinding("o2") { Priority = 1 },
                    new OriginBinding("o3") { Priority = 2 }
                };
            }))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;
                Check.True(await d.LearnedAffinity.RecordAsync("test-endpoint", "s-1", "o1", null, ct).ConfigureAwait(false), "recorded");
                await d.Origins.DrainAsync("o1", ct).ConfigureAwait(false);

                OriginDrainStatus? status = null;
                store.BeforeDelete = async () =>
                {
                    store.BeforeDelete = null;
                    status = await d.Origins.DrainAsync("o2", CancellationToken.None).ConfigureAwait(false);
                };
                V6Response r = await V6IntKit.GetAsync(h, "/api/users", "X-Session", "s-1").ConfigureAwait(false);
                V6IntKit.Status(200, r, "answered");
                Check.True(status != null && status.Idle && status.InFlightRequests == 0, "o2 was drained during the request and reported idle");
                Check.Equal(0, h.Origins[1].RequestCount, "o2 got nothing after it reported idle");
                Check.Equal(1, h.Origins[2].RequestCount, "o3 answered");
                Check.Equal(0L, h.Settings.Origins.Sum(o => o.InFlightRequests), "every count given back");
            }
        }

        #endregion
    }
}
