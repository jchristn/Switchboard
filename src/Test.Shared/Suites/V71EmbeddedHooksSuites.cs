#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Database.Sqlite;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.1.0 integration of the embedding items (E1, E2) with the hooks (E3, E6, E7, E8, E9): TCP session handlers and
    /// TCP completion summaries on a daemon started with <see cref="SwitchboardDaemon.StartAsync"/>, the same with the
    /// in-memory SQLite store, and <see cref="SwitchboardDaemon.ApplyConfigurationAsync"/> carrying the <c>Hooks</c>
    /// policy and <c>TcpEndpoint.Handler</c> and reporting <c>HookHandlerNotRegistered</c> exactly as
    /// <c>POST /config/validate</c> does.
    /// </summary>
    public static class V71EmbeddedHooksSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string IntId = "V71Int_EmbeddedHooks";
        private const string TcpKey = "greeter";
        private const string Greeting = "hello from the handler\n";
        private const string AdminToken = "sbadmin";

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

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string? sqliteOnly = TestDatabaseProvider.IsPostgres ? "runs on SQLite only: the in-memory store is a SQLite feature" : null;
            return new TestSuiteDescriptor(IntId, "7.1 embedding with hooks (integration, " + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(IntId, "TcpHandlerAfterStartAsync",
                    "With AutoStart false, a TCP session handler and the TCP completion callback assigned before StartAsync handle the first connection",
                    executeAsync: ct => TcpHandlerAfterStartAsync(false, ct)),
                new TestCaseDescriptor(IntId, "TcpHandlerAfterStartAsyncInMemory",
                    "The same on the in-memory store: the handler key and the session (with its PROXY columns) are stored",
                    skipReason: sqliteOnly, executeAsync: ct => TcpHandlerAfterStartAsync(true, ct)),
                new TestCaseDescriptor(IntId, "ApplyCarriesHooksAndMatchesValidate",
                    "ApplyConfigurationAsync carries the Hooks policy and TcpEndpoint.Handler, the decision hook and its history tags work (on the in-memory store with SQLite), and its HookHandlerNotRegistered warnings equal POST /config/validate's",
                    executeAsync: ApplyCarriesHooksAndMatchesValidateAsync)
            });
        }

        private static async Task TcpHandlerAfterStartAsync(bool inMemory, CancellationToken ct)
        {
            using (TcpProxyHarness h = new TcpProxyHarness(
                1,
                configure: s =>
                {
                    s.TcpEndpoints[0].Handler = TcpKey;
                    s.TcpSessionHistory.Enable = true;
                    if (inMemory) InMemory(s);
                },
                hostOptions: new SwitchboardHostOptions { AutoStart = false, SettingsFilePath = null }))
            {
                h.Start();
                SwitchboardDaemon d = h.Daemon;
                Check.False(d.IsStarted, "not started");
                Check.True(d.TcpProxy == null, "no TCP proxy before StartAsync");
                if (inMemory) Check.True(d.Client.Database is SqliteDatabaseDriver sqlite && sqlite.IsInMemory, "in-memory driver");

                ConcurrentQueue<TcpSessionSummary> summaries = new ConcurrentQueue<TcpSessionSummary>();
                SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                callbacks.TcpSessionHandlers[TcpKey] = new DelegateTcpSessionHandler(async (context, token) =>
                {
                    byte[] greeting = Encoding.ASCII.GetBytes(Greeting);
                    await context.ClientStream.WriteAsync(greeting, 0, greeting.Length, token).ConfigureAwait(false);
                    await context.ClientStream.FlushAsync(token).ConfigureAwait(false);
                });
                callbacks.TcpSessionCompleted = summaries.Enqueue;
                d.Callbacks = callbacks;

                await d.StartAsync(ct).ConfigureAwait(false);
                Check.True(ReferenceEquals(callbacks, d.TcpProxy?.Callbacks), "the TCP proxy got the callbacks assigned before StartAsync");

                using (Socket c = await h.ConnectAsync(ct).ConfigureAwait(false))
                {
                    string got = await ReadAllTextAsync(c, ct).ConfigureAwait(false);
                    Check.Equal(Greeting, got, "the first connection ran the handler");
                }

                await WaitFor(() => !summaries.IsEmpty, "TCP completion summary").ConfigureAwait(false);
                Check.True(summaries.TryDequeue(out TcpSessionSummary? summary) && summary != null, "one summary");
                Check.Equal(TcpKey, summary!.HandlerKey, "summary names the handler");
                Check.Equal(TcpCloseReasonEnum.HandlerClosed, summary.CloseReason, "handler closed the session");
                Check.Equal((long)Greeting.Length, summary.BytesToClient, "bytes the handler wrote");

                TcpEndpointConfig? stored = await d.Client.TcpEndpoints.GetByIdentifierAsync(TcpProxyHarness.EndpointId, ct).ConfigureAwait(false);
                Check.Equal(TcpKey, stored?.Handler, "the handler key is stored");

                TcpSessionRecord record = await SingleSessionAsync(d).ConfigureAwait(false);
                Check.Equal(TcpCloseReasonEnum.HandlerClosed, record.CloseReason, "session row");
                Check.True(record.PeerAddress == null && !record.ProxyProtocolReceived, "PROXY columns stored and empty");
            }
        }

        private static async Task ApplyCarriesHooksAndMatchesValidateAsync(CancellationToken ct)
        {
            bool inMemory = !TestDatabaseProvider.IsPostgres;
            int decisions = 0;
            List<ConfigurationIssue> applyWarnings = new List<ConfigurationIssue>();
            SwitchboardConfiguration? config = null;
            ProxyHarness? harness = null;
            harness = new ProxyHarness(
                new[] { "o1" },
                enableManagement: true,
                waitForHealthy: false,
                configure: s =>
                {
                    s.RequestHistory.Enable = true;
                    if (inMemory) InMemory(s);
                },
                hostOptions: new SwitchboardHostOptions { AutoStart = false, SettingsFilePath = null },
                beforeStart: async d =>
                {
                    d.Callbacks.DecideRequest = (c, t) =>
                    {
                        Interlocked.Increment(ref decisions);
                        return Task.FromResult(GatewayDecision.Continue().AddHistoryTag("tenant", "acme"));
                    };

                    config = BuildConfiguration(harness!.Settings.Origins[0].Port);
                    applyWarnings = await d.ApplyConfigurationAsync(config, ct).ConfigureAwait(false);
                });

            using (ProxyHarness h = harness)
            {
                await h.StartAsync(ct).ConfigureAwait(false);
                SwitchboardDaemon d = h.Daemon!;
                if (inMemory) Check.True(d.Client.Database is SqliteDatabaseDriver sqlite && sqlite.IsInMemory, "in-memory driver");

                // The Hooks policy and the TCP handler key went live and into storage.
                ApiEndpoint hooked = h.Settings.Endpoints.Single(e => e.Identifier == "hooked");
                Check.Equal("gate", hooked.Hooks.DecisionHandler, "decision handler live");
                Check.Equal(4096L, hooked.Hooks.DecisionBodyLimitBytes, "body limit live");
                Check.Equal("absent-ws", h.Settings.Endpoints.Single(e => e.Identifier == "ws").Hooks.WebSocketInterceptor, "interceptor live");
                Check.Equal("absent-tcp", h.Settings.TcpEndpoints.Single(t => t.Identifier == "tcp-x").Handler, "TCP handler live");
                ApiEndpointConfig? storedHooked = await d.Client.ApiEndpoints.GetByIdentifierAsync("hooked", ct).ConfigureAwait(false);
                Check.Equal("gate", storedHooked?.Hooks.DecisionHandler, "decision handler stored");
                TcpEndpointConfig? storedTcp = await d.Client.TcpEndpoints.GetByIdentifierAsync("tcp-x", ct).ConfigureAwait(false);
                Check.Equal("absent-tcp", storedTcp?.Handler, "TCP handler stored");

                // The decision hook runs for the applied endpoint, and its tags reach history.
                int status = 0;
                DateTime deadline = DateTime.UtcNow.AddSeconds(30);
                while (status != 200 && DateTime.UtcNow < deadline)
                {
                    using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/api/users"), ct).ConfigureAwait(false))
                        status = (int)resp.StatusCode;
                    if (status != 200) await Task.Delay(200, ct).ConfigureAwait(false);
                }
                Check.Equal(200, status, "proxied through the applied endpoint");
                Check.True(Volatile.Read(ref decisions) > 0, "the decision hook ran");

                // The history record is submitted after the response is sent, so poll rather than flush once.
                List<RequestHistory> tagged = new List<RequestHistory>();
                DateTime historyDeadline = DateTime.UtcNow.AddSeconds(30);
                while (tagged.Count == 0 && DateTime.UtcNow < historyDeadline)
                {
                    await HistoryService(d).FlushAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    tagged = (await d.Client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Tags = new Dictionary<string, string?> { ["tenant"] = "acme" } }).ConfigureAwait(false)).Objects;
                    if (tagged.Count == 0) await Task.Delay(100, ct).ConfigureAwait(false);
                }
                Check.True(tagged.Count > 0, "tagged history records");
                List<string> ids = tagged.Select(r => r.RequestId.ToString()).ToList();
                Check.Equal(tagged.Count, (await d.Client.Database.ReadRequestHistoryTagsAsync(ids, ct).ConfigureAwait(false)).Count, "tags stored");
                foreach (RequestHistory r in tagged) await d.Client.RequestHistory.DeleteByGuidAsync(r.GUID).ConfigureAwait(false);
                Check.Equal(0, (await d.Client.Database.ReadRequestHistoryTagsAsync(ids, ct).ConfigureAwait(false)).Count, "tags removed with their records (cascade)");

                // Apply and /config/validate report the same unresolved hook keys, and none for the registered one.
                List<string> fromApply = applyWarnings
                    .Where(w => w.Code == HookHandlerValidator.WarningCode)
                    .Select(w => w.Message)
                    .OrderBy(m => m, StringComparer.Ordinal)
                    .ToList();
                Check.Equal(2, fromApply.Count, "two unresolved keys from the apply (" + String.Join(" | ", fromApply) + ")");
                Check.True(fromApply.Any(m => m.Contains("absent-ws", StringComparison.Ordinal)), "WebSocket interceptor reported");
                Check.True(fromApply.Any(m => m.Contains("absent-tcp", StringComparison.Ordinal)), "TCP handler reported");
                Check.False(fromApply.Any(m => m.Contains("'gate'", StringComparison.Ordinal)), "the registered decision handler is not reported");

                ConfigurationReplacement rows = ConfigurationProjection.ToRows(config!, DateTime.UtcNow);
                ConfigValidationRequest request = new ConfigValidationRequest
                {
                    Origins = rows.Origins,
                    Endpoints = rows.Endpoints,
                    Routes = rows.Routes,
                    Mappings = rows.Mappings,
                    TcpEndpoints = rows.TcpEndpoints
                };
                using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, h.ManagementUrl("/_sb/v1.0/config/validate"));
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AdminToken);
                req.Content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
                using HttpResponseMessage validate = await _Http.SendAsync(req, ct).ConfigureAwait(false);
                string body = await validate.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)validate.StatusCode, "validate (" + body + ")");

                List<string> fromValidate = new List<string>();
                Dictionary<string, string> hookByHandler = new Dictionary<string, string>(StringComparer.Ordinal);
                using (JsonDocument doc = JsonDocument.Parse(body))
                {
                    foreach (JsonElement w in doc.RootElement.GetProperty("warnings").EnumerateArray())
                    {
                        if (w.GetProperty("code").GetString() != HookHandlerValidator.WarningCode) continue;
                        fromValidate.Add(w.GetProperty("message").GetString()!);
                        hookByHandler[w.GetProperty("handler").GetString()!] = w.GetProperty("hook").GetString()!;
                        if (w.GetProperty("hook").GetString() == HookHandlerValidator.TcpSessionHook)
                            Check.Equal("Handler", w.GetProperty("field").GetString(), "TCP warning names the field");
                    }
                }
                fromValidate.Sort(StringComparer.Ordinal);
                Check.Equal(String.Join(" | ", fromApply), String.Join(" | ", fromValidate), "same warnings from the apply and the route");
                Check.Equal(HookHandlerValidator.WebSocketHook, hookByHandler["absent-ws"], "WebSocket hook kind");
                Check.Equal(HookHandlerValidator.TcpSessionHook, hookByHandler["absent-tcp"], "TCP hook kind");
            }
        }

        #endregion

        #region Helpers

        private static SwitchboardConfiguration BuildConfiguration(int originPort)
        {
            ApiEndpoint hooked = V6IntKit.Endpoint("hooked", "o1", "/api/users");
            hooked.Hooks.DecisionHandler = "gate";
            hooked.Hooks.DecisionBodyLimitBytes = 4096;
            ApiEndpoint ws = V6IntKit.Endpoint("ws", "o1", "/ws");
            ws.Hooks.WebSocketInterceptor = "absent-ws";

            return new SwitchboardConfiguration
            {
                Origins = new List<OriginServer>
                {
                    new OriginServer { Identifier = "o1", Name = "o1", Hostname = "127.0.0.1", Port = originPort, HealthCheckIntervalMs = 1000, HealthyThreshold = 1 },
                    new OriginServer { Identifier = "t1", Name = "t1", Hostname = "127.0.0.1", Port = 9, Type = OriginTypeEnum.Tcp }
                },
                Endpoints = new List<ApiEndpoint> { hooked, ws },
                TcpEndpoints = new List<TcpEndpoint>
                {
                    new TcpEndpoint
                    {
                        Identifier = "tcp-x",
                        Name = "tcp-x",
                        Listener = "tcp-none",
                        OriginServers = new List<string> { "t1" },
                        Handler = "absent-tcp"
                    }
                }
            };
        }

        private static void InMemory(SwitchboardSettings s)
        {
            s.Database.Type = DatabaseTypeEnum.Sqlite;
            s.Database.ConnectionString = null;
            s.Database.Filename = DatabaseSettings.InMemoryFilename;
        }

        private static async Task<string> ReadAllTextAsync(Socket c, CancellationToken ct)
        {
            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            StringBuilder sb = new StringBuilder();
            byte[] buffer = new byte[256];
            int read;
            while ((read = await c.ReceiveAsync(buffer, SocketFlags.None, cts.Token).ConfigureAwait(false)) > 0)
                sb.Append(Encoding.ASCII.GetString(buffer, 0, read));
            return sb.ToString();
        }

        private static async Task<TcpSessionRecord> SingleSessionAsync(SwitchboardDaemon d)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                await d.TcpProxy.Sessions!.FlushAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                EnumerationResult<TcpSessionRecord> page = await d.Client.TcpSessions.EnumerateAsync(new TcpSessionEnumerationQuery { MaxResults = 100 }).ConfigureAwait(false);
                if (page.Objects.Count >= 1) return page.Objects.Single();
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for the TCP session row");
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        private static RequestHistoryCaptureService HistoryService(SwitchboardDaemon d)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            RequestHistoryCaptureService? svc = field?.GetValue(d) as RequestHistoryCaptureService;
            if (svc == null) throw new InvalidOperationException("Request history service not running.");
            return svc;
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
