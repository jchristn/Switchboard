#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.2.0 SB-7: one drain deadline for learned and cookie pins, TCP sessions, and WebSockets
    /// (<see cref="OriginDrainOptions"/>, <c>SwitchboardOrigins.DrainAsync(id, options)</c>, the optional body of
    /// <c>POST /origins/{id}/drain</c>, <see cref="OriginDrainStatus.DeadlineUtc"/> and
    /// <see cref="OriginDrainStatus.WebSocketConnections"/>, and <c>Shutdown.CloseWebSocketsAtDrainTimeout</c>). The unit
    /// suite covers the options, selection, the status, persistence and migration, and reloads; the integration suite runs
    /// one gateway (or two on one database) with HTTP, WebSocket, and TCP origins, on the selected database provider.
    /// </summary>
    public static class V72DrainDeadlineSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites (bind loopback ports).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitId = "V72Unit_DrainDeadline";
        private const string IntId = "V72Int_DrainDeadline";
        private const string Base = "/_sb/v1.0";
        private const string AdminToken = "sbadmin";
        private const string SessionHeader = "Mcp-Session-Id";
        private const string InterceptorKey = "drain-interceptor";
        private const string TcpListenerId = "tcp1";

        // Endpoint defaults far beyond any wait in these tests: only a drain deadline can end pins and sessions in time.
        private const int LongEndpointDrainMs = 600000;

        private static readonly LoggingModule _Logging = CreateQuietLogging();
        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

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

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(UnitId, "7.2 drain deadline: options, selection, status, persistence (" + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                Sync("OptionsDefaultsAndClamping", "OriginDrainOptions defaults are the 7.1.0 drain; DeadlineMs and WebSocketCloseCode are clamped", () =>
                {
                    OriginDrainOptions o = new OriginDrainOptions();
                    Check.True(o.DeadlineMs == null && !o.CloseWebSockets && o.WebSocketCloseCode == 1001 && o.IsDefault, "defaults");
                    o.DeadlineMs = -5;
                    Check.Equal(0, o.DeadlineMs!.Value, "deadline minimum");
                    o.DeadlineMs = Int32.MaxValue;
                    Check.Equal(3600000, o.DeadlineMs!.Value, "deadline maximum");
                    o.DeadlineMs = null;
                    Check.True(o.DeadlineMs == null && o.IsDefault, "null deadline");
                    o.WebSocketCloseCode = 5;
                    Check.Equal(1000, o.WebSocketCloseCode, "code minimum");
                    o.WebSocketCloseCode = 70000;
                    Check.Equal(4999, o.WebSocketCloseCode, "code maximum");
                    Check.False(o.IsDefault, "a changed code is not the default");
                    OriginDrainOptions copy = new OriginDrainOptions { DeadlineMs = 2000, CloseWebSockets = true, WebSocketCloseCode = 4000 }.Clone();
                    Check.True(copy.DeadlineMs == 2000 && copy.CloseWebSockets && copy.WebSocketCloseCode == 4000, "clone");
                    Check.False(new ShutdownSettings().CloseWebSocketsAtDrainTimeout, "shutdown flag off by default");
                }),

                Sync("OptionsJson", "The drain body binds by member name, clamps, and IsDefault is never serialized", () =>
                {
                    OriginDrainOptions o = JsonSerializer.Deserialize<OriginDrainOptions>("{\"DeadlineMs\":99999999,\"CloseWebSockets\":true,\"WebSocketCloseCode\":4001}")!;
                    Check.True(o.DeadlineMs == 3600000 && o.CloseWebSockets && o.WebSocketCloseCode == 4001, "bound and clamped");
                    Check.True(JsonSerializer.Deserialize<OriginDrainOptions>("{}")!.IsDefault, "an empty body is the default");
                    string json = JsonSerializer.Serialize(new OriginDrainOptions { DeadlineMs = 1 });
                    Check.False(json.Contains("IsDefault"), "IsDefault not serialized: " + json);
                    ShutdownSettings s = JsonSerializer.Deserialize<ShutdownSettings>("{\"CloseWebSocketsAtDrainTimeout\":true,\"DrainTimeoutMs\":5000}")!;
                    Check.True(s.CloseWebSocketsAtDrainTimeout && s.DrainTimeoutMs == 5000, "shutdown flag binds");
                }),

                Sync("PinsUseTheDeadline", "A drain deadline overrides Affinity.DrainTimeoutMs for learned and cookie pins; without one the endpoint's value holds", () =>
                {
                    List<OriginServer> origins = new List<OriginServer> { Healthy("a"), Healthy("b") };
                    ApiEndpoint ep = Endpoint("ep", "a", "b");
                    ep.Affinity.LearnFromResponseHeader = SessionHeader;
                    ep.Affinity.Cookie.Enabled = true;
                    ep.Affinity.DrainTimeoutMs = LongEndpointDrainMs;
                    DateTime started = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

                    origins[0].ApplyDrain(true, started, new OriginDrainOptions { DeadlineMs = 2000 });
                    Check.Equal("a", OriginSelector.SelectOrigin(ep, origins, Facts("192.0.2.1"), null, "a", null, new Random(1), started.AddMilliseconds(1999)).Origin?.Identifier, "learned pin held before the deadline");
                    OriginSelection moved = OriginSelector.SelectOrigin(ep, origins, Facts("192.0.2.1"), null, "a", null, new Random(1), started.AddMilliseconds(2000));
                    Check.True(moved.Origin?.Identifier == "b" && moved.LearnedOriginUnavailable, "learned pin moves at the deadline");
                    Check.Equal("a", OriginSelector.SelectOrigin(ep, origins, Facts("192.0.2.2"), "a", null, new Random(1), started.AddMilliseconds(1999)).Origin?.Identifier, "cookie pin held before the deadline");
                    Check.True(OriginSelector.SelectOrigin(ep, origins, Facts("192.0.2.2"), "a", null, new Random(1), started.AddMilliseconds(2000)).Origin?.Identifier != "a", "cookie pin moves at the deadline");

                    origins[0].ApplyDrain(false, null);
                    origins[0].ApplyDrain(true, started, new OriginDrainOptions { DeadlineMs = 0 });
                    Check.True(OriginSelector.SelectOrigin(ep, origins, Facts("192.0.2.1"), null, "a", null, new Random(1), started).Origin?.Identifier == "b", "deadline 0 moves pins at once");

                    origins[0].ApplyDrain(false, null);
                    origins[0].ApplyDrain(true, started, new OriginDrainOptions { CloseWebSockets = true });
                    Check.Equal("a", OriginSelector.SelectOrigin(ep, origins, Facts("192.0.2.1"), null, "a", null, new Random(1), started.AddSeconds(60)).Origin?.Identifier, "no deadline: the endpoint's hold applies (7.1.0)");

                    origins[0].ApplyDrain(false, null);
                    origins[0].ApplyDrain(true, started);
                    Check.Equal("a", OriginSelector.SelectOrigin(ep, origins, Facts("192.0.2.1"), null, "a", null, new Random(1), started.AddSeconds(60)).Origin?.Identifier, "no options: the endpoint's hold applies (7.1.0)");
                }),

                Sync("FollowerPinsUseSourceDeadline", "A HealthFrom follower drains on its source's deadline", () =>
                {
                    OriginServer src = Healthy("src");
                    OriginServer f = Healthy("f");
                    f.HealthFrom = "src";
                    List<OriginServer> origins = new List<OriginServer> { src, f, Healthy("other") };
                    OriginStateResolver.Resolve(origins);
                    ApiEndpoint ep = Endpoint("ep", "f", "other");
                    ep.Affinity.LearnFromResponseHeader = SessionHeader;
                    ep.Affinity.DrainTimeoutMs = LongEndpointDrainMs;
                    DateTime started = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
                    src.ApplyDrain(true, started, new OriginDrainOptions { DeadlineMs = 1500 });
                    Check.Equal("f", OriginSelector.SelectOrigin(ep, origins, Facts("192.0.2.4"), null, "f", null, new Random(1), started.AddMilliseconds(1000)).Origin?.Identifier, "follower pin held");
                    Check.Equal("other", OriginSelector.SelectOrigin(ep, origins, Facts("192.0.2.4"), null, "f", null, new Random(1), started.AddMilliseconds(1500)).Origin?.Identifier, "follower pin moves at the source's deadline");
                    OriginDrainStatus fs = OriginDrainStatus.FromOrigin(f, origins, new List<ApiEndpoint> { ep }, started);
                    Check.Equal(started.AddMilliseconds(1500), fs.DeadlineUtc!.Value, "follower reports the source's deadline");
                }),

                Sync("StatusReportsDeadlineAndWebSockets", "The drain status reports DeadlineUtc, WebSocketConnections over the origin and its followers, and pins until the deadline", () =>
                {
                    OriginServer src = Origin("src");
                    OriginServer f = Origin("f");
                    f.HealthFrom = "src";
                    List<OriginServer> origins = new List<OriginServer> { src, f, Origin("other") };
                    OriginStateResolver.Resolve(origins);
                    ApiEndpoint learned = Endpoint("learned", "f", "other");
                    learned.Affinity.LearnFromResponseHeader = SessionHeader;
                    learned.Affinity.DrainTimeoutMs = LongEndpointDrainMs;
                    ApiEndpoint plain = Endpoint("plain", "src");
                    List<ApiEndpoint> endpoints = new List<ApiEndpoint> { learned, plain };
                    DateTime started = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

                    src.WebSocketOpened();
                    f.WebSocketOpened();
                    f.WebSocketOpened();
                    origins[2].WebSocketOpened();
                    OriginDrainStatus idleStatus = OriginDrainStatus.FromOrigin(src, origins, endpoints, started);
                    Check.True(idleStatus.DeadlineUtc == null && idleStatus.WebSocketConnections == 3, "not draining: no deadline; WebSockets of the origin and its follower: " + JsonSerializer.Serialize(idleStatus));

                    src.ApplyDrain(true, started, new OriginDrainOptions { DeadlineMs = 2000, CloseWebSockets = true });
                    OriginDrainStatus st = OriginDrainStatus.FromOrigin(src, origins, endpoints, started.AddSeconds(1));
                    Check.Equal(started.AddMilliseconds(2000), st.DeadlineUtc!.Value, "deadline");
                    Check.Equal(started.AddMilliseconds(2000), st.AffinityPinsUntilUtc!.Value, "pins end at the deadline, not the endpoint's 600000");
                    Check.True(OriginDrainStatus.FromOrigin(src, origins, endpoints, started.AddSeconds(3)).Idle, "idle after the deadline (no requests in flight)");

                    plain.Affinity.Cookie.Enabled = false;
                    learned.Affinity.LearnFromResponseHeader = null;
                    Check.True(OriginDrainStatus.FromOrigin(src, origins, endpoints, started).AffinityPinsUntilUtc == null, "no pinning endpoint: no pins even with a deadline");

                    src.WebSocketClosed();
                    f.WebSocketClosed();
                    f.WebSocketClosed();
                    f.WebSocketClosed();
                    Check.Equal(0L, f.WebSocketConnections, "never negative");
                    src.ApplyDrain(false, null);
                    OriginDrainStatus undrained = OriginDrainStatus.FromOrigin(src, origins, endpoints, started);
                    Check.True(undrained.DeadlineUtc == null && src.DrainOptions == null, "undrain clears the options");

                    src.ApplyDrain(true, started, new OriginDrainOptions());
                    Check.True(src.DrainOptions == null && OriginDrainStatus.FromOrigin(src, origins).DeadlineUtc == null, "default options are not kept");
                }),

                Db("PersistRoundTrip", "Drain options round-trip through the database; a drain without them stores NULLs", async db =>
                {
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("p1") { Hostname = "h", Port = 1 });
                    OriginServerConfig read = (await db.Client.OriginServers.GetByIdentifierAsync("p1"))!;
                    Check.True(read.DrainOptions == null, "none by default");
                    read.Draining = true;
                    read.DrainStartedUtc = DateTime.UtcNow;
                    read.DrainOptions = new OriginDrainOptions { DeadlineMs = 2500, CloseWebSockets = true, WebSocketCloseCode = 4002 };
                    await db.Client.OriginServers.UpdateAsync(read);
                    OriginDrainOptions? stored = (await db.Client.OriginServers.GetByIdentifierAsync("p1"))!.DrainOptions;
                    Check.True(stored != null && stored.DeadlineMs == 2500 && stored.CloseWebSockets && stored.WebSocketCloseCode == 4002, "stored: " + JsonSerializer.Serialize(stored));

                    read.DrainOptions = new OriginDrainOptions { CloseWebSockets = true };
                    await db.Client.OriginServers.UpdateAsync(read);
                    stored = (await db.Client.OriginServers.GetByIdentifierAsync("p1"))!.DrainOptions;
                    Check.True(stored != null && stored.DeadlineMs == null && stored.CloseWebSockets && stored.WebSocketCloseCode == 1001, "no deadline stored as NULL");

                    read.DrainOptions = null;
                    await db.Client.OriginServers.UpdateAsync(read);
                    Check.True((await db.Client.OriginServers.GetByIdentifierAsync("p1"))!.DrainOptions == null, "cleared");
                }),

                Db("MigrationAddsDrainOptionColumns", "A database without the 7.2.0 drain option columns gains them once; old rows read without options", async db =>
                {
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("old") { Hostname = "h", Port = 3, Draining = true, DrainStartedUtc = DateTime.UtcNow });
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    await db.ExecuteRawAsync("ALTER TABLE origin_servers DROP COLUMN drain_deadline_ms");
                    await db.ExecuteRawAsync("ALTER TABLE origin_servers DROP COLUMN drain_close_websockets");
                    await db.ExecuteRawAsync("ALTER TABLE origin_servers DROP COLUMN drain_websocket_close_code");

                    IDatabaseDriver driver = db.Lease.CreateDriver();
                    try
                    {
                        await driver.OpenAsync();
                        await driver.InitializeSchemaAsync();
                        await driver.InitializeSchemaAsync();
                        using (Switchboard.Core.Client.SwitchboardClient client = new Switchboard.Core.Client.SwitchboardClient(driver))
                        {
                            OriginServerConfig old = (await client.OriginServers.GetByIdentifierAsync("old"))!;
                            Check.True(old.Draining && old.DrainOptions == null, "old drain kept, no options");
                        }
                    }
                    finally
                    {
                        await driver.CloseAsync();
                        driver.Dispose();
                        TestDatabaseLease.ClearPools();
                    }
                    Check.Equal(3L, await db.CountColumnsAsync("origin_servers", "drain_deadline_ms", "drain_close_websockets", "drain_websocket_close_code"), "columns added once");
                }),

                Db("ReloadAppliesStoredOptions", "Another instance's reload applies the stored options with the drain; a change of options is a configuration change", async db =>
                {
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("r1") { Hostname = "h", Port = 1 });
                    SwitchboardSettings settings = new SwitchboardSettings();
                    using (ConfigurationReloadService reload = new ConfigurationReloadService(settings, db.Client, _Logging))
                    {
                        await reload.ReloadAsync();
                        OriginServerConfig cfg = (await db.Client.OriginServers.GetByIdentifierAsync("r1"))!;
                        cfg.Draining = true;
                        cfg.DrainStartedUtc = DateTime.UtcNow;
                        cfg.DrainOptions = new OriginDrainOptions { DeadlineMs = 2000, CloseWebSockets = true };
                        await db.Client.OriginServers.UpdateAsync(cfg);
                        Check.True(await reload.ReloadAsync(), "drain with options is a change");
                        OriginServer r1 = settings.Origins.Single(o => o.Identifier == "r1");
                        Check.True(r1.IsDraining && r1.DrainDeadlineMs == 2000 && r1.DrainOptions!.CloseWebSockets, "options applied");

                        cfg.DrainOptions = new OriginDrainOptions { DeadlineMs = 3000 };
                        await db.Client.OriginServers.UpdateAsync(cfg);
                        Check.True(await reload.ReloadAsync(), "a change of options is a change");
                        Check.Equal(3000, r1.DrainDeadlineMs!.Value, "new options applied");

                        cfg.Draining = false;
                        cfg.DrainStartedUtc = null;
                        cfg.DrainOptions = null;
                        await db.Client.OriginServers.UpdateAsync(cfg);
                        Check.True(await reload.ReloadAsync(), "undrain is a change");
                        Check.True(!r1.IsDraining && r1.DrainOptions == null, "undrain clears the options");
                    }
                })
            });
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            return new TestSuiteDescriptor(IntId, "7.2 drain deadline: pins, TCP sessions, and WebSockets (" + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(IntId, "DeadlineMovesPinAndClosesTcp",
                    "A 2 s deadline moves a learned pin and closes a TCP session at about 2 s, whatever the endpoints' 600000 ms defaults",
                    executeAsync: DeadlineMovesPinAndClosesTcpAsync),
                new TestCaseDescriptor(IntId, "CloseWebSocketsAtDeadline",
                    "With CloseWebSockets an intercepted connection gets 1001 and a tunnel (on a HealthFrom follower) is closed at the deadline; the status counts them",
                    executeAsync: CloseWebSocketsAtDeadlineAsync),
                new TestCaseDescriptor(IntId, "WebSocketsStayOpenWithoutCloseWebSockets",
                    "Without CloseWebSockets (with or without a deadline) both WebSockets stay open and WaitForIdleAsync keeps waiting (7.1.0)",
                    executeAsync: WebSocketsStayOpenWithoutCloseWebSocketsAsync),
                new TestCaseDescriptor(IntId, "WaitForIdleReturnsAfterWebSocketClose",
                    "WaitForIdleAsync returns once the drain closed the origin's WebSockets at the deadline",
                    executeAsync: WaitForIdleReturnsAfterWebSocketCloseAsync),
                new TestCaseDescriptor(IntId, "SecondInstanceAppliesStoredDeadline",
                    "A second gateway on the same database applies the stored deadline: its TCP session and WebSockets close, and it reports the same DeadlineUtc",
                    executeAsync: SecondInstanceAppliesStoredDeadlineAsync),
                new TestCaseDescriptor(IntId, "UndrainCancelsPendingCloses",
                    "An undrain before the deadline cancels the pending closes of WebSockets and TCP sessions",
                    executeAsync: UndrainCancelsPendingClosesAsync),
                new TestCaseDescriptor(IntId, "ApiBodyAndNoBody",
                    "POST /origins/{id}/drain without a body is the 7.1.0 drain; a body stores the options; invalid bodies are 400; the method checks the same",
                    executeAsync: ApiBodyAndNoBodyAsync),
                new TestCaseDescriptor(IntId, "CloseWebSocketsAtDrainTimeoutOnStop",
                    "With Shutdown.CloseWebSocketsAtDrainTimeout, StopAsync closes a tunnel still open when the drain timeout ends; without it the tunnel outlives StopAsync (7.1.0)",
                    executeAsync: CloseWebSocketsAtDrainTimeoutOnStopAsync)
            });
        }

        private static async Task DeadlineMovesPinAndClosesTcpAsync(CancellationToken ct)
        {
            using (Rig rig = await Rig.StartAsync(null, null, ct).ConfigureAwait(false))
            {
                ProxyHarness h = rig.Harness;
                foreach (OriginHost o in h.Origins) o.ExtraResponseHeaders[SessionHeader] = "sess-" + o.ServerName;
                Resp init = await Send(h, "POST", "/api/users", "{}").ConfigureAwait(false);
                foreach (OriginHost o in h.Origins) o.ExtraResponseHeaders.TryRemove(SessionHeader, out _);
                string issuer = init.Header("x-sb-origin-id")!;
                string session = init.Header(SessionHeader)!;
                string other = h.Origins.Single(o => o.ServerName != issuer).ServerName;

                using (Socket tcp = await rig.ConnectTcpAsync(ct).ConfigureAwait(false))
                {
                    await RoundTripAsync(tcp, new byte[] { 1, 2 }, ct).ConfigureAwait(false);

                    OriginDrainOptions options = new OriginDrainOptions { DeadlineMs = 2000 };
                    Stopwatch sw = Stopwatch.StartNew();
                    OriginDrainStatus pinStatus = await rig.Daemon.Origins.DrainAsync(issuer, options, ct).ConfigureAwait(false);
                    OriginDrainStatus tcpStatus = await rig.Daemon.Origins.DrainAsync("tcp-a", options, ct).ConfigureAwait(false);
                    Check.True(pinStatus.DeadlineUtc.HasValue && pinStatus.DeadlineUtc == pinStatus.DrainStartedUtc!.Value.AddMilliseconds(2000), "deadline reported: " + JsonSerializer.Serialize(pinStatus));
                    Check.Equal(pinStatus.DeadlineUtc, pinStatus.AffinityPinsUntilUtc, "pins end at the deadline");
                    Check.True(tcpStatus.DeadlineUtc.HasValue && tcpStatus.TcpConnections == 1 && !tcpStatus.Idle, "tcp status: " + JsonSerializer.Serialize(tcpStatus));

                    // Before the deadline: the pin holds and the session is open.
                    Check.Equal(issuer, (await Send(h, "GET", "/api/users", null, SessionHeader, session).ConfigureAwait(false)).Header("x-sb-origin-id"), "pinned call before the deadline");
                    await RoundTripAsync(tcp, new byte[] { 3 }, ct).ConfigureAwait(false);

                    Check.True(await IsClosedAsync(tcp, TimeSpan.FromSeconds(15)).ConfigureAwait(false), "TCP session closed by the deadline");
                    long closedAtMs = sw.ElapsedMilliseconds;
                    Check.True(closedAtMs >= 1500, "TCP session closed at about 2 s, not before (" + closedAtMs + " ms)");

                    string moved = (await Send(h, "GET", "/api/users", null, SessionHeader, session).ConfigureAwait(false)).Header("x-sb-origin-id")!;
                    Check.Equal(other, moved, "the pin moved after the deadline, not after the endpoint's 600000 ms");
                    Check.True(sw.ElapsedMilliseconds < 60000, "well before the endpoint defaults");
                }

                await WaitFor(() => rig.Daemon.Origins.List().Single(o => o.Identifier == "tcp-a").Drain.Idle, "TCP origin idle").ConfigureAwait(false);
                OriginStatus pinOrigin = rig.Daemon.Origins.List().Single(o => o.Identifier == issuer);
                Check.True(pinOrigin.Drain.Idle, "pinned origin idle after the deadline: " + JsonSerializer.Serialize(pinOrigin.Drain));
            }
        }

        private static async Task CloseWebSocketsAtDeadlineAsync(CancellationToken ct)
        {
            using (Rig rig = await Rig.StartAsync(null, null, ct).ConfigureAwait(false))
            using (ClientWebSocket tunnel = await rig.ConnectWsAsync("/ws/echo", ct).ConfigureAwait(false))
            using (ClientWebSocket intercepted = await rig.ConnectWsAsync("/wsi/echo", ct).ConfigureAwait(false))
            {
                await EchoAsync(tunnel, "t1", ct).ConfigureAwait(false);
                await EchoAsync(intercepted, "i1", ct).ConfigureAwait(false);
                OriginDrainStatus before = (await rig.Daemon.Origins.GetDrainStatusAsync("ws-a", ct).ConfigureAwait(false))!;
                Check.Equal(2L, before.WebSocketConnections, "the origin and its follower carry two WebSockets: " + JsonSerializer.Serialize(before));
                Check.Equal(1L, (await rig.Daemon.Origins.GetDrainStatusAsync("ws-f", ct).ConfigureAwait(false))!.WebSocketConnections, "the follower's own count");

                Stopwatch sw = Stopwatch.StartNew();
                OriginDrainStatus drained = await rig.Daemon.Origins.DrainAsync("ws-a", new OriginDrainOptions { DeadlineMs = 2000, CloseWebSockets = true }, ct).ConfigureAwait(false);
                Check.True(drained.Draining && drained.DeadlineUtc.HasValue && drained.WebSocketConnections == 2 && !drained.Idle, "draining: " + JsonSerializer.Serialize(drained));

                // Still open before the deadline.
                await EchoAsync(tunnel, "t2", ct).ConfigureAwait(false);
                await EchoAsync(intercepted, "i2", ct).ConfigureAwait(false);

                Task<string> interceptedEnd = ReadEndAsync(intercepted, TimeSpan.FromSeconds(15));
                Task<string> tunnelEnd = ReadEndAsync(tunnel, TimeSpan.FromSeconds(15));
                string interceptedResult = await interceptedEnd.ConfigureAwait(false);
                long interceptedAt = sw.ElapsedMilliseconds;
                Check.Equal("close 1001", interceptedResult, "intercepted connection gets 1001");
                Check.True(interceptedAt >= 1500, "closed at about the deadline (" + interceptedAt + " ms)");
                string tunnelResult = await tunnelEnd.ConfigureAwait(false);
                Check.True(tunnelResult != "open", "the tunnel on the follower is closed: " + tunnelResult);

                await WaitFor(() => rig.Daemon.Origins.List().Single(o => o.Identifier == "ws-a").Drain.WebSocketConnections == 0, "no WebSocket left").ConfigureAwait(false);
                Check.True(rig.Daemon.Origins.List().Single(o => o.Identifier == "ws-a").Drain.Idle, "idle once closed");
            }
        }

        private static async Task WebSocketsStayOpenWithoutCloseWebSocketsAsync(CancellationToken ct)
        {
            using (Rig rig = await Rig.StartAsync(null, null, ct).ConfigureAwait(false))
            using (ClientWebSocket tunnel = await rig.ConnectWsAsync("/ws/echo", ct).ConfigureAwait(false))
            using (ClientWebSocket intercepted = await rig.ConnectWsAsync("/wsi/echo", ct).ConfigureAwait(false))
            {
                // A deadline without CloseWebSockets: WebSockets run on (pins and TCP sessions would still end).
                await rig.Daemon.Origins.DrainAsync("ws-a", new OriginDrainOptions { DeadlineMs = 500 }, ct).ConfigureAwait(false);
                await Task.Delay(2000, ct).ConfigureAwait(false);
                await EchoAsync(tunnel, "t1", ct).ConfigureAwait(false);
                await EchoAsync(intercepted, "i1", ct).ConfigureAwait(false);

                using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    limit.CancelAfter(1500);
                    await Check.ThrowsAsync<OperationCanceledException>(() => rig.Daemon.Origins.WaitForIdleAsync("ws-a", limit.Token), "WaitForIdleAsync keeps waiting while WebSockets are open");
                }

                // The 7.1.0 drain (no options) leaves them open too.
                await rig.Daemon.Origins.UndrainAsync("ws-a", ct).ConfigureAwait(false);
                await rig.Daemon.Origins.DrainAsync("ws-a", ct).ConfigureAwait(false);
                Check.True(rig.Settings.Origins.Single(o => o.Identifier == "ws-a").DrainOptions == null, "no options kept");
                await Task.Delay(1500, ct).ConfigureAwait(false);
                await EchoAsync(tunnel, "t2", ct).ConfigureAwait(false);
                await EchoAsync(intercepted, "i2", ct).ConfigureAwait(false);
                Check.Equal(2L, (await rig.Daemon.Origins.GetDrainStatusAsync("ws-a", ct).ConfigureAwait(false))!.WebSocketConnections, "both still open");
            }
        }

        private static async Task WaitForIdleReturnsAfterWebSocketCloseAsync(CancellationToken ct)
        {
            using (Rig rig = await Rig.StartAsync(null, null, ct).ConfigureAwait(false))
            using (ClientWebSocket tunnel = await rig.ConnectWsAsync("/ws/echo", ct).ConfigureAwait(false))
            using (ClientWebSocket intercepted = await rig.ConnectWsAsync("/wsi/echo", ct).ConfigureAwait(false))
            {
                await EchoAsync(tunnel, "t1", ct).ConfigureAwait(false);
                await EchoAsync(intercepted, "i1", ct).ConfigureAwait(false);
                Task<string> interceptedEnd = ReadEndAsync(intercepted, TimeSpan.FromSeconds(20));
                Task<string> tunnelEnd = ReadEndAsync(tunnel, TimeSpan.FromSeconds(20));

                Stopwatch sw = Stopwatch.StartNew();
                await rig.Daemon.Origins.DrainAsync("ws-a", new OriginDrainOptions { DeadlineMs = 1500, CloseWebSockets = true, WebSocketCloseCode = 4000 }, ct).ConfigureAwait(false);
                using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    limit.CancelAfter(TimeSpan.FromSeconds(20));
                    OriginDrainStatus idle = await rig.Daemon.Origins.WaitForIdleAsync("ws-a", limit.Token).ConfigureAwait(false);
                    Check.True(idle.Idle && idle.WebSocketConnections == 0 && idle.InFlightRequests == 0, "idle: " + JsonSerializer.Serialize(idle));
                }
                Check.True(sw.ElapsedMilliseconds >= 1200, "returned only after the deadline (" + sw.ElapsedMilliseconds + " ms)");
                Check.Equal("close 4000", await interceptedEnd.ConfigureAwait(false), "the configured close code");
                Check.True(await tunnelEnd.ConfigureAwait(false) != "open", "tunnel closed");
            }
        }

        private static async Task SecondInstanceAppliesStoredDeadlineAsync(CancellationToken ct)
        {
            using (Rig a = await Rig.StartAsync(null, null, ct).ConfigureAwait(false))
            using (Rig b = await Rig.StartAsync(a, null, ct).ConfigureAwait(false))
            using (Socket tcp = await b.ConnectTcpAsync(ct).ConfigureAwait(false))
            using (ClientWebSocket tunnel = await b.ConnectWsAsync("/ws/echo", ct).ConfigureAwait(false))
            using (ClientWebSocket intercepted = await b.ConnectWsAsync("/wsi/echo", ct).ConfigureAwait(false))
            {
                await RoundTripAsync(tcp, new byte[] { 9 }, ct).ConfigureAwait(false);
                await EchoAsync(tunnel, "t1", ct).ConfigureAwait(false);
                await EchoAsync(intercepted, "i1", ct).ConfigureAwait(false);
                Task<string> interceptedEnd = ReadEndAsync(intercepted, TimeSpan.FromSeconds(40));
                Task<string> tunnelEnd = ReadEndAsync(tunnel, TimeSpan.FromSeconds(40));

                string body = "{\"DeadlineMs\":2000,\"CloseWebSockets\":true}";
                Resp ws = await Mgmt(a.Harness, "POST", "/origins/ws-a/drain", body).ConfigureAwait(false);
                Resp tcpDrain = await Mgmt(a.Harness, "POST", "/origins/tcp-a/drain", body).ConfigureAwait(false);
                Check.Equal(200, ws.Status, "drain through the first gateway: " + ws.Body);
                Check.Equal(200, tcpDrain.Status, "drain through the first gateway: " + tcpDrain.Body);
                DateTime deadline = JsonSerializer.Deserialize<OriginDrainStatus>(ws.Body, _Json)!.DeadlineUtc!.Value;

                await WaitFor(() => b.Settings.Origins.Single(o => o.Identifier == "ws-a").IsDraining && b.Settings.Origins.Single(o => o.Identifier == "tcp-a").IsDraining, "second gateway applied the drains").ConfigureAwait(false);
                OriginDrainStatus onB = (await b.Daemon.Origins.GetDrainStatusAsync("ws-a", ct).ConfigureAwait(false))!;
                Check.True(onB.DeadlineUtc.HasValue && Math.Abs((onB.DeadlineUtc.Value - deadline).TotalMilliseconds) < 1000, "same deadline on the second gateway: " + onB.DeadlineUtc + " vs " + deadline);

                Check.True(await IsClosedAsync(tcp, TimeSpan.FromSeconds(40)).ConfigureAwait(false), "the second gateway's TCP session closed (its endpoint default is 600000 ms)");
                Check.True(DateTime.UtcNow >= deadline.AddMilliseconds(-500), "not before the stored deadline");
                Check.Equal("close 1001", await interceptedEnd.ConfigureAwait(false), "the second gateway's intercepted connection gets 1001");
                Check.True(await tunnelEnd.ConfigureAwait(false) != "open", "the second gateway's tunnel is closed");
            }
        }

        private static async Task UndrainCancelsPendingClosesAsync(CancellationToken ct)
        {
            using (Rig rig = await Rig.StartAsync(null, null, ct).ConfigureAwait(false))
            using (Socket tcp = await rig.ConnectTcpAsync(ct).ConfigureAwait(false))
            using (ClientWebSocket tunnel = await rig.ConnectWsAsync("/ws/echo", ct).ConfigureAwait(false))
            using (ClientWebSocket intercepted = await rig.ConnectWsAsync("/wsi/echo", ct).ConfigureAwait(false))
            {
                await RoundTripAsync(tcp, new byte[] { 1 }, ct).ConfigureAwait(false);
                await EchoAsync(tunnel, "t1", ct).ConfigureAwait(false);
                await EchoAsync(intercepted, "i1", ct).ConfigureAwait(false);

                OriginDrainOptions options = new OriginDrainOptions { DeadlineMs = 3000, CloseWebSockets = true };
                await rig.Daemon.Origins.DrainAsync("ws-a", options, ct).ConfigureAwait(false);
                await rig.Daemon.Origins.DrainAsync("tcp-a", options, ct).ConfigureAwait(false);
                await WaitFor(() => rig.Daemon.TcpProxy!.DrainingForEndpoint("tcp-ep") == 1, "TCP session draining").ConfigureAwait(false);
                await Task.Delay(800, ct).ConfigureAwait(false);
                await rig.Daemon.Origins.UndrainAsync("ws-a", ct).ConfigureAwait(false);
                await rig.Daemon.Origins.UndrainAsync("tcp-a", ct).ConfigureAwait(false);
                await WaitFor(() => rig.Daemon.TcpProxy!.DrainingForEndpoint("tcp-ep") == 0, "TCP drain cancelled").ConfigureAwait(false);

                await Task.Delay(4000, ct).ConfigureAwait(false);
                await RoundTripAsync(tcp, new byte[] { 2 }, ct).ConfigureAwait(false);
                await EchoAsync(tunnel, "t2", ct).ConfigureAwait(false);
                await EchoAsync(intercepted, "i2", ct).ConfigureAwait(false);
                Check.Equal(2L, rig.Daemon.Origins.List().Single(o => o.Identifier == "ws-a").Drain.WebSocketConnections, "both WebSockets open past the cancelled deadline");
                Check.Equal(1L, rig.Daemon.Origins.List().Single(o => o.Identifier == "tcp-a").Drain.TcpConnections, "TCP session open past the cancelled deadline");
            }
        }

        private static async Task ApiBodyAndNoBodyAsync(CancellationToken ct)
        {
            using (Rig rig = await Rig.StartAsync(null, null, ct).ConfigureAwait(false))
            {
                ProxyHarness h = rig.Harness;
                SwitchboardDaemon d = rig.Daemon;

                Resp plain = await Mgmt(h, "POST", "/origins/o1/drain", null).ConfigureAwait(false);
                Check.Equal(200, plain.Status, "no body: " + plain.Body);
                OriginDrainStatus plainStatus = JsonSerializer.Deserialize<OriginDrainStatus>(plain.Body, _Json)!;
                Check.True(plainStatus.Draining && plainStatus.DeadlineUtc == null, "no deadline: " + plain.Body);
                Check.True((await d.Client.OriginServers.GetByIdentifierAsync("o1", ct).ConfigureAwait(false))!.DrainOptions == null, "nothing stored");
                Check.Contains(plain.Body, "\"WebSocketConnections\"", "WebSocketConnections reported");

                // Draining a draining origin changes nothing, options included.
                Check.Equal(200, (await Mgmt(h, "POST", "/origins/o1/drain", "{\"DeadlineMs\":1000}").ConfigureAwait(false)).Status, "drain again");
                Check.True((await d.Client.OriginServers.GetByIdentifierAsync("o1", ct).ConfigureAwait(false))!.DrainOptions == null, "options not added to a running drain");
                Check.Equal(200, (await Mgmt(h, "POST", "/origins/o1/undrain", null).ConfigureAwait(false)).Status, "undrain");

                Resp withBody = await Mgmt(h, "POST", "/origins/o1/drain", "{\"DeadlineMs\":5000,\"CloseWebSockets\":true,\"WebSocketCloseCode\":4000}").ConfigureAwait(false);
                Check.Equal(200, withBody.Status, "body: " + withBody.Body);
                OriginDrainStatus st = JsonSerializer.Deserialize<OriginDrainStatus>(withBody.Body, _Json)!;
                Check.Equal(st.DrainStartedUtc!.Value.AddMilliseconds(5000), st.DeadlineUtc!.Value, "deadline from the body");
                OriginServerConfig stored = (await d.Client.OriginServers.GetByIdentifierAsync("o1", ct).ConfigureAwait(false))!;
                Check.True(stored.DrainOptions != null && stored.DrainOptions.DeadlineMs == 5000 && stored.DrainOptions.CloseWebSockets && stored.DrainOptions.WebSocketCloseCode == 4000, "stored with the drain");
                Resp config = await Mgmt(h, "GET", "/origins/o1", null).ConfigureAwait(false);
                Check.Contains(config.Body, "\"DrainOptions\"", "the origin record shows the drain's options");
                Resp get = await Mgmt(h, "GET", "/origins/o1/drain", null).ConfigureAwait(false);
                Check.Equal(st.DeadlineUtc, JsonSerializer.Deserialize<OriginDrainStatus>(get.Body, _Json)!.DeadlineUtc, "GET reports the deadline");

                // Create ignores DrainOptions in its body; an update keeps the drain's options (o1 comes from the settings, so
                // this uses an origin created through the API).
                Resp created = await Mgmt(h, "POST", "/origins", "{\"Identifier\":\"api-o\",\"Name\":\"api-o\",\"Hostname\":\"127.0.0.1\",\"Port\":9,\"DrainOptions\":{\"DeadlineMs\":7}}").ConfigureAwait(false);
                Check.Equal(201, created.Status, "create: " + created.Body);
                Check.True((await d.Client.OriginServers.GetByIdentifierAsync("api-o", ct).ConfigureAwait(false))!.DrainOptions == null, "create ignores DrainOptions");
                Check.Equal(200, (await Mgmt(h, "POST", "/origins/api-o/drain", "{\"DeadlineMs\":4000}").ConfigureAwait(false)).Status, "drain api-o");
                OriginServerConfig apiOrigin = (await d.Client.OriginServers.GetByIdentifierAsync("api-o", ct).ConfigureAwait(false))!;
                apiOrigin.Name = "renamed";
                apiOrigin.DrainOptions = new OriginDrainOptions { DeadlineMs = 1 };
                Resp updated = await Mgmt(h, "PUT", "/origins/api-o", JsonSerializer.Serialize(apiOrigin)).ConfigureAwait(false);
                Check.Equal(200, updated.Status, "update: " + updated.Body);
                OriginServerConfig afterUpdate = (await d.Client.OriginServers.GetByIdentifierAsync("api-o", ct).ConfigureAwait(false))!;
                Check.True(afterUpdate.Name == "renamed" && afterUpdate.DrainOptions?.DeadlineMs == 4000, "update keeps the stored options");

                Check.Equal(200, (await Mgmt(h, "POST", "/origins/o1/undrain", null).ConfigureAwait(false)).Status, "undrain");
                Check.True((await d.Client.OriginServers.GetByIdentifierAsync("o1", ct).ConfigureAwait(false))!.DrainOptions == null, "undrain clears the options");

                Resp clamped = await Mgmt(h, "POST", "/origins/o1/drain", "{\"DeadlineMs\":99999999}").ConfigureAwait(false);
                Check.Equal(200, clamped.Status, "clamped");
                Check.Equal(3600000, (await d.Client.OriginServers.GetByIdentifierAsync("o1", ct).ConfigureAwait(false))!.DrainOptions!.DeadlineMs!.Value, "deadline clamped to 3600000");
                Check.Equal(200, (await Mgmt(h, "POST", "/origins/o1/undrain", null).ConfigureAwait(false)).Status, "undrain");

                Resp badCode = await Mgmt(h, "POST", "/origins/o1/drain", "{\"CloseWebSockets\":true,\"WebSocketCloseCode\":1005}").ConfigureAwait(false);
                Check.Equal(400, badCode.Status, "a code a close frame cannot carry: " + badCode.Body);
                Check.Contains(badCode.Body, "WebSocketCloseCode", "the message names the member");
                Check.Equal(400, (await Mgmt(h, "POST", "/origins/o1/drain", "not json").ConfigureAwait(false)).Status, "not JSON");
                Check.False(h.Settings.Origins.Single(o => o.Identifier == "o1").IsDraining, "a rejected body drains nothing");

                Resp empty = await Mgmt(h, "POST", "/origins/o1/drain", "{}").ConfigureAwait(false);
                Check.Equal(200, empty.Status, "an empty object is the default drain");
                Check.True((await d.Client.OriginServers.GetByIdentifierAsync("o1", ct).ConfigureAwait(false))!.DrainOptions == null, "default options store nothing");
                await d.Origins.UndrainAsync("o1", ct).ConfigureAwait(false);

                await Check.ThrowsAsync<ArgumentNullException>(() => d.Origins.DrainAsync("o1", (OriginDrainOptions)null!, ct), "null options");
                await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => d.Origins.DrainAsync("o1", new OriginDrainOptions { WebSocketCloseCode = 2000 }, ct), "method rejects the code");
                await Check.ThrowsAsync<KeyNotFoundException>(() => d.Origins.DrainAsync("ghost", new OriginDrainOptions(), ct), "unknown origin");
                Check.False(h.Settings.Origins.Single(o => o.Identifier == "o1").IsDraining, "nothing drained");

                Resp doc = await Send(h, "GET", Base + "/openapi.json", null).ConfigureAwait(false);
                Check.Contains(doc.Body, "OriginDrainOptions", "the OpenAPI document describes the body");
                Check.Contains(doc.Body, "DeadlineUtc", "and the status member");
            }
        }

        private static async Task CloseWebSocketsAtDrainTimeoutOnStopAsync(CancellationToken ct)
        {
            using (Rig rig = await Rig.StartAsync(null, s =>
            {
                s.Shutdown.DrainTimeoutMs = 1000;
                s.Shutdown.ReadinessGraceMs = 0;
                s.Shutdown.CloseWebSocketsAtDrainTimeout = true;
            }, ct).ConfigureAwait(false))
            using (ClientWebSocket tunnel = await rig.ConnectWsAsync("/ws/echo", ct).ConfigureAwait(false))
            {
                await EchoAsync(tunnel, "t1", ct).ConfigureAwait(false);
                Task<string> tunnelEnd = ReadEndAsync(tunnel, TimeSpan.FromSeconds(20));
                Stopwatch sw = Stopwatch.StartNew();
                await rig.Daemon.StopAsync(ct).ConfigureAwait(false);
                long stopMs = sw.ElapsedMilliseconds;
                string end = await tunnelEnd.ConfigureAwait(false);
                Check.True(end != "open", "the tunnel was closed at the drain timeout: " + end);
                Check.True(stopMs < 1000 + ShutdownSettings.WebSocketCloseGraceMs + 4000, "StopAsync returned after the drain timeout and the close grace (" + stopMs + " ms)");
            }

            // Without the flag (7.1.0) the tunnel outlives StopAsync; it ends only when the daemon is disposed.
            using (Rig rig = await Rig.StartAsync(null, s =>
            {
                s.Shutdown.DrainTimeoutMs = 1000;
                s.Shutdown.ReadinessGraceMs = 0;
            }, ct).ConfigureAwait(false))
            using (ClientWebSocket tunnel = await rig.ConnectWsAsync("/ws/echo", ct).ConfigureAwait(false))
            {
                await EchoAsync(tunnel, "t1", ct).ConfigureAwait(false);
                await rig.Daemon.StopAsync(ct).ConfigureAwait(false);
                Check.Equal("open", await ReadEndAsync(tunnel, TimeSpan.FromSeconds(2)).ConfigureAwait(false), "flag off: the tunnel is not closed by StopAsync");
            }
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor Sync(string caseId, string displayName, Action body)
        {
            return new TestCaseDescriptor(UnitId, caseId, displayName, ct =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private static TestCaseDescriptor Db(string caseId, string displayName, Func<TempDatabase, Task> body)
        {
            return new TestCaseDescriptor(UnitId, caseId, displayName, async ct =>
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

        private static ApiEndpoint Endpoint(string id, params string[] origins)
        {
            return new ApiEndpoint { Identifier = id, OriginServers = origins.ToList(), LoadBalancing = LoadBalancingMode.RoundRobin };
        }

        private static RequestFacts Facts(string clientIp)
        {
            return new RequestFacts { ClientIp = clientIp, PeerIp = clientIp, Headers = new System.Collections.Specialized.NameValueCollection(StringComparer.OrdinalIgnoreCase) };
        }

        private static LoggingModule CreateQuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        private static async Task WaitFor(Func<bool> condition, string what, int timeoutSeconds = 30)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        private static async Task EchoAsync(ClientWebSocket ws, string text, CancellationToken ct)
        {
            await V6WebSocketIntegrationSuites.SendTextAsync(ws, text, ct).ConfigureAwait(false);
            V6WebSocketIntegrationSuites.WsMessage reply = await V6WebSocketIntegrationSuites.ReceiveAsync(ws, ct).ConfigureAwait(false);
            Check.Equal(text, reply.Text, "echo");
        }

        // Reads until the connection ends: "close <code>" for a close frame, "aborted" for a connection that ended without
        // one, "open" when nothing ended within the timeout.
        private static async Task<string> ReadEndAsync(ClientWebSocket ws, TimeSpan timeout)
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(timeout))
            {
                byte[] buffer = new byte[4096];
                try
                {
                    while (true)
                    {
                        WebSocketReceiveResult r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token).ConfigureAwait(false);
                        if (r.MessageType == WebSocketMessageType.Close)
                        {
                            // Answer the close as a well-behaved client does, so the gateway's close handshake finishes.
                            try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token).ConfigureAwait(false); } catch (Exception) { }
                            return "close " + (int)(r.CloseStatus ?? 0);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // Cancelling the receive aborts the client socket itself, so this is "nothing ended in time".
                    return "open";
                }
                catch (WebSocketException)
                {
                    return "aborted";
                }
                catch (System.IO.IOException)
                {
                    return "aborted";
                }
            }
        }

        private static async Task RoundTripAsync(Socket s, byte[] data, CancellationToken token)
        {
            int sent = 0;
            while (sent < data.Length) sent += await s.SendAsync(new ArraySegment<byte>(data, sent, data.Length - sent), SocketFlags.None, token).ConfigureAwait(false);
            byte[] back = new byte[data.Length];
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                int got = await TcpTestOrigin.ReadAtMostAsync(s, back, back.Length, cts.Token).ConfigureAwait(false);
                if (got != data.Length) throw new InvalidOperationException("connection closed after " + got + " of " + data.Length + " bytes");
            }
            if (!back.SequenceEqual(data)) throw new InvalidOperationException("echo differs");
        }

        // True when the peer closed (end of stream or reset) within the timeout.
        private static async Task<bool> IsClosedAsync(Socket s, TimeSpan timeout)
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(timeout))
            {
                byte[] buffer = new byte[4096];
                try
                {
                    while (true)
                    {
                        int n = await s.ReceiveAsync(buffer, SocketFlags.None, cts.Token).ConfigureAwait(false);
                        if (n == 0) return true;
                    }
                }
                catch (SocketException)
                {
                    return true;
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
        }

        private static Task<Resp> Mgmt(ProxyHarness h, string method, string path, string? body)
        {
            return Send(h, method, Base + path, body, "Authorization", "Bearer " + AdminToken);
        }

        private static async Task<Resp> Send(ProxyHarness h, string method, string path, string? body, params string[] headers)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.UrlForPath(path)))
            {
                for (int i = 0; i + 1 < headers.Length; i += 2)
                    req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    Resp ret = new Resp();
                    ret.Status = (int)resp.StatusCode;
                    ret.Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Headers)
                        ret.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                    return ret;
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Resp
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? value) ? value : null;
            }
        }

        // One gateway with: HTTP origins o1 and o2 behind endpoint "aff" (learned affinity, Affinity.DrainTimeoutMs
        // 600000); a WebSocket origin ws-a and its HealthFrom follower ws-f (the same host), with an intercepted endpoint
        // on ws-a (/wsi/...) and a tunnel endpoint on ws-f (/ws/...); and a TCP origin tcp-a behind TCP endpoint tcp-ep
        // (DrainTimeoutMs 600000) on its own listener. A second rig shares the first one's database and origin hosts.
        private sealed class Rig : IDisposable
        {
            public ProxyHarness Harness = null!;
            public V6WebSocketOriginHost Ws = null!;
            public TcpTestOrigin Tcp = null!;
            public int TcpPort;
            private bool _OwnsOrigins;

            public SwitchboardDaemon Daemon => Harness.Daemon!;

            public SwitchboardSettings Settings => Harness.Settings;

            public static async Task<Rig> StartAsync(Rig? shareWith, Action<SwitchboardSettings>? configure, CancellationToken ct)
            {
                Rig rig = new Rig();
                try
                {
                    rig._OwnsOrigins = shareWith == null;
                    if (shareWith == null)
                    {
                        rig.Ws = new V6WebSocketOriginHost("ws-a");
                        rig.Ws.Start();
                        rig.Tcp = new TcpTestOrigin();
                    }
                    else
                    {
                        rig.Ws = shareWith.Ws;
                        rig.Tcp = shareWith.Tcp;
                    }
                    rig.TcpPort = TestPorts.Next();

                    rig.Harness = new ProxyHarness(V6IntKit.Names(2), enableManagement: shareWith == null, waitForHealthy: false, database: shareWith?.Harness.Database, configure: settings =>
                    {
                        ApiEndpoint aff = V6IntKit.Endpoint("aff", "o1", "/api/users");
                        V6IntKit.Routes(aff, "POST", "/api/users");
                        aff.OriginServers = settings.Origins.Select(o => o.Identifier).ToList();
                        aff.Affinity.LearnFromResponseHeader = SessionHeader;
                        aff.Affinity.DrainTimeoutMs = LongEndpointDrainMs;
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(aff);
                        for (int i = 0; i < settings.Origins.Count; i++)
                        {
                            OriginServer o = settings.Origins[i];
                            o.HealthyThreshold = 1;
                            o.UnhealthyThreshold = 1;
                            o.MaxFailures = 0;
                            if (shareWith != null) o.Port = shareWith.Settings.Origins[i].Port;
                        }

                        OriginServer wsA = V6WebSocketIntegrationSuites.BuildOrigin(rig.Ws);
                        wsA.HealthyThreshold = 1;
                        OriginServer wsF = V6WebSocketIntegrationSuites.BuildOrigin(rig.Ws);
                        wsF.Identifier = "ws-f";
                        wsF.Name = "ws-f";
                        wsF.HealthFrom = "ws-a";
                        settings.Origins.Add(wsA);
                        settings.Origins.Add(wsF);
                        settings.Endpoints.Add(WsEndpoint("ws-int", "/wsi/{*rest}", "ws-a", InterceptorKey));
                        settings.Endpoints.Add(WsEndpoint("ws-tunnel", "/ws/{*rest}", "ws-f", null));

                        settings.Listeners.Tcp.Add(new TcpListenerSettings { Id = TcpListenerId, IpAddress = "127.0.0.1", Port = rig.TcpPort });
                        settings.Origins.Add(new OriginServer
                        {
                            Identifier = "tcp-a",
                            Name = "tcp-a",
                            Hostname = rig.Tcp.Address.ToString(),
                            Port = rig.Tcp.Port,
                            Type = OriginTypeEnum.Tcp,
                            HealthCheckIntervalMs = 1000,
                            HealthyThreshold = 1,
                            UnhealthyThreshold = 1
                        });
                        settings.TcpEndpoints.Add(new TcpEndpoint
                        {
                            Identifier = "tcp-ep",
                            Name = "tcp-ep",
                            Listener = TcpListenerId,
                            OriginServers = new List<string> { "tcp-a" },
                            DrainTimeoutMs = LongEndpointDrainMs
                        });

                        configure?.Invoke(settings);
                    }, beforeStart: daemon =>
                    {
                        daemon.Callbacks.WebSocketInterceptors[InterceptorKey] = new PassThroughFactory();
                        return Task.CompletedTask;
                    });

                    await rig.Harness.StartAsync(ct).ConfigureAwait(false);
                    await WaitFor(() => rig.Settings.Origins.Where(o => String.IsNullOrEmpty(o.HealthFrom)).All(o => o.Healthy), "origins healthy").ConfigureAwait(false);
                    return rig;
                }
                catch
                {
                    rig.Dispose();
                    throw;
                }
            }

            public async Task<Socket> ConnectTcpAsync(CancellationToken ct)
            {
                Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, TcpPort), ct).ConfigureAwait(false);
                return socket;
            }

            public async Task<ClientWebSocket> ConnectWsAsync(string path, CancellationToken ct)
            {
                ClientWebSocket ws = new ClientWebSocket();
                try
                {
                    using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(15));
                        await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + Harness.ProxyPort + path), cts.Token).ConfigureAwait(false);
                    }
                    return ws;
                }
                catch
                {
                    ws.Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                Harness?.Dispose();
                if (_OwnsOrigins)
                {
                    Ws?.Dispose();
                    Tcp?.Dispose();
                }
            }

            private static ApiEndpoint WsEndpoint(string id, string route, string origin, string? interceptor)
            {
                ApiEndpoint ep = V6IntKit.Endpoint(id, origin, route);
                ep.Affinity.DrainTimeoutMs = LongEndpointDrainMs;
                if (interceptor != null) ep.Hooks.WebSocketInterceptor = interceptor;
                return ep;
            }
        }

        private sealed class PassThroughFactory : IWebSocketInterceptorFactory
        {
            public IWebSocketInterceptor Create(WebSocketInterceptorContext context)
            {
                return new PassThrough();
            }
        }

        private sealed class PassThrough : IWebSocketInterceptor
        {
            public Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token)
            {
                return Task.FromResult(WebSocketVerdict.Forward());
            }

            public Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token)
            {
                return Task.FromResult(WebSocketVerdict.Forward());
            }
        }

        #endregion
    }
}
