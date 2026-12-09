#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    using SyslogLogging;
    using Switchboard.Core;
    using Switchboard.Core.SharedState;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.2.0 SB-3: learned affinity in process (<see cref="SwitchboardDaemon.LearnedAffinity"/>,
    /// <see cref="SwitchboardLearnedAffinity"/>). One gateway in front of three origins: endpoint <c>ep1</c> on o1 and o2
    /// learns from <c>Session-Id</c> with round robin, endpoint <c>plain</c> on o3 does not learn. The replica case runs
    /// two gateways on one <see cref="DictionarySharedStateStore"/> (SB-1).
    /// </summary>
    public static class V72LearnedAffinityApiSuites
    {
        #region Public-Members

        /// <summary>
        /// Suites that bind loopback ports.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get
            {
                return new List<TestSuiteDescriptor> { LearnedAffinityApi() };
            }
        }

        #endregion

        #region Private-Members

        private const string SessionHeader = "Session-Id";
        private const string Endpoint = "ep1";
        private const string Path = "/api/users";

        #endregion

        #region Suites

        private static TestSuiteDescriptor LearnedAffinityApi()
        {
            const string s = "V72Int_LearnedAffinityApi";
            return new TestSuiteDescriptor(
                suiteId: s,
                displayName: "V7.2 Integration: learned affinity in process (SB-3)",
                cases: new List<TestCaseDescriptor>
                {
                    GatewayCase(s, "RecordThenRoutes", "a recorded value routes requests carrying it to the recorded origin, and is counted by this instance", false, async (h, store) =>
                    {
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        Check.True(await api.RecordAsync(Endpoint, "host-session-1", "o2"), "recorded");
                        Check.Equal("o2", await api.LookupAsync(Endpoint, "host-session-1"), "looked up");
                        for (int i = 0; i < 6; i++)
                            V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, Path, SessionHeader, "host-session-1"), "request " + i);
                        Check.True(api.CountSessionsByOrigin().TryGetValue("o2", out long count) && count == 1, "one session counted on o2");
                        Check.False(api.CountSessionsByOrigin().ContainsKey("o1"), "none on o1");
                    }),
                    GatewayCase(s, "RecordOverwritesAndTrims", "a second record moves the value; surrounding white space is ignored", false, async (h, store) =>
                    {
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        Check.True(await api.RecordAsync(Endpoint, "host-session-2", "o1"), "recorded on o1");
                        Check.True(await api.RecordAsync(Endpoint, "  host-session-2 ", "o2"), "moved to o2");
                        Check.Equal("o2", await api.LookupAsync(Endpoint, "host-session-2"), "moved");
                        for (int i = 0; i < 4; i++)
                            V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, Path, SessionHeader, "host-session-2"), "request " + i);
                    }),
                    GatewayCase(s, "AddressedByGuid", "the endpoint and the origin may be given by GUID", false, async (h, store) =>
                    {
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        string endpointGuid = DeterministicGuid.FromString(Endpoint).ToString();
                        string originGuid = DeterministicGuid.FromString("o1").ToString();
                        Check.True(await api.RecordAsync(endpointGuid, "host-session-3", originGuid), "recorded by GUID");
                        Check.Equal("o1", await api.LookupAsync(Endpoint, "host-session-3"), "recorded under the origin identifier");
                        Check.Equal("o1", await api.LookupAsync(endpointGuid, "host-session-3"), "looked up by GUID");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, Path, SessionHeader, "host-session-3"), "routed");
                        Check.True(await api.ForgetAsync(endpointGuid, "host-session-3"), "forgotten by GUID");
                    }),
                    GatewayCase(s, "ForgetThenBalances", "after forget the value is balanced again, and is no longer counted", false, async (h, store) =>
                    {
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        Check.True(await api.RecordAsync(Endpoint, "host-session-4", "o1"), "recorded");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, Path, SessionHeader, "host-session-4"), "routed before");
                        Check.True(await api.ForgetAsync(Endpoint, "host-session-4"), "forgotten");
                        Check.True(await api.LookupAsync(Endpoint, "host-session-4") == null, "nothing recorded");
                        Check.False(api.CountSessionsByOrigin().ContainsKey("o1"), "no longer counted");
                        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < 4; i++)
                        {
                            V6Response resp = await V6IntKit.GetAsync(h, Path, SessionHeader, "host-session-4");
                            V6IntKit.Status(200, resp, "request " + i);
                            seen.Add(resp.OriginId ?? "");
                        }
                        Check.Equal(2, seen.Count, "both origins reached");
                        Check.False(await api.ForgetAsync(Endpoint, "host-session-4"), "a second forget finds nothing");
                    }),
                    GatewayCase(s, "ForgetLearnedEntry", "an entry the gateway learned from a response header is found and forgotten in process", false, async (h, store) =>
                    {
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        OriginHost o1 = h.Origins.First(o => o.ServerName == "o1");
                        o1.ExtraResponseHeaders[SessionHeader] = "issued-by-o1";
                        try
                        {
                            for (int i = 0; i < 2; i++) V6IntKit.Status(200, await V6IntKit.GetAsync(h, Path), "open " + i);
                        }
                        finally
                        {
                            o1.ExtraResponseHeaders.TryRemove(SessionHeader, out _);
                        }
                        Check.Equal("o1", await api.LookupAsync(Endpoint, "issued-by-o1"), "the learned entry is visible");
                        Check.True(await api.ForgetAsync(Endpoint, "issued-by-o1"), "forgotten");
                        Check.True(await api.LookupAsync(Endpoint, "issued-by-o1") == null, "gone");
                    }),
                    GatewayCase(s, "DrainingOriginRefused", "recording to a draining origin returns false and records nothing", false, async (h, store) =>
                    {
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        await h.Daemon.Origins.DrainAsync("o2");
                        Check.False(await api.RecordAsync(Endpoint, "host-session-5", "o2"), "refused");
                        Check.True(await api.LookupAsync(Endpoint, "host-session-5") == null, "nothing recorded");
                        await h.Daemon.Origins.UndrainAsync("o2");
                        Check.True(await api.RecordAsync(Endpoint, "host-session-5", "o2"), "accepted once undrained");
                    }),
                    GatewayCase(s, "InvalidArgumentsThrow", "unknown endpoint and foreign origin throw KeyNotFoundException; a non-learning endpoint, blanks, and a time-to-live out of range throw", false, async (h, store) =>
                    {
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        await Check.ThrowsAsync<KeyNotFoundException>(() => api.RecordAsync("nope", "v", "o1"), "record: unknown endpoint");
                        await Check.ThrowsAsync<KeyNotFoundException>(() => api.LookupAsync("nope", "v"), "lookup: unknown endpoint");
                        await Check.ThrowsAsync<KeyNotFoundException>(() => api.ForgetAsync(Guid.NewGuid().ToString(), "v"), "forget: unknown endpoint GUID");
                        await Check.ThrowsAsync<KeyNotFoundException>(() => api.RecordAsync(Endpoint, "v", "o3"), "record: origin of another endpoint");
                        await Check.ThrowsAsync<KeyNotFoundException>(() => api.RecordAsync(Endpoint, "v", "nowhere"), "record: no such origin");
                        await Check.ThrowsAsync<InvalidOperationException>(() => api.RecordAsync("plain", "v", "o3"), "record: endpoint does not learn");
                        await Check.ThrowsAsync<ArgumentException>(() => api.RecordAsync(Endpoint, " ", "o1"), "record: blank value");
                        await Check.ThrowsAsync<ArgumentException>(() => api.RecordAsync(Endpoint, "v", ""), "record: blank origin");
                        await Check.ThrowsAsync<ArgumentException>(() => api.LookupAsync("", "v"), "lookup: blank endpoint");
                        await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => api.RecordAsync(Endpoint, "v", "o1", TimeSpan.FromMilliseconds(500)), "record: ttl under 1 s");
                        await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => api.RecordAsync(Endpoint, "v", "o1", TimeSpan.FromDays(8)), "record: ttl over 7 days");
                        Check.True(await api.LookupAsync(Endpoint, "v") == null, "nothing recorded by the failed calls");
                    }),
                    GatewayCase(s, "TtlHonored", "an explicit time-to-live ends the entry", false, async (h, store) =>
                    {
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        Check.True(await api.RecordAsync(Endpoint, "short-lived", "o1", TimeSpan.FromSeconds(1)), "recorded for 1 s");
                        Check.Equal("o1", await api.LookupAsync(Endpoint, "short-lived"), "present");
                        await Task.Delay(2500);
                        Check.True(await api.LookupAsync(Endpoint, "short-lived") == null, "expired");
                        Check.False(api.CountSessionsByOrigin().ContainsKey("o1"), "not counted once expired");
                    }),
                    GatewayCase(s, "StoreFailureNeverThrows", "with the store failing, lookup is null and record and forget are false, without throwing", true, async (h, store) =>
                    {
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        Check.True(await api.RecordAsync(Endpoint, "host-session-6", "o1"), "recorded while the store works");
                        store!.Fail = true;
                        Check.True(await api.LookupAsync(Endpoint, "host-session-6") == null, "lookup null");
                        Check.False(await api.RecordAsync(Endpoint, "host-session-7", "o1"), "record false");
                        Check.False(await api.ForgetAsync(Endpoint, "host-session-6"), "forget false");
                        store.Fail = false;
                        Check.True(await api.LookupAsync(Endpoint, "host-session-7") == null, "the failed record wrote nothing");
                    }),
                    GatewayCase(s, "DigestedKeys", "the store holds the digest of the value under SharedStateKeys.Affinity, never the value", true, async (h, store) =>
                    {
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        Check.True(await api.RecordAsync(Endpoint, "raw-secret-value", "o2"), "recorded");
                        Check.Equal("o2", await store!.GetAsync(SharedStateKeys.Affinity(Endpoint, "raw-secret-value")), "keyed as the gateway keys it");
                        Check.Equal(1, store.CountKeys("aff|"), "one entry");
                        Check.Equal(0, store.CountKeys("aff|" + Endpoint + "|raw"), "the value is not in the key");
                    }),
                    new TestCaseDescriptor(suiteId: s, caseId: "BeforeStartThrows", displayName: "every member throws InvalidOperationException before StartAsync", executeAsync: async ct =>
                    {
                        bool checkedBefore = false;
                        using ProxyHarness h = Gateway(null, null, async d =>
                        {
                            SwitchboardLearnedAffinity api = d.LearnedAffinity;
                            Check.True(api != null, "exists before the start");
                            await Check.ThrowsAsync<InvalidOperationException>(() => api!.LookupAsync(Endpoint, "v"), "lookup");
                            await Check.ThrowsAsync<InvalidOperationException>(() => api!.RecordAsync(Endpoint, "v", "o1"), "record");
                            await Check.ThrowsAsync<InvalidOperationException>(() => api!.ForgetAsync(Endpoint, "v"), "forget");
                            Check.Throws<InvalidOperationException>(() => api!.CountSessionsByOrigin(), "count");
                            checkedBefore = true;
                        });
                        await h.StartAsync(ct);
                        Check.True(checkedBefore, "checked before the start");
                        Check.True(await h.Daemon!.LearnedAffinity.RecordAsync(Endpoint, "v", "o1"), "usable once started");
                    }),
                    new TestCaseDescriptor(suiteId: s, caseId: "ValuesNeverLogged", displayName: "no log line at debug level carries a raw value, through record, lookup, routing, forget, and store failure", executeAsync: async ct =>
                    {
                        ConcurrentQueue<string> lines = new ConcurrentQueue<string>();
                        DictionarySharedStateStore store = new DictionarySharedStateStore();
                        using ProxyHarness h = Gateway(store, null, d =>
                        {
                            LoggingModule logging = new LoggingModule();
                            logging.Settings.EnableConsole = false;
                            logging.Settings.MinimumSeverity = Severity.Debug;
                            logging.MessageLogged += entry =>
                            {
                                if (entry?.Message != null) lines.Enqueue(entry.Message);
                            };
                            d.Logging = logging;
                            return Task.CompletedTask;
                        });
                        await h.StartAsync(ct);
                        SwitchboardLearnedAffinity api = h.Daemon!.LearnedAffinity;
                        const string secret = "sb3-secret-session-value";
                        const string secret2 = "sb3-other-secret-value";
                        Check.True(await api.RecordAsync(Endpoint, secret, "o1"), "recorded");
                        Check.Equal("o1", await api.LookupAsync(Endpoint, secret), "looked up");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, Path, SessionHeader, secret), "routed");
                        await h.Daemon.Origins.DrainAsync("o2");
                        Check.False(await api.RecordAsync(Endpoint, secret2, "o2"), "draining refused");
                        await h.Daemon.Origins.UndrainAsync("o2");
                        Check.True(await api.ForgetAsync(Endpoint, secret), "forgotten");
                        store.Fail = true;
                        Check.False(await api.RecordAsync(Endpoint, secret2, "o1"), "record on a failing store");
                        Check.True(await api.LookupAsync(Endpoint, secret2) == null, "lookup on a failing store");
                        Check.False(await api.ForgetAsync(Endpoint, secret2), "forget on a failing store");
                        store.Fail = false;
                        await Task.Delay(200);
                        List<string> all = lines.ToList();
                        Check.True(all.Any(l => l.Contains("[SwitchboardLearnedAffinity]", StringComparison.Ordinal)), "the API's own lines were captured");
                        Check.True(all.Any(l => l.Contains("[LearnedAffinity]", StringComparison.Ordinal)), "the store failure warning was captured");
                        Check.False(all.Any(l => l.Contains(secret, StringComparison.Ordinal) || l.Contains(secret2, StringComparison.Ordinal)), "no line carries a raw value");
                    }),
                    new TestCaseDescriptor(suiteId: s, caseId: "SharedAcrossReplicas", displayName: "two gateways on one host store: a record on one routes on the other, and a forget on the other ends it for both", executeAsync: async ct =>
                    {
                        DictionarySharedStateStore store = new DictionarySharedStateStore();
                        using ProxyHarness h1 = Gateway(store, null, null);
                        await h1.StartAsync(ct);
                        int[] ports = h1.Settings.Origins.Select(o => o.Port).ToArray();
                        using ProxyHarness h2 = Gateway(store, ports, null);
                        await h2.StartAsync(ct);

                        Check.True(await h1.Daemon!.LearnedAffinity.RecordAsync(Endpoint, "replicated-session", "o2"), "recorded on replica 1");
                        Check.Equal("o2", await h2.Daemon!.LearnedAffinity.LookupAsync(Endpoint, "replicated-session"), "visible on replica 2");
                        for (int i = 0; i < 6; i++)
                            V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(i % 2 == 0 ? h2 : h1, Path, SessionHeader, "replicated-session"), "request " + i);
                        Check.True(h1.Daemon.LearnedAffinity.CountSessionsByOrigin().ContainsKey("o2"), "replica 1 counts the session it recorded");

                        Check.True(await h2.Daemon.LearnedAffinity.ForgetAsync(Endpoint, "replicated-session"), "forgotten on replica 2");
                        Check.True(await h1.Daemon.LearnedAffinity.LookupAsync(Endpoint, "replicated-session") == null, "gone on replica 1");
                        Check.Equal(0, store.CountKeys("aff|"), "gone from the store");
                        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < 4; i++) seen.Add((await V6IntKit.GetAsync(h1, Path, SessionHeader, "replicated-session")).OriginId ?? "");
                        Check.Equal(2, seen.Count, "replica 1 balances the value again");
                    })
                });
        }

        #endregion

        #region Helpers

        // With hostStore, the gateway runs on a DictionarySharedStateStore (new for each run) that the body receives.
        private static TestCaseDescriptor GatewayCase(string suiteId, string caseId, string name, bool hostStore, Func<ProxyHarness, DictionarySharedStateStore?, Task> body)
        {
            return new TestCaseDescriptor(suiteId: suiteId, caseId: caseId, displayName: name, executeAsync: async ct =>
            {
                DictionarySharedStateStore? store = hostStore ? new DictionarySharedStateStore() : null;
                using ProxyHarness h = Gateway(store, null, null);
                await h.StartAsync(ct).ConfigureAwait(false);
                await body(h, store).ConfigureAwait(false);
            });
        }

        // One gateway: ep1 (o1, o2, round robin, learns from Session-Id) and plain (o3, no learning). With a store, it is
        // the host's shared state store. With originPorts, the origins at those ports are used instead of the harness's
        // own (a second replica in front of the first one's origins). With beforeStart, the daemon is built without
        // AutoStart and the callback runs before StartAsync.
        private static ProxyHarness Gateway(DictionarySharedStateStore? store, int[]? originPorts, Func<SwitchboardDaemon, Task>? beforeStart)
        {
            SwitchboardHostOptions? options = null;
            if (store != null || beforeStart != null)
            {
                options = new SwitchboardHostOptions { SharedStateStore = store, SettingsFilePath = null };
                if (beforeStart != null) options.AutoStart = false;
            }
            return new ProxyHarness(V6IntKit.Names(3), hostOptions: options, beforeStart: beforeStart, configure: settings =>
            {
                ApiEndpoint ep = V6IntKit.Endpoint(Endpoint, "o1", Path);
                ep.OriginServers = new List<string> { "o1", "o2" };
                ep.Affinity.LearnFromResponseHeader = SessionHeader;
                ApiEndpoint plain = V6IntKit.Endpoint("plain", "o3", "/plain");
                settings.Endpoints.Clear();
                settings.Endpoints.Add(ep);
                settings.Endpoints.Add(plain);
                if (originPorts != null)
                    for (int i = 0; i < originPorts.Length; i++) settings.Origins[i].Port = originPorts[i];
            });
        }

        #endregion
    }
}
