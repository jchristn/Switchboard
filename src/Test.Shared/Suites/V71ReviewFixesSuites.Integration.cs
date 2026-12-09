#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Client;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    public static partial class V71ReviewFixesSuites
    {
        #region Private-Members

        private const string RecordingOriginId = "rf-rec";
        private const string HostToken = "review-fixes-host-token";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) };

        #endregion

        #region Integration-Suites

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            return new TestSuiteDescriptor(s, "7.1 review fixes: integration", new List<TestCaseDescriptor>
            {
                // ------------------------------------------------------------ 1. Response cache and decision rewrites

                CacheCase(s, "CacheRewriteNoLeak", "Two tenants, one client URL, different rewrites: neither sees the other's cached answer (BYPASS), for each kind of rewrite", async (h, origin, ct) =>
                {
                    foreach (string kind in new[] { "path", "query", "header", "remove" })
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) => Task.FromResult(TenantRewrite(c, kind, false));
                        string path = "/v1/projects/mine-" + kind;
                        int before = TotalHits(origin);
                        string acme = await GetAsync(h, path, "acme-key").ConfigureAwait(false);
                        string globex = await GetAsync(h, path, "globex-key").ConfigureAwait(false);
                        string acmeAgain = await GetAsync(h, path, "acme-key").ConfigureAwait(false);
                        Check.Equal("200 BYPASS acme", acme, kind + ": acme");
                        // In the "remove" kind globex's decision rewrites nothing, so its request is cached as usual.
                        Check.Equal(kind == "remove" ? "200 MISS globex" : "200 BYPASS globex", globex, kind + ": globex gets its own project, not acme's");
                        Check.Equal("200 BYPASS acme", acmeAgain, kind + ": acme again");
                        Check.Equal(before + 3, TotalHits(origin), kind + ": every request reached the origin");
                    }
                }),

                CacheCase(s, "CacheVaryKeyPartitions", "With CacheVaryKey a rewriting decision is cached per key: each tenant gets its own entry and its own answer", async (h, origin, ct) =>
                {
                    h.Daemon!.Callbacks.DecideRequest = (c, t) => Task.FromResult(TenantRewrite(c, "path", true));
                    int before = TotalHits(origin);
                    Check.Equal("200 MISS acme", await GetAsync(h, "/v1/projects/mine", "acme-key").ConfigureAwait(false), "acme miss");
                    Check.Equal("200 MISS globex", await GetAsync(h, "/v1/projects/mine", "globex-key").ConfigureAwait(false), "globex misses too (its own key)");
                    Check.Equal("200 HIT acme", await GetAsync(h, "/v1/projects/mine", "acme-key").ConfigureAwait(false), "acme hit, acme's answer");
                    Check.Equal("200 HIT globex", await GetAsync(h, "/v1/projects/mine", "globex-key").ConfigureAwait(false), "globex hit, globex's answer");
                    Check.Equal(before + 2, TotalHits(origin), "one origin request per tenant");

                    // A decision without the key (and without a rewrite) does not see the partitioned entries.
                    h.Daemon.Callbacks.DecideRequest = (c, t) => Task.FromResult(GatewayDecision.Continue());
                    Check.Equal("404 MISS -", await GetAsync(h, "/v1/projects/mine", "acme-key").ConfigureAwait(false), "the shared partition is separate");
                }),

                CacheCase(s, "CacheNoRewriteStillCached", "A Continue decision that rewrites nothing is cached as before", async (h, origin, ct) =>
                {
                    h.Daemon!.Callbacks.DecideRequest = (c, t) => Task.FromResult(GatewayDecision.Continue().AddHistoryTag("t", "x"));
                    Check.Equal("200 MISS acme", await GetAsync(h, "/v1/projects/p-acme", "acme-key").ConfigureAwait(false), "miss");
                    Check.Equal("200 HIT acme", await GetAsync(h, "/v1/projects/p-acme", "globex-key").ConfigureAwait(false), "hit");
                }),

                // ------------------------------------------------------------ 3. Client disconnect during the decision hook

                new TestCaseDescriptor(s, "DecisionHookClientLeaves", "A client that leaves while the decision hook runs is a client disconnect (499, outcome cancelled), not a hook error or 500", async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new[] { "o1" }, configure: settings =>
                    {
                        settings.Endpoints[0].Hooks.DecisionHandler = "slow";
                        settings.Endpoints[0].Hooks.DecisionTimeoutMs = 30000;
                    }))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        ConcurrentQueue<GatewayRequestSummary> summaries = new ConcurrentQueue<GatewayRequestSummary>();
                        TaskCompletionSource hookCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        h.Daemon!.Callbacks.RequestCompleted = summaries.Enqueue;
                        h.Daemon.Callbacks.DecideRequest = async (c, token) =>
                        {
                            try
                            {
                                await Task.Delay(20000, token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                hookCancelled.TrySetResult();
                                throw;
                            }
                            return GatewayDecision.Continue();
                        };

                        List<string> measured = new List<string>();
                        int requestsBefore = h.Origins[0].RequestCount;
                        using (MeterListener listener = HookListener(measured))
                        {
                            using (HttpClient impatient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) })
                            {
                                try
                                {
                                    await impatient.GetAsync(h.Url("/api/users")).ConfigureAwait(false);
                                    Check.True(false, "the client should have given up");
                                }
                                catch (TaskCanceledException)
                                {
                                }
                            }

                            await hookCancelled.Task.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                            GatewayRequestSummary r = await WaitForSummaryAsync(summaries).ConfigureAwait(false);
                            Check.Equal(499, r.StatusCode, "499, not 500 (" + r.ErrorCategory + ")");
                            Check.Equal(GatewayRequestSummary.ClientDisconnectedCategory, r.ErrorCategory, "client_disconnected, not hook_error");
                            await Task.Delay(200).ConfigureAwait(false);
                            lock (measured)
                            {
                                Check.True(measured.Contains("switchboard_hook_invocations_total|decision|cancelled"), "outcome cancelled: " + String.Join(", ", measured));
                                Check.False(measured.Any(m => m.StartsWith("switchboard_hook_errors_total|decision|", StringComparison.Ordinal)), "no hook error: " + String.Join(", ", measured));
                                Check.False(measured.Contains("switchboard_hook_invocations_total|decision|error"), "not outcome error");
                            }
                        }
                        Check.Equal(requestsBefore, h.Origins[0].RequestCount, "the origin was never contacted");
                    }
                }),

                // ------------------------------------------------------------ 4. Concurrent handler dials

                TcpCase(s, "HandlerConcurrentDials", "A handler that dials eight origins at once gets eight separate connections; closing one leaves the others working", "dial-many", null, async (h, ct) =>
                {
                    TaskCompletionSource<string> outcome = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    h.Daemon.Callbacks.TcpSessionHandlers["dial-many"] = new DelegateTcpSessionHandler(async (ctx, token) =>
                    {
                        try
                        {
                            TcpOriginConnection[] conns = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ctx.DialOriginAsync(token))).ConfigureAwait(false);
                            string result = "attempts=" + ctx.ConnectAttempts;
                            for (int closed = 0; closed < conns.Length; closed++)
                            {
                                for (int i = closed; i < conns.Length; i++)
                                {
                                    byte[] payload = new byte[] { (byte)('a' + i) };
                                    await conns[i].Stream.WriteAsync(payload, token).ConfigureAwait(false);
                                    byte[] back = new byte[1];
                                    int got = await conns[i].Stream.ReadAsync(back, token).ConfigureAwait(false);
                                    if (got != 1 || back[0] != payload[0]) result += " connection " + i + " broken after " + closed + " closed";
                                }
                                await conns[closed].DisposeAsync().ConfigureAwait(false);
                            }
                            outcome.TrySetResult(result);
                        }
                        catch (Exception e)
                        {
                            outcome.TrySetResult("failed: " + e.GetType().Name + " " + e.Message);
                        }
                        await ctx.ClientStream.WriteAsync(Encoding.ASCII.GetBytes("done\n"), token).ConfigureAwait(false);
                    });

                    using (Socket c = await h.ConnectAsync(ct).ConfigureAwait(false))
                    {
                        string result = await outcome.Task.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                        Check.Equal("attempts=8", result, "eight dials, eight working connections");
                        byte[] done = new byte[5];
                        Check.Equal(5, await TcpTestOrigin.ReadAtMostAsync(c, done, 5, ct).ConfigureAwait(false), "handler finished");
                    }
                }),

                // ------------------------------------------------------------ 5. Handler sessions at shutdown

                new TestCaseDescriptor(s, "HandlerIgnoresTokenAtShutdown", "Dispose waits for a handler that ignores its token through its abandon window; its session row and summary are written before the history and completion queue stop", async ct =>
                {
                    string dbPath = Path.Combine(Path.GetTempPath(), "switchboard_reviewfix_" + Guid.NewGuid().ToString("N") + ".db");
                    TaskCompletionSource started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    ConcurrentQueue<TcpSessionSummary> summaries = new ConcurrentQueue<TcpSessionSummary>();
                    try
                    {
                        using (TcpProxyHarness h = new TcpProxyHarness(1, false, settings =>
                        {
                            settings.TcpEndpoints[0].Handler = "stubborn";
                            settings.Database.Filename = dbPath;
                        }))
                        {
                            h.Start();
                            h.Daemon.Callbacks.TcpSessionCompleted = summaries.Enqueue;
                            h.Daemon.Callbacks.TcpSessionHandlers["stubborn"] = new DelegateTcpSessionHandler(async (ctx, token) =>
                            {
                                started.TrySetResult();
                                await release.Task.ConfigureAwait(false);
                            });

                            using (Socket c = await h.ConnectAsync(ct).ConfigureAwait(false))
                            {
                                await started.Task.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                                Stopwatch sw = Stopwatch.StartNew();
                                h.Daemon.Dispose();
                                sw.Stop();
                                Check.True(sw.Elapsed >= TimeSpan.FromMilliseconds(TcpProxyService.HandlerExitGraceMs + TcpProxyService.HandlerAbandonMs - 500),
                                    "Dispose waited through the handler's exit window (" + sw.ElapsedMilliseconds + " ms)");
                                Check.True(summaries.Count == 1, "the summary was delivered before Dispose returned (" + summaries.Count + ")");
                                Check.True(summaries.TryPeek(out TcpSessionSummary? summary) && summary!.CloseReason == TcpCloseReasonEnum.ShutDown, "closed by shutdown");
                                Check.Equal("stubborn", summary!.HandlerKey, "handler key");
                            }
                        }

                        using (SwitchboardClient client = await SwitchboardClient.CreateAsync(dbPath, ct).ConfigureAwait(false))
                        {
                            EnumerationResult<TcpSessionRecord> rows = await client.TcpSessions.EnumerateAsync(new TcpSessionEnumerationQuery { MaxResults = 100 }, ct).ConfigureAwait(false);
                            Check.Equal(1, rows.Objects.Count, "the session row was written");
                            Check.Equal(TcpCloseReasonEnum.ShutDown, rows.Objects[0].CloseReason, "row close reason");
                        }
                    }
                    finally
                    {
                        release.TrySetResult();
                        foreach (string suffix in new[] { "", "-wal", "-shm" })
                        {
                            try { if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix); } catch (IOException) { }
                        }
                    }
                }),

                new TestCaseDescriptor(s, "HandlerIgnoresTokenAtStopAsync", "Graceful shutdown (StopAsync, then Dispose) with a handler that ignores its token: the drain closes it, Dispose waits through its exit window, and its session row and summary are written", async ct =>
                {
                    string dbPath = Path.Combine(Path.GetTempPath(), "switchboard_reviewfix_" + Guid.NewGuid().ToString("N") + ".db");
                    TaskCompletionSource started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    ConcurrentQueue<TcpSessionSummary> summaries = new ConcurrentQueue<TcpSessionSummary>();
                    try
                    {
                        using (TcpProxyHarness h = new TcpProxyHarness(1, false, settings =>
                        {
                            settings.TcpEndpoints[0].Handler = "stubborn";
                            settings.Database.Filename = dbPath;
                            settings.Shutdown.ReadinessGraceMs = 0;
                            settings.Shutdown.DrainTimeoutMs = 1000;
                        }))
                        {
                            h.Start();
                            h.Daemon.Callbacks.TcpSessionCompleted = summaries.Enqueue;
                            h.Daemon.Callbacks.TcpSessionHandlers["stubborn"] = new DelegateTcpSessionHandler(async (ctx, token) =>
                            {
                                started.TrySetResult();
                                await release.Task.ConfigureAwait(false);
                            });

                            using (Socket c = await h.ConnectAsync(ct).ConfigureAwait(false))
                            {
                                await started.Task.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                                Stopwatch sw = Stopwatch.StartNew();
                                await h.Daemon.StopAsync(ct).ConfigureAwait(false);
                                Check.True(summaries.IsEmpty, "the handler is still running when StopAsync returns (drain 1 s, exit window longer)");
                                h.Daemon.Dispose();
                                sw.Stop();
                                Check.True(sw.Elapsed >= TimeSpan.FromMilliseconds(TcpProxyService.HandlerExitGraceMs + TcpProxyService.HandlerAbandonMs - 500),
                                    "StopAsync and Dispose waited through the handler's exit window (" + sw.ElapsedMilliseconds + " ms)");
                                Check.True(summaries.Count == 1, "the summary was delivered before Dispose returned (" + summaries.Count + ")");
                                Check.True(summaries.TryPeek(out TcpSessionSummary? summary) && summary!.CloseReason == TcpCloseReasonEnum.ShutDown, "closed by shutdown");
                                Check.Equal("stubborn", summary!.HandlerKey, "handler key");
                            }
                        }

                        using (SwitchboardClient client = await SwitchboardClient.CreateAsync(dbPath, ct).ConfigureAwait(false))
                        {
                            EnumerationResult<TcpSessionRecord> rows = await client.TcpSessions.EnumerateAsync(new TcpSessionEnumerationQuery { MaxResults = 100 }, ct).ConfigureAwait(false);
                            Check.Equal(1, rows.Objects.Count, "the session row was written");
                            Check.Equal(TcpCloseReasonEnum.ShutDown, rows.Objects[0].CloseReason, "row close reason");
                        }
                    }
                    finally
                    {
                        release.TrySetResult();
                        foreach (string suffix in new[] { "", "-wal", "-shm" })
                        {
                            try { if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix); } catch (IOException) { }
                        }
                    }
                }),

                // ------------------------------------------------------------ 6. Health checks stop with the daemon

                new TestCaseDescriptor(s, "HealthChecksStopAfterDispose", "Origins are no longer probed once the daemon is disposed", async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new[] { "o1" }))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        OriginHost origin = h.Origins[0];
                        await WaitForAsync(() => origin.HealthCheckCount >= 2, "probes before dispose").ConfigureAwait(false);
                        h.Daemon!.Dispose();
                        await Task.Delay(1500).ConfigureAwait(false);
                        int atDispose = origin.HealthCheckCount;
                        await Task.Delay(4000).ConfigureAwait(false);
                        Check.Equal(atDispose, origin.HealthCheckCount, "no probe after Dispose (interval 1 s, waited 4 s)");
                    }
                }),

                new TestCaseDescriptor(s, "HealthChecksStopAfterStopAsync", "Origins are no longer probed once StopAsync returns, and Dispose afterwards is clean", async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new[] { "o1" }))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        OriginHost origin = h.Origins[0];
                        await WaitForAsync(() => origin.HealthCheckCount >= 2, "probes before stop").ConfigureAwait(false);
                        await h.Daemon!.StopAsync(ct).ConfigureAwait(false);
                        await Task.Delay(1500).ConfigureAwait(false);
                        int atStop = origin.HealthCheckCount;
                        await Task.Delay(4000).ConfigureAwait(false);
                        Check.Equal(atStop, origin.HealthCheckCount, "no probe after StopAsync");
                        h.Daemon.Dispose();
                    }
                }),

                // ------------------------------------------------------------ 7. A failed reload after a committed apply

                new TestCaseDescriptor(s, "ApplyCommittedReloadFails", "When the reload after a committed apply fails, the apply returns a ConfigurationReloadPending warning (no exception) and the next reload makes it live", async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new[] { "o1" }, hostOptions: new SwitchboardHostOptions { SettingsFilePath = null }))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        SwitchboardDaemon d = h.Daemon!;
                        ConfigurationReloadService reload = (ConfigurationReloadService)typeof(SwitchboardDaemon)
                            .GetField("_ConfigurationReloadService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                            .GetValue(d)!;
                        int failures = 0;
                        reload.AfterReplaceCommitted = () =>
                        {
                            if (Interlocked.Increment(ref failures) == 1) throw new InvalidOperationException("simulated read failure after the commit");
                            return Task.CompletedTask;
                        };

                        OriginServer o1 = h.Settings.Origins.Single(o => o.Identifier == "o1");
                        SwitchboardConfiguration c = new SwitchboardConfiguration
                        {
                            Origins = new List<OriginServer> { new OriginServer { Identifier = "o1", Name = "o1", Hostname = "127.0.0.1", Port = o1.Port, HealthCheckIntervalMs = 1000, HealthyThreshold = 1, UnhealthyThreshold = 2 } },
                            Endpoints = new List<ApiEndpoint> { V6IntKit.Endpoint("applied", "o1", "/api/data") }
                        };
                        List<ConfigurationIssue> warnings = await d.ApplyConfigurationAsync(c, ct).ConfigureAwait(false);
                        Check.True(warnings.Any(w => w.Code == SwitchboardDaemon.ConfigurationReloadPendingCode && w.IsWarning), "a ConfigurationReloadPending warning: " + String.Join("; ", warnings));
                        Check.Equal(1, await d.Client.ApiEndpoints.CountAsync(ct).ConfigureAwait(false), "the rows are committed");

                        await d.ReloadConfigurationAsync(ct).ConfigureAwait(false);
                        Check.Equal("applied", String.Join(",", h.Settings.Endpoints.Select(e => e.Identifier)), "the next reload made it live");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/data").ConfigureAwait(false), "served");
                    }
                }),

                // ------------------------------------------------------------ 9. HEAD with a buffered transform

                RecordingCase(s, "HeadWithBufferedTransform", "HEAD with a Buffered transform: the transform runs HeadersOnly and the response keeps the origin's Content-Length; GET gets the transformed length", async (h, rec, ct) =>
                {
                    ConcurrentQueue<string> seen = new ConcurrentQueue<string>();
                    h.Daemon!.Callbacks.DecideRequest = (c, t) => Task.FromResult(new GatewayDecision { ResponseMode = GatewayResponseModeEnum.Buffered });
                    h.Daemon.Callbacks.TransformResponse = (r, t) =>
                    {
                        seen.Enqueue(r.Method + " " + r.RequestedMode + " " + r.Mode);
                        if (r.Mode == GatewayResponseModeEnum.Buffered) r.ReplaceBodyText("short");
                        return Task.CompletedTask;
                    };
                    int bigLength = Encoding.UTF8.GetByteCount(CompatRecordingOrigin.BigBody());

                    using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, h.Url("/rf/big")))
                    using (HttpResponseMessage resp = await _Http.SendAsync(head, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)resp.StatusCode, "HEAD status");
                        Check.Equal((long?)bigLength, resp.Content.Headers.ContentLength, "HEAD keeps the origin's Content-Length");
                    }
                    using (HttpResponseMessage get = await _Http.GetAsync(h.Url("/rf/big"), ct).ConfigureAwait(false))
                    {
                        Check.Equal("short", await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "GET transformed");
                        Check.Equal((long?)5, get.Content.Headers.ContentLength, "GET transformed length");
                    }
                    Check.Equal("HEAD Buffered HeadersOnly|GET Buffered Buffered", String.Join("|", seen), "the transform saw HEAD as HeadersOnly");
                }),

                // ------------------------------------------------------------ 11. The legacy callback reads the request's snapshot

                new TestCaseDescriptor(s, "LegacyAuthUsesSnapshot", "While Callbacks is reassigned concurrently, the legacy callback and the decision hook of one request always come from the same instance", async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new[] { "o1" }, configure: settings => settings.Endpoints[0].Hooks.DecisionHandler = "gate"))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        int mismatches = 0;
                        int decided = 0;
                        SwitchboardCallbacks a = SnapshotCallbacks("A", () => Interlocked.Increment(ref decided), () => Interlocked.Increment(ref mismatches));
                        SwitchboardCallbacks b = SnapshotCallbacks("B", () => Interlocked.Increment(ref decided), () => Interlocked.Increment(ref mismatches));
                        h.Daemon!.Callbacks = a;

                        using (CancellationTokenSource stop = new CancellationTokenSource())
                        {
                            Task swapper = Task.Run(async () =>
                            {
                                bool useA = false;
                                while (!stop.IsCancellationRequested)
                                {
                                    h.Daemon.Callbacks = useA ? a : b;
                                    useA = !useA;
                                    await Task.Yield();
                                }
                            });
                            Task[] senders = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
                            {
                                for (int i = 0; i < 40; i++)
                                {
                                    using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/authenticated")).ConfigureAwait(false))
                                        await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                                }
                            })).ToArray();
                            await Task.WhenAll(senders).ConfigureAwait(false);
                            stop.Cancel();
                            await swapper.ConfigureAwait(false);
                        }
                        Check.True(Volatile.Read(ref decided) >= 300, "requests were decided (" + decided + ")");
                        Check.Equal(0, Volatile.Read(ref mismatches), "every decision saw the legacy result of its own callback set");
                    }
                }),

                // ------------------------------------------------------------ 12. Default credentials with seeding off

                new TestCaseDescriptor(s, "WhitespaceAdminTokenRefused", "With SeedDefaultAdmin false and the management API on, a whitespace-only AdminToken is refused like an empty one", async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new[] { "o1" }, enableManagement: true, waitForHealthy: false,
                        configure: settings => settings.Management.AdminToken = "   ",
                        hostOptions: new SwitchboardHostOptions { SeedDefaultAdmin = false }))
                    {
                        ManagementConfigurationException? caught = null;
                        try
                        {
                            await h.StartAsync(ct).ConfigureAwait(false);
                        }
                        catch (ManagementConfigurationException e)
                        {
                            caught = e;
                        }
                        Check.True(caught != null, "refused");
                        Check.Equal(ManagementConfigurationException.CodeAdminTokenRequired, caught!.Code, "code");
                        Check.Contains(caught.Message, "not set", "treated as not set");
                    }
                }),

                new TestCaseDescriptor(s, "StaleDefaultCredentialsWarned", "A database seeded by an earlier start keeps the default user and token; with SeedDefaultAdmin false the start warns about both, never logging the secrets", async ct =>
                {
                    string dbPath = Path.Combine(Path.GetTempPath(), "switchboard_reviewfix_" + Guid.NewGuid().ToString("N") + ".db");
                    string logDir = Path.Combine(Path.GetTempPath(), "switchboard_reviewfix_logs_" + Guid.NewGuid().ToString("N"));
                    using (TestDatabaseLease lease = await TestDatabaseLease.CreateAsync(dbPath, ct).ConfigureAwait(false))
                    {
                        try
                        {
                            using (ProxyHarness seeded = new ProxyHarness(new[] { "o1" }, waitForHealthy: false, database: lease))
                            {
                                await seeded.StartAsync(ct).ConfigureAwait(false);
                                Check.Equal(1, await seeded.Daemon!.Client.Users.CountAsync(ct).ConfigureAwait(false), "the first start seeded the default user");
                            }

                            using (ProxyHarness later = new ProxyHarness(new[] { "o1" }, enableManagement: true, waitForHealthy: false, database: lease,
                                configure: settings =>
                                {
                                    settings.Management.AdminToken = HostToken;
                                    settings.Logging.LogDirectory = logDir + Path.DirectorySeparatorChar;
                                    settings.Logging.LogFilename = "sb.log";
                                    settings.Logging.MinimumSeverity = 0;
                                },
                                hostOptions: new SwitchboardHostOptions { SeedDefaultAdmin = false, SettingsFilePath = null }))
                            {
                                await later.StartAsync(ct).ConfigureAwait(false);
                                V6Response withDefault = await V6IntKit.SendUrlAsync(later.ManagementUrl("/_sb/v1.0/settings"), HttpMethod.Get, null, null,
                                    "Authorization", "Bearer " + Constants.DefaultAdminToken).ConfigureAwait(false);
                                Check.Equal(200, withDefault.Status, "the stale default token still works (which is why the start warns)");
                            }

                            string log = String.Join("\n", Directory.GetFiles(logDir).Select(File.ReadAllText));
                            Check.Contains(log, "still accepts the documented default bearer token", "credential warning in: " + String.Join(" / ", log.Split('\n').Where(l => l.Contains("default", StringComparison.OrdinalIgnoreCase))));
                            Check.Contains(log, "still has the default password", "password warning");
                            Check.Contains(log, "SeedDefaultAdmin is false", "the warning says seeding is off");
                            Check.False(log.Contains(Constants.DefaultAdminToken, StringComparison.Ordinal), "the token is never logged");
                            Check.False(log.Contains(HostToken, StringComparison.Ordinal), "the host token is never logged");
                        }
                        finally
                        {
                            try { if (Directory.Exists(logDir)) Directory.Delete(logDir, true); } catch (IOException) { }
                        }
                    }
                })
            });
        }

        #endregion

        #region Private-Methods

        // The reviewer's scenario: X-Api-Key picks the tenant; the decision maps /v1/projects/mine* to the tenant's project
        // through the given kind of rewrite. With vary, the decision names the tenant as the cache partition.
        private static GatewayDecision TenantRewrite(GatewayDecisionContext c, string kind, bool vary)
        {
            string tenant = c.Headers.Get("x-api-key") == "acme-key" ? "acme" : "globex";
            GatewayDecision d = GatewayDecision.Continue();
            if (!c.Path.StartsWith("/v1/projects/mine", StringComparison.Ordinal)) return d;
            switch (kind)
            {
                case "path":
                    d.RewritePath = "/v1/projects/p-" + tenant;
                    break;
                case "query":
                    d.RewriteQuery = "tenant=" + tenant;
                    break;
                case "header":
                    d.SetHeader("x-tenant", tenant);
                    break;
                case "remove":
                    // Every client sends X-Tenant: globex; the origin answers acme without it, and the decision removes it
                    // for acme only.
                    if (tenant == "acme") d.RemoveHeader("x-tenant");
                    break;
            }
            if (vary) d.CacheVaryKey = tenant;
            return d;
        }

        private static TestCaseDescriptor CacheCase(string suiteId, string caseId, string displayName, Func<ProxyHarness, ScriptedOrigin, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                using ScriptedOrigin origin = new ScriptedOrigin("rf-o");
                foreach (string tenant in new[] { "acme", "globex" })
                {
                    string name = tenant;
                    origin.Map("/v1/projects/p-" + name, _ => Project(name));
                }
                origin.Map("/v1/projects/mine-query", head => Project(head.Contains("tenant=acme", StringComparison.Ordinal) ? "acme" : "globex"));
                foreach (string path in new[] { "/v1/projects/mine-header", "/v1/projects/mine-remove" })
                {
                    origin.Map(path, head => Project(ScriptedOrigin.HeaderValue(head, "x-tenant") == "globex" ? "globex" : "acme"));
                }
                origin.Map("/v1/projects/mine", ScriptedResponse.Text(404, "application/json", "{}").With("Cache-Control", "max-age=60"));

                using ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                {
                    ApiEndpoint ep = V6IntKit.Endpoint("rf-cache", origin.Name, "/v1/{*rest}");
                    ep.Hooks.DecisionHandler = "auth";
                    ep.Cache.Enabled = true;
                    settings.Endpoints.Clear();
                    settings.Endpoints.Add(ep);
                    settings.Origins.Add(new OriginServer { Identifier = origin.Name, Name = origin.Name, Hostname = "127.0.0.1", Port = origin.Port, Ssl = false, HealthCheckIntervalMs = 60000, UnhealthyThreshold = 2, HealthyThreshold = 1, MaxParallelRequests = 100, RateLimitRequestsThreshold = 1000 });
                });
                await h.StartAsync(ct).ConfigureAwait(false);
                await body(h, origin, ct).ConfigureAwait(false);
            });
        }

        private static ScriptedResponse Project(string tenant)
        {
            return ScriptedResponse.Text(200, "application/json", "{\"project\":\"" + tenant + "\"}").With("Cache-Control", "max-age=60");
        }

        private static int TotalHits(ScriptedOrigin origin)
        {
            return new[] { "/v1/projects/p-acme", "/v1/projects/p-globex", "/v1/projects/mine-query", "/v1/projects/mine-header", "/v1/projects/mine-remove", "/v1/projects/mine" }
                .Sum(origin.Count);
        }

        // "status X-Cache tenant" for one request with an API key. Every client sends the same X-Tenant hint, so the two
        // tenants' requests are identical apart from the key.
        private static async Task<string> GetAsync(ProxyHarness h, string path, string apiKey)
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url(path));
            req.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);
            req.Headers.TryAddWithoutValidation("X-Tenant", "globex");
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            string xc = resp.Headers.TryGetValues(Constants.CacheStatusHeader, out IEnumerable<string>? v) ? String.Join(",", v) : "-";
            string tenant = body.Contains("acme", StringComparison.Ordinal) ? "acme" : body.Contains("globex", StringComparison.Ordinal) ? "globex" : "-";
            return (int)resp.StatusCode + " " + xc + " " + tenant;
        }

        private static TestCaseDescriptor TcpCase(string suiteId, string caseId, string displayName, string handler, Action<SwitchboardSettings>? configure, Func<TcpProxyHarness, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                using (TcpProxyHarness h = new TcpProxyHarness(1, false, settings =>
                {
                    settings.TcpEndpoints[0].Handler = handler;
                    configure?.Invoke(settings);
                }))
                {
                    h.Start();
                    await body(h, ct).ConfigureAwait(false);
                }
            });
        }

        private static TestCaseDescriptor RecordingCase(string suiteId, string caseId, string displayName, Func<ProxyHarness, CompatRecordingOrigin, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                using CompatRecordingOrigin rec = new CompatRecordingOrigin(RecordingOriginId);
                using ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                {
                    settings.Origins.Add(new OriginServer
                    {
                        Identifier = RecordingOriginId,
                        Name = RecordingOriginId,
                        Hostname = "127.0.0.1",
                        Port = rec.Port,
                        Ssl = false,
                        HealthCheckIntervalMs = 1000,
                        HealthyThreshold = 1,
                        UnhealthyThreshold = 5
                    });
                    ApiEndpoint ep = V6IntKit.Endpoint("rf", RecordingOriginId, "/rf/{*rest}");
                    V6IntKit.Routes(ep, "HEAD", "/rf/{*rest}");
                    ep.Hooks.DecisionHandler = "facade";
                    settings.Endpoints.Add(ep);
                });
                await h.StartAsync(ct).ConfigureAwait(false);
                await body(h, rec, ct).ConfigureAwait(false);
            });
        }

        // A callback set whose legacy callback names the set, and whose decision hook checks that the legacy result it is
        // given came from the same set.
        private static SwitchboardCallbacks SnapshotCallbacks(string name, Action decided, Action mismatch)
        {
            SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
            callbacks.AuthenticateAndAuthorize = _ =>
            {
                AuthContext ctx = new AuthContext { Identity = name };
                ctx.Authentication.Result = Switchboard.Core.AuthenticationResultEnum.Success;
                ctx.Authorization.Result = Switchboard.Core.AuthorizationResultEnum.Success;
                return Task.FromResult(ctx);
            };
            callbacks.DecideRequest = (c, t) =>
            {
                decided();
                if (c.LegacyAuth == null || c.LegacyAuth.Identity != name) mismatch();
                return Task.FromResult(GatewayDecision.Continue());
            };
            return callbacks;
        }

        // Records "instrument|hook|outcome or reason" for the shared hook counters.
        private static MeterListener HookListener(List<string> measured)
        {
            MeterListener listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == SwitchboardTelemetry.Meter.Name
                    && (instrument.Name == "switchboard_hook_invocations_total" || instrument.Name == "switchboard_hook_errors_total"))
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
            {
                string hook = "";
                string label = "";
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    if (tag.Key == "hook") hook = tag.Value as string ?? "";
                    else if (tag.Key == "outcome" || tag.Key == "reason") label = tag.Value as string ?? "";
                }
                lock (measured) measured.Add(instrument.Name + "|" + hook + "|" + label);
            });
            listener.Start();
            return listener;
        }

        private static async Task<GatewayRequestSummary> WaitForSummaryAsync(ConcurrentQueue<GatewayRequestSummary> summaries)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (true)
            {
                if (summaries.TryPeek(out GatewayRequestSummary? summary)) return summary!;
                if (DateTime.UtcNow > deadline) throw new TimeoutException("no request summary");
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        private static async Task WaitForAsync(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
