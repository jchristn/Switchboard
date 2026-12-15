#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Services;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.1.0 E10: origin status and drain in process (<see cref="SwitchboardDaemon.Origins"/>), shared with the
    /// management API's drain routes.
    /// </summary>
    public static class V71OriginsSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string IntId = "V71Int_Origins";
        private const string Base = "/_sb/v1.0";
        private const string AdminToken = "sbadmin";

        // Load loops reuse pooled keep-alive connections, so a long run does not use up the client's local ports.
        private static readonly HttpClient _Load = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            MaxConnectionsPerServer = 16,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(5)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor IntegrationSuite()
        {
            return new TestSuiteDescriptor(IntId, "7.1 origin status and drain in process (" + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(IntId, "MethodAndApiAgree",
                    "A drain through the method and one through the API store and report the same state; the API body equals the method's result",
                    executeAsync: MethodAndApiAgreeAsync),
                new TestCaseDescriptor(IntId, "ListShowsHealthAndActivity",
                    "List reports every origin with health, drain state, and requests in flight",
                    executeAsync: ListShowsHealthAndActivityAsync),
                new TestCaseDescriptor(IntId, "ListFollowsDnsExpansion",
                    "List shows the instances an origin expands to and follows DNS changes; an instance drains on this instance only",
                    executeAsync: ListFollowsDnsExpansionAsync),
                new TestCaseDescriptor(IntId, "WaitForIdleHonorsCancellation",
                    "WaitForIdleAsync waits for requests in flight, honors cancellation, and rejects unknown and blank ids",
                    executeAsync: WaitForIdleHonorsCancellationAsync),
                new TestCaseDescriptor(IntId, "DrainRestartUndrainUnderLoad",
                    "Acceptance: drain, wait for idle, restart, and undrain a node under load with no failed request",
                    executeAsync: DrainRestartUndrainUnderLoadAsync)
            });
        }

        private static async Task MethodAndApiAgreeAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(2), enableManagement: true))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;
                Check.True(ReferenceEquals(d.Origins, d.ManagementService.Origins), "the drain routes use the daemon's object");

                // o1 through the method (by GUID), o2 through the API (by identifier).
                OriginDrainStatus byMethod = await d.Origins.DrainAsync(new OriginServerConfig("o1").GUID.ToString(), ct).ConfigureAwait(false);
                V6Response byApi = await Mgmt(h, HttpMethod.Post, "/origins/o2/drain").ConfigureAwait(false);
                Check.Equal(200, byApi.Status, "API drain");

                OriginServerConfig stored1 = (await d.Client.OriginServers.GetByIdentifierAsync("o1", ct).ConfigureAwait(false))!;
                OriginServerConfig stored2 = (await d.Client.OriginServers.GetByIdentifierAsync("o2", ct).ConfigureAwait(false))!;
                Check.True(stored1.Draining && stored1.DrainStartedUtc.HasValue, "the in-process drain is stored like an API drain");
                Check.True(stored2.Draining && stored2.DrainStartedUtc.HasValue, "the API drain is stored");
                Check.True(byMethod.Draining && byMethod.DrainedDirectly && byMethod.DrainStartedUtc.HasValue, "method result");

                // Same shape and values, apart from the identifier and the start time.
                JsonObject apiO2 = JsonNode.Parse(byApi.Body)!.AsObject();
                JsonObject methodO1 = Serialize(byMethod);
                Check.Equal(Keys(apiO2), Keys(methodO1), "same members");
                foreach (string key in new[] { "Draining", "DrainedDirectly", "InFlightRequests", "TcpConnections", "Idle", "FollowerCount", "InstanceCount" })
                    Check.Equal(apiO2[key]?.ToJsonString(), methodO1[key]?.ToJsonString(), key);

                // The API body for an origin equals what the method returns for it.
                foreach (string id in new[] { "o1", "o2" })
                {
                    V6Response get = await Mgmt(h, HttpMethod.Get, "/origins/" + id + "/drain").ConfigureAwait(false);
                    OriginDrainStatus? method = await d.Origins.GetDrainStatusAsync(id, ct).ConfigureAwait(false);
                    Check.True(JsonNode.DeepEquals(JsonNode.Parse(get.Body), Serialize(method!)), id + ": API " + get.Body + " vs method " + Serialize(method!).ToJsonString());
                }

                // Undrain both ways; unknown ids are 404 and KeyNotFoundException.
                OriginDrainStatus undrained = await d.Origins.UndrainAsync("o2", ct).ConfigureAwait(false);
                Check.False(undrained.Draining, "method undrain");
                Check.Equal(200, (await Mgmt(h, HttpMethod.Post, "/origins/o1/undrain").ConfigureAwait(false)).Status, "API undrain");
                Check.False((await d.Client.OriginServers.GetByIdentifierAsync("o2", ct).ConfigureAwait(false))!.Draining, "method undrain stored");
                Check.False(d.Origins.List().Any(o => o.Drain.Draining), "nothing draining");
                Check.Equal(404, (await Mgmt(h, HttpMethod.Post, "/origins/ghost/drain").ConfigureAwait(false)).Status, "API 404");
                await Check.ThrowsAsync<KeyNotFoundException>(() => d.Origins.DrainAsync("ghost", ct), "method KeyNotFoundException");
                Check.True(await d.Origins.GetDrainStatusAsync("ghost", ct).ConfigureAwait(false) == null, "status of an unknown origin is null");
            }
        }

        private static async Task ListShowsHealthAndActivityAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(2)))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;
                List<OriginStatus> list = d.Origins.List();
                Check.Equal("o1,o2", String.Join(",", list.Select(o => o.Identifier)), "configuration order");
                Check.True(list.All(o => o.Health.IsHealthy && o.Drain.Idle && !o.Drain.Draining), "healthy, idle, not draining");
                Check.Equal(new OriginServerConfig("o1").GUID, list[0].GUID, "GUID");

                h.Origins[0].ArtificialDelayMs = 3000;
                h.Origins[1].ArtificialDelayMs = 3000;
                Task<V6Response> slow = V6IntKit.GetAsync(h, "/api/users");
                await WaitFor(() => d.Origins.List().Any(o => o.Drain.InFlightRequests == 1), "a request in flight").ConfigureAwait(false);
                OriginStatus busy = d.Origins.List().Single(o => o.Drain.InFlightRequests == 1);
                Check.False(busy.Drain.Idle, "busy origin not idle");
                h.Origins[0].ArtificialDelayMs = 0;
                h.Origins[1].ArtificialDelayMs = 0;
                Check.Equal(200, (await slow.ConfigureAwait(false)).Status, "slow request completed");
                await WaitFor(() => d.Origins.List().All(o => o.Drain.Idle), "idle again").ConfigureAwait(false);
            }
        }

        private static async Task ListFollowsDnsExpansionAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(1), waitForHealthy: false, configure: s =>
            {
                OriginServer nodes = new OriginServer
                {
                    Identifier = "nodes",
                    Hostname = "nodes.test",
                    Port = s.Origins[0].Port,
                    HealthCheckIntervalMs = 1000,
                    HealthyThreshold = 1,
                    UnhealthyThreshold = 1
                };
                nodes.Connection.ExpandAddresses = true;
                nodes.Connection.DnsRefreshSeconds = 0;
                s.Origins.Add(nodes);
            }))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;
                FixedResolver dns = new FixedResolver("127.0.0.1", "127.0.0.2");
                d.OriginExpansion.Resolver = dns;
                await d.OriginExpansion.RefreshAsync(ct).ConfigureAwait(false);

                OriginStatus nodes = d.Origins.List().Single(o => o.Identifier == "nodes");
                Check.Equal("nodes@127.0.0.1,nodes@127.0.0.2", String.Join(",", nodes.Health.Instances!.Select(i => i.Identifier)), "health lists the instances");
                Check.Equal(2, nodes.Drain.InstanceCount, "drain lists the instances");

                OriginDrainStatus instance = await d.Origins.DrainAsync("nodes@127.0.0.2", ct).ConfigureAwait(false);
                Check.True(instance.Draining && instance.Parent == "nodes", "instance draining: " + JsonSerializer.Serialize(instance));
                Check.True(await d.Client.OriginServers.GetByIdentifierAsync("nodes@127.0.0.2", ct).ConfigureAwait(false) == null, "an instance is never stored");
                Check.False((await d.Client.OriginServers.GetByIdentifierAsync("nodes", ct).ConfigureAwait(false))!.Draining, "its origin is not drained");
                Check.True(d.Origins.List().Single(o => o.Identifier == "nodes").Drain.Instances!.Single(i => i.Identifier == "nodes@127.0.0.2").Draining, "list shows the drained instance");

                dns.Set("127.0.0.1");
                await d.OriginExpansion.RefreshAsync(ct).ConfigureAwait(false);
                await WaitFor(() => d.Origins.List().Single(o => o.Identifier == "nodes").Drain.InstanceCount == 1, "the list drops the instance that left DNS").ConfigureAwait(false);
                Check.Equal("nodes@127.0.0.1", d.Origins.List().Single(o => o.Identifier == "nodes").Health.Instances!.Single().Identifier, "one instance left");
            }
        }

        private static async Task WaitForIdleHonorsCancellationAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(1)))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;
                Check.Throws<ArgumentOutOfRangeException>(() => d.Origins.IdlePollIntervalMs = 5, "poll interval minimum");
                Check.Throws<ArgumentOutOfRangeException>(() => d.Origins.IdlePollIntervalMs = 10001, "poll interval maximum");
                d.Origins.IdlePollIntervalMs = 50;

                Check.True((await d.Origins.WaitForIdleAsync("o1", ct).ConfigureAwait(false)).Idle, "idle origin returns at once");

                h.Origins[0].ArtificialDelayMs = 4000;
                Task<V6Response> slow = V6IntKit.GetAsync(h, "/api/users");
                await WaitFor(() => h.Settings.Origins[0].InFlightRequests > 0, "request in flight").ConfigureAwait(false);
                h.Origins[0].ArtificialDelayMs = 0;
                await d.Origins.DrainAsync("o1", ct).ConfigureAwait(false);

                using (CancellationTokenSource cts = new CancellationTokenSource(300))
                {
                    DateTime started = DateTime.UtcNow;
                    await Check.ThrowsAsync<OperationCanceledException>(() => d.Origins.WaitForIdleAsync("o1", cts.Token), "cancelled while busy").ConfigureAwait(false);
                    Check.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2), "cancellation ends the wait promptly");
                }
                using (CancellationTokenSource cancelled = new CancellationTokenSource())
                {
                    cancelled.Cancel();
                    await Check.ThrowsAsync<OperationCanceledException>(() => d.Origins.WaitForIdleAsync("o1", cancelled.Token), "already cancelled").ConfigureAwait(false);
                }

                OriginDrainStatus idle = await d.Origins.WaitForIdleAsync("o1", ct).ConfigureAwait(false);
                Check.True(idle.Idle && idle.Draining && idle.InFlightRequests == 0, "idle once the request completed");
                Check.True(slow.IsCompleted, "the request in flight completed first");
                Check.Equal(200, (await slow.ConfigureAwait(false)).Status, "and succeeded");

                await Check.ThrowsAsync<KeyNotFoundException>(() => d.Origins.WaitForIdleAsync("ghost", ct), "unknown id").ConfigureAwait(false);
                await Check.ThrowsAsync<ArgumentException>(() => d.Origins.WaitForIdleAsync(" ", ct), "blank id").ConfigureAwait(false);
                await d.Origins.UndrainAsync("o1", ct).ConfigureAwait(false);
            }
        }

        private static async Task DrainRestartUndrainUnderLoadAsync(CancellationToken ct)
        {
            using (ProxyHarness h = new ProxyHarness(V6IntKit.Names(2)))
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;
                d.Origins.IdlePollIntervalMs = 50;

                int failures = 0;
                int total = 0;
                string lastFailure = "";
                ConcurrentDictionary<string, int> servedBy = new ConcurrentDictionary<string, int>();
                using (CancellationTokenSource stop = new CancellationTokenSource())
                {
                    List<Task> workers = new List<Task>();
                    for (int w = 0; w < 4; w++)
                    {
                        workers.Add(Task.Run(async () =>
                        {
                            while (!stop.IsCancellationRequested)
                            {
                                V6Response r = await LoadGetAsync(h, "/api/users").ConfigureAwait(false);
                                Interlocked.Increment(ref total);
                                if (r.Status != 200) { Interlocked.Increment(ref failures); lastFailure = r.Status + " " + r.Body; }
                                else servedBy.AddOrUpdate(r.OriginId ?? "", 1, (k, v) => v + 1);
                            }
                        }));
                    }

                    await WaitFor(() => servedBy.ContainsKey("o1") && servedBy.ContainsKey("o2"), "both origins serving").ConfigureAwait(false);

                    // Drain o1 and wait until nothing is in flight on it.
                    await d.Origins.DrainAsync("o1", ct).ConfigureAwait(false);
                    using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        limit.CancelAfter(TimeSpan.FromSeconds(30));
                        int sentWhenDrained = h.Origins[0].RequestCount;
                        try
                        {
                            OriginDrainStatus idle = await d.Origins.WaitForIdleAsync("o1", limit.Token).ConfigureAwait(false);
                            Check.True(idle.Idle && idle.InFlightRequests == 0, "o1 idle");
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            OriginDrainStatus? busy = await d.Origins.GetDrainStatusAsync("o1", ct).ConfigureAwait(false);
                            throw new TimeoutException("o1 not idle 30 s after its drain: " + Serialize(busy!).ToJsonString() + "; requests it got since the drain: "
                                + (h.Origins[0].RequestCount - sentWhenDrained) + "; load requests " + Volatile.Read(ref total) + ", failures " + failures + " (" + lastFailure + ")");
                        }
                    }

                    // Restart the node: stop it, keep traffic going on o2, start it again on the same port.
                    // Counted at the node: a client may still be reading the last response it sent before it went idle.
                    int beforeRestart = h.Origins[0].RequestCount;
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    h.Origins[0].Stop();
                    await Task.Delay(2500, ct).ConfigureAwait(false);
                    h.Origins[0].Start();
                    Check.Equal(beforeRestart, h.Origins[0].RequestCount, "no request reached o1 while drained");
                    await WaitFor(() => h.Settings.Origins.Single(o => o.Identifier == "o1").Healthy, "o1 healthy after restart").ConfigureAwait(false);

                    int servedBefore = servedBy.TryGetValue("o1", out int c1) ? c1 : 0;
                    await d.Origins.UndrainAsync("o1", ct).ConfigureAwait(false);
                    await WaitFor(() => (servedBy.TryGetValue("o1", out int c2) ? c2 : 0) > servedBefore, "o1 back in rotation", () => "total " + Volatile.Read(ref total) + ", failures " + failures + ", served " + String.Join(" ", servedBy.Select(k => k.Key + "=" + k.Value)) + ", workers " + String.Join(" ", workers.Select(t => t.Status.ToString() + (t.Exception != null ? ":" + t.Exception.InnerException?.Message : "")))).ConfigureAwait(false);
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    stop.Cancel();
                    await Task.WhenAll(workers).ConfigureAwait(false);
                }

                Check.True(total > 50, "load ran (" + total + " requests)");
                Check.Equal(0, failures, "no failed request (" + total + " sent; last failure: " + lastFailure + ")");
            }
        }

        /// <summary>
        /// GET through the gateway on a pooled connection, for load loops. A transport error is reported as status 0.
        /// </summary>
        internal static async Task<V6Response> LoadGetAsync(ProxyHarness h, string path)
        {
            try
            {
                using (HttpResponseMessage resp = await _Load.GetAsync(h.Url(path)).ConfigureAwait(false))
                {
                    V6Response ret = new V6Response { Status = (int)resp.StatusCode };
                    foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Headers)
                        ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    ret.Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return ret;
                }
            }
            catch (HttpRequestException e)
            {
                return new V6Response { Status = 0, Body = e.Message };
            }
        }

        private static JsonObject Serialize(OriginDrainStatus status)
        {
            // The management API's options: indented, nulls left out.
            JsonSerializerOptions options = new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
            return JsonNode.Parse(JsonSerializer.Serialize(status, options))!.AsObject();
        }

        private static string Keys(JsonObject o)
        {
            return String.Join(",", o.Select(kvp => kvp.Key).OrderBy(k => k, StringComparer.Ordinal));
        }

        private static async Task WaitFor(Func<bool> condition, string what, Func<string>? describe = null)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what + (describe != null ? "; " + describe() : ""));
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        private static Task<V6Response> Mgmt(ProxyHarness h, HttpMethod method, string path)
        {
            return V6IntKit.SendUrlAsync(h.ManagementUrl(Base + path), method, null, null, "Authorization", "Bearer " + AdminToken);
        }

        #endregion

        #region Private-Classes

        private sealed class FixedResolver : IOriginAddressResolver
        {
            private volatile List<IPAddress> _Addresses;

            public FixedResolver(params string[] addresses)
            {
                _Addresses = addresses.Select(IPAddress.Parse).ToList();
            }

            public void Set(params string[] addresses)
            {
                _Addresses = addresses.Select(IPAddress.Parse).ToList();
            }

            public Task<IReadOnlyList<IPAddress>> ResolveAsync(string hostname, CancellationToken token)
            {
                return Task.FromResult<IReadOnlyList<IPAddress>>(_Addresses.ToList());
            }
        }

        #endregion
    }
}
