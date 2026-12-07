namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using Microsoft.Data.Sqlite;
    using Switchboard.Core;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 item O3: origin draining through the API. The unit suite covers drain state on the model, HealthFrom
    /// followers, selection (including the Q4 affinity rules), persistence and migration, two configuration reload
    /// services sharing one database, the drain status counts, and the <c>switchboard_origin_draining</c> gauge. The
    /// integration suite drains through the management API under traffic.
    /// </summary>
    public static class V7DrainSuites
    {
        #region Private-Members

        private const string UnitSuiteId = "V7Unit_Drain";
        private const string IntegrationSuiteId = "V7Int_Drain";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";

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
                Sync("ModelDrainState", "An origin starts undrained; draining keeps the first start time; undraining clears it", () =>
                {
                    OriginServer o = Origin("o");
                    Check.False(o.Draining || o.IsDraining, "not draining");
                    Check.True(o.DrainStartedUtc == null && o.DrainSource == null, "no start, no source");
                    DateTime started = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
                    Check.True(o.ApplyDrain(true, started), "changed");
                    Check.True(o.Draining && o.IsDraining && ReferenceEquals(o, o.DrainSource), "draining itself");
                    Check.Equal(started, o.DrainStartedUtc!.Value, "start time");
                    Check.False(o.ApplyDrain(true, null), "draining again is no change");
                    Check.Equal(started, o.DrainStartedUtc!.Value, "start time kept");
                    Check.True(o.ApplyDrain(false, null), "undrained");
                    Check.True(!o.IsDraining && o.DrainStartedUtc == null, "cleared");
                    string json = JsonSerializer.Serialize(o);
                    Check.False(json.Contains("Draining"), "runtime drain state is not written to the settings file");
                }),

                Sync("FollowersDrainWithSource", "A HealthFrom follower drains with its source; draining a follower leaves the source alone", () =>
                {
                    OriginServer src = Origin("src");
                    OriginServer f = Origin("f");
                    f.HealthFrom = "src";
                    OriginStateResolver.Resolve(new List<OriginServer> { src, f });
                    src.ApplyDrain(true, null);
                    Check.True(f.IsDraining, "follower draining");
                    Check.False(f.Draining, "not drained directly");
                    Check.True(ReferenceEquals(src, f.DrainSource), "source named");
                    src.ApplyDrain(false, null);
                    f.ApplyDrain(true, null);
                    Check.True(f.IsDraining && !src.IsDraining, "follower alone");
                }),

                Sync("SelectionSkipsDraining", "Selection never picks a draining origin and picks it again after undrain", () =>
                {
                    List<OriginServer> origins = new List<OriginServer> { Healthy("a"), Healthy("b") };
                    ApiEndpoint ep = Endpoint("ep", "a", "b");
                    origins[0].ApplyDrain(true, null);
                    Random rng = new Random(1);
                    for (int i = 0; i < 40; i++)
                        Check.Equal("b", OriginSelector.SelectOrigin(ep, origins, Facts("10.0.0." + i), null, null, rng, DateTime.UtcNow).Origin?.Identifier, "draining a skipped");
                    origins[1].ApplyDrain(true, null);
                    Check.True(OriginSelector.SelectOrigin(ep, origins, Facts("10.0.0.1"), null, null, rng, DateTime.UtcNow).Origin == null, "all draining: none");
                    origins[0].ApplyDrain(false, null);
                    origins[1].ApplyDrain(false, null);
                    HashSet<string> seen = new HashSet<string>();
                    for (int i = 0; i < 20; i++)
                        seen.Add(OriginSelector.SelectOrigin(ep, origins, Facts("10.0.0." + i), null, null, rng, DateTime.UtcNow).Origin!.Identifier);
                    Check.Equal(2, seen.Count, "both back in rotation");
                }),

                Sync("FollowerSkippedWhenSourceDrains", "An endpoint that uses only a follower gets no origin while the source drains", () =>
                {
                    OriginServer src = Healthy("src");
                    OriginServer f = Origin("f");
                    f.HealthFrom = "src";
                    List<OriginServer> origins = new List<OriginServer> { src, f, Healthy("other") };
                    OriginStateResolver.Resolve(origins);
                    ApiEndpoint ep = Endpoint("ep", "f", "other");
                    src.ApplyDrain(true, null);
                    for (int i = 0; i < 20; i++)
                        Check.Equal("other", OriginSelector.SelectOrigin(ep, origins, Facts("10.1.0." + i), null, null, new Random(i), DateTime.UtcNow).Origin?.Identifier, "follower skipped");
                }),

                Sync("Q4AffinityFallsBack", "Sticky and cookie affinity to a draining origin fall back to normal selection", () =>
                {
                    List<OriginServer> origins = new List<OriginServer> { Healthy("a"), Healthy("b"), Healthy("c") };
                    ApiEndpoint ep = Endpoint("ep", "a", "b", "c");
                    ep.StickySessionEnabled = true;
                    RequestFacts facts = Facts("192.0.2.7");
                    OriginSelection pinned = OriginSelector.SelectOrigin(ep, origins, facts, null, null, new Random(1), DateTime.UtcNow);
                    Check.Equal(SelectionReasonEnum.Sticky, pinned.Reason, "sticky");
                    string owner = pinned.Origin!.Identifier;
                    origins.Single(o => o.Identifier == owner).ApplyDrain(true, null);
                    OriginSelection moved = OriginSelector.SelectOrigin(ep, origins, facts, null, null, new Random(1), DateTime.UtcNow);
                    Check.True(moved.Origin != null && moved.Origin.Identifier != owner, "sticky key moved off the draining origin");

                    ApiEndpoint cookieEp = Endpoint("ep2", "a", "b", "c");
                    OriginSelection byCookie = OriginSelector.SelectOrigin(cookieEp, origins, facts, owner, null, new Random(1), DateTime.UtcNow);
                    Check.True(byCookie.Origin != null && byCookie.Origin.Identifier != owner && byCookie.Reason != SelectionReasonEnum.Cookie, "cookie naming the draining origin ignored");
                }),

                Sync("Q4PinningRules", "A Reject pinning rule naming a draining origin rejects (503); a Pool rule falls back", () =>
                {
                    List<OriginServer> origins = new List<OriginServer> { Healthy("a"), Healthy("b") };
                    ApiEndpoint ep = Endpoint("ep", "a", "b");
                    PinningRule rule = new PinningRule { KeySource = RequestKeySourceEnum.Header, KeyName = "x-tenant", Values = new List<string> { "t1" }, Origin = "a", Fallback = PinningFallbackEnum.Reject };
                    ep.PinningRules = new List<PinningRule> { rule };
                    RequestFacts facts = Facts("192.0.2.8");
                    facts.Headers.Add("x-tenant", "t1");
                    Check.Equal(SelectionReasonEnum.Pinned, OriginSelector.SelectOrigin(ep, origins, facts, null, null, new Random(1), DateTime.UtcNow).Reason, "pinned while undrained");
                    origins[0].ApplyDrain(true, null);
                    Check.True(OriginSelector.SelectOrigin(ep, origins, facts, null, null, new Random(1), DateTime.UtcNow).Rejected, "reject rule: rejected");
                    rule.Fallback = PinningFallbackEnum.Pool;
                    OriginSelection pooled = OriginSelector.SelectOrigin(ep, origins, facts, null, null, new Random(1), DateTime.UtcNow);
                    Check.True(!pooled.Rejected && pooled.Origin?.Identifier == "b", "pool rule: falls back");
                }),

                Sync("DrainStatusCounts", "The drain status sums in-flight requests and TCP connections over the origin and its followers", () =>
                {
                    OriginServer src = Origin("src");
                    OriginServer f = Origin("f");
                    f.HealthFrom = "src";
                    OriginServer other = Origin("other");
                    List<OriginServer> origins = new List<OriginServer> { src, f, other };
                    OriginStateResolver.Resolve(origins);
                    Interlocked.Add(ref src.ActiveRequests, 2);
                    Interlocked.Add(ref f.PendingRequests, 1);
                    Interlocked.Add(ref other.ActiveRequests, 5);
                    f.TcpConnectionOpened();
                    f.TcpConnectionOpened();
                    f.TcpConnectionClosed();
                    src.ApplyDrain(true, null);

                    OriginDrainStatus st = OriginDrainStatus.FromOrigin(src, origins);
                    Check.True(st.Draining && st.DrainedDirectly && st.DrainSource == null, "draining");
                    Check.Equal(3L, st.InFlightRequests, "in flight: source and follower, not other");
                    Check.Equal(1L, st.TcpConnections, "tcp connections");
                    Check.False(st.Idle, "busy");
                    Check.Equal("f", String.Join(",", st.Followers), "followers");
                    OriginDrainStatus fs = OriginDrainStatus.FromOrigin(f, origins);
                    Check.True(fs.Draining && !fs.DrainedDirectly && fs.DrainSource == "src", "follower drains with source");

                    Interlocked.Add(ref src.ActiveRequests, -2);
                    Interlocked.Add(ref f.PendingRequests, -1);
                    f.TcpConnectionClosed();
                    f.TcpConnectionClosed();
                    Check.Equal(0L, f.TcpConnections, "never negative");
                    Check.True(OriginDrainStatus.FromOrigin(src, origins).Idle, "idle");
                }),

                Db("PersistRoundTrip", "Draining and DrainStartedUtc round-trip through the database", async db =>
                {
                    OriginServerConfig c = new OriginServerConfig("p1") { Hostname = "h", Port = 1 };
                    await db.Client.OriginServers.CreateAsync(c);
                    OriginServerConfig read = (await db.Client.OriginServers.GetByIdentifierAsync("p1"))!;
                    Check.True(!read.Draining && read.DrainStartedUtc == null, "defaults");
                    DateTime started = new DateTime(2026, 12, 7, 8, 9, 10, DateTimeKind.Utc);
                    read.Draining = true;
                    read.DrainStartedUtc = started;
                    await db.Client.OriginServers.UpdateAsync(read);
                    OriginServerConfig again = (await db.Client.OriginServers.GetByIdentifierAsync("p1"))!;
                    Check.True(again.Draining, "draining stored");
                    Check.Equal(started, again.DrainStartedUtc!.Value.ToUniversalTime(), "start stored");
                }),

                Db("MigrationAddsDrainColumns", "A database without the drain columns gains them once; old rows read undrained", async db =>
                {
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("old") { Hostname = "h", Port = 3 });
                    await db.Driver.CloseAsync();
                    SqliteConnection.ClearAllPools();
                    await ExecRawAsync(db.DbPath, "ALTER TABLE origin_servers DROP COLUMN draining");
                    await ExecRawAsync(db.DbPath, "ALTER TABLE origin_servers DROP COLUMN drain_started_utc");

                    IDatabaseDriver driver = DatabaseDriverFactory.Create(DatabaseTypeEnum.Sqlite, "Data Source=" + db.DbPath);
                    try
                    {
                        await driver.OpenAsync();
                        await driver.InitializeSchemaAsync();
                        await driver.InitializeSchemaAsync();
                        using (Switchboard.Core.Client.SwitchboardClient client = new Switchboard.Core.Client.SwitchboardClient(driver))
                        {
                            OriginServerConfig old = (await client.OriginServers.GetByIdentifierAsync("old"))!;
                            Check.True(!old.Draining && old.DrainStartedUtc == null, "old row undrained");
                        }
                    }
                    finally
                    {
                        await driver.CloseAsync();
                        driver.Dispose();
                        SqliteConnection.ClearAllPools();
                    }
                    Check.Equal(2L, await ScalarRawAsync(db.DbPath, "SELECT COUNT(*) FROM pragma_table_info('origin_servers') WHERE name IN ('draining','drain_started_utc')"), "columns added once");
                }),

                Db("SharedAcrossInstances", "Two instances on one database pick up a drain and an undrain on their next reload, settings-file origins included", async db =>
                {
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("file-origin") { Hostname = "h", Port = 1 });
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("db-origin") { Hostname = "h", Port = 2 });

                    SwitchboardSettings first = new SwitchboardSettings();
                    first.Origins.Add(Origin("file-origin"));
                    SwitchboardSettings second = new SwitchboardSettings();
                    second.Origins.Add(Origin("file-origin"));
                    using (ConfigurationReloadService a = new ConfigurationReloadService(first, db.Client, _Logging))
                    using (ConfigurationReloadService b = new ConfigurationReloadService(second, db.Client, _Logging))
                    {
                        await a.ReloadAsync();
                        await b.ReloadAsync();
                        Check.False(second.Origins.Any(o => o.IsDraining), "nothing draining");

                        foreach (string id in new[] { "file-origin", "db-origin" })
                        {
                            OriginServerConfig cfg = (await db.Client.OriginServers.GetByIdentifierAsync(id))!;
                            cfg.Draining = true;
                            cfg.DrainStartedUtc = DateTime.UtcNow;
                            await db.Client.OriginServers.UpdateAsync(cfg);
                        }

                        Check.True(await b.ReloadAsync(), "drain is a configuration change");
                        Check.True(second.Origins.Single(o => o.Identifier == "file-origin").IsDraining, "settings-file origin draining on the other instance");
                        Check.True(second.Origins.Single(o => o.Identifier == "db-origin").IsDraining, "database origin draining on the other instance");
                        await a.ReloadAsync();
                        Check.True(first.Origins.All(o => o.IsDraining), "first instance too");
                        Check.Equal(
                            first.Origins.Single(o => o.Identifier == "db-origin").DrainStartedUtc!.Value.Ticks / TimeSpan.TicksPerSecond,
                            second.Origins.Single(o => o.Identifier == "db-origin").DrainStartedUtc!.Value.Ticks / TimeSpan.TicksPerSecond,
                            "both instances report the stored start time");

                        OriginServerConfig undo = (await db.Client.OriginServers.GetByIdentifierAsync("db-origin"))!;
                        undo.Draining = false;
                        undo.DrainStartedUtc = null;
                        await db.Client.OriginServers.UpdateAsync(undo);
                        Check.True(await b.ReloadAsync(), "undrain is a configuration change");
                        Check.False(second.Origins.Single(o => o.Identifier == "db-origin").IsDraining, "undrained");
                        Check.True(second.Origins.Single(o => o.Identifier == "file-origin").IsDraining, "the other origin still drains");
                    }
                }),

                Sync("DrainingGauge", "switchboard_origin_draining reports 1 for a draining origin and its followers, else 0", () =>
                {
                    string id = "drn-" + Guid.NewGuid().ToString("N");
                    SwitchboardSettings root = new SwitchboardSettings();
                    OriginServer src = Origin(id);
                    OriginServer f = Origin(id + "-f");
                    f.HealthFrom = id;
                    OriginServer other = Origin(id + "-o");
                    root.Origins.AddRange(new[] { src, f, other });
                    OriginStateResolver.Resolve(root.Origins);
                    src.ApplyDrain(true, null);
                    try
                    {
                        SwitchboardTelemetry.SetSettings(root);
                        Dictionary<string, double> values = Gauge("switchboard_origin_draining");
                        Check.Equal(1.0, values[id], "source");
                        Check.Equal(1.0, values[id + "-f"], "follower");
                        Check.Equal(0.0, values[id + "-o"], "other");
                    }
                    finally
                    {
                        SwitchboardTelemetry.ClearSettings();
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v7 unit: origin draining", cases: cases);
        }

        /// <summary>
        /// Build the integration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Int("DrainUnderTraffic", "A drained origin gets no new requests, its request in flight completes, and undrain restores it", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, enableManagement: true);
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        h.Origins[0].ArtificialDelayMs = 2500;
                        h.Origins[1].ArtificialDelayMs = 2500;

                        // Start one slow request, then find the origin serving it.
                        Task<Resp> slow = Send(h, "GET", "/api/users", null);
                        await WaitFor(() => h.Settings.Origins.Any(o => o.InFlightRequests > 0), "a request in flight").ConfigureAwait(false);
                        OriginServer busy = h.Settings.Origins.First(o => o.InFlightRequests > 0);
                        int busyIndex = h.Settings.Origins.IndexOf(busy);
                        h.Origins[0].ArtificialDelayMs = 0;
                        h.Origins[1].ArtificialDelayMs = 0;

                        Resp drained = await Mgmt(h, "POST", "/origins/" + Uri.EscapeDataString(busy.Identifier) + "/drain").ConfigureAwait(false);
                        Check.Equal(200, drained.Status, "drain: " + drained.Body);
                        OriginDrainStatus st = JsonSerializer.Deserialize<OriginDrainStatus>(drained.Body, _Json)!;
                        Check.True(st.Draining && st.DrainedDirectly && st.DrainStartedUtc.HasValue, "draining");
                        Check.Equal(1L, st.InFlightRequests, "the slow request is in flight");
                        Check.False(st.Idle, "not idle");

                        h.Origins[busyIndex].ResetCounters();
                        for (int i = 0; i < 8; i++)
                        {
                            Resp r = await Send(h, "GET", "/api/users", null).ConfigureAwait(false);
                            Check.Equal(200, r.Status, "request " + i);
                            Check.True(r.Header("x-sb-origin-id") != busy.Identifier, "not sent to the draining origin");
                        }
                        Check.Equal(0, h.Origins[busyIndex].RequestCount, "the draining origin received nothing new");

                        Resp slowResult = await slow.ConfigureAwait(false);
                        Check.Equal(200, slowResult.Status, "request in flight completed");
                        Check.Equal(busy.Identifier, slowResult.Header("x-sb-origin-id"), "on the draining origin");

                        Resp idle = await Mgmt(h, "GET", "/origins/" + new OriginServerConfig(busy.Identifier).GUID + "/drain").ConfigureAwait(false);
                        OriginDrainStatus idleStatus = JsonSerializer.Deserialize<OriginDrainStatus>(idle.Body, _Json)!;
                        Check.True(idleStatus.Draining && idleStatus.Idle && idleStatus.InFlightRequests == 0, "idle while draining: " + idle.Body);
                        Check.Equal(0L, idleStatus.TcpConnections, "no TCP connections");

                        Resp health = await Mgmt(h, "GET", "/origins/" + new OriginServerConfig(busy.Identifier).GUID + "/health").ConfigureAwait(false);
                        Check.True(JsonSerializer.Deserialize<OriginServerHealthStatus>(health.Body, _Json)!.Draining, "health API shows draining");

                        Resp undrained = await Mgmt(h, "POST", "/origins/" + Uri.EscapeDataString(busy.Identifier) + "/undrain").ConfigureAwait(false);
                        Check.Equal(200, undrained.Status, "undrain");
                        Check.False(JsonSerializer.Deserialize<OriginDrainStatus>(undrained.Body, _Json)!.Draining, "undrained");
                        HashSet<string> seen = new HashSet<string>();
                        for (int i = 0; i < 8; i++)
                            seen.Add((await Send(h, "GET", "/api/users", null).ConfigureAwait(false)).Header("x-sb-origin-id") ?? "");
                        Check.True(seen.Contains(busy.Identifier), "back in rotation");

                        OriginServerConfig stored = (await h.Daemon!.Client.OriginServers.GetByIdentifierAsync(busy.Identifier))!;
                        Check.False(stored.Draining, "undrain stored");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),

                Int("DrainStoredAndKeptByUpdate", "A drain is stored; an origin update keeps it; a create body cannot set it", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, enableManagement: true);
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (await Mgmt(h, "POST", "/origins/Server%202/drain").ConfigureAwait(false)).Status, "drain by identifier");
                        OriginServerConfig stored = (await h.Daemon!.Client.OriginServers.GetByIdentifierAsync("Server 2"))!;
                        Check.True(stored.Draining && stored.DrainStartedUtc.HasValue, "stored");

                        stored.Draining = false;
                        stored.Name = "renamed";
                        Resp put = await Mgmt(h, "PUT", "/origins/" + stored.GUID, stored).ConfigureAwait(false);
                        Check.Equal(200, put.Status, "update: " + put.Body);
                        Check.True(JsonSerializer.Deserialize<OriginServerConfig>(put.Body, _Json)!.Draining, "update keeps the drain");

                        OriginServerConfig fresh = new OriginServerConfig("fresh") { Hostname = "127.0.0.1", Port = 1, Draining = true };
                        Resp created = await Mgmt(h, "POST", "/origins", fresh).ConfigureAwait(false);
                        Check.Equal(201, created.Status, "create");
                        Check.False(JsonSerializer.Deserialize<OriginServerConfig>(created.Body, _Json)!.Draining, "create ignores Draining");

                        Resp again = await Mgmt(h, "POST", "/origins/Server%202/drain").ConfigureAwait(false);
                        Check.Equal(stored.DrainStartedUtc!.Value.ToUniversalTime().Ticks / TimeSpan.TicksPerSecond,
                            JsonSerializer.Deserialize<OriginDrainStatus>(again.Body, _Json)!.DrainStartedUtc!.Value.ToUniversalTime().Ticks / TimeSpan.TicksPerSecond,
                            "draining again keeps the start time");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),

                Int("DrainFromAnotherInstance", "A drain written to the shared database by another instance applies on the next reload", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, enableManagement: true);
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        OriginServerConfig other = (await h.Daemon!.Client.OriginServers.GetByIdentifierAsync("Server 1"))!;
                        other.Draining = true;
                        other.DrainStartedUtc = DateTime.UtcNow;
                        await h.Daemon.Client.OriginServers.UpdateAsync(other);
                        await WaitFor(() => h.Settings.Origins[0].IsDraining, "reload applied the drain").ConfigureAwait(false);
                        for (int i = 0; i < 6; i++)
                            Check.Equal("Server 2", (await Send(h, "GET", "/api/users", null).ConfigureAwait(false)).Header("x-sb-origin-id"), "request " + i);
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),

                Int("DrainAuthorization", "Drain and undrain are admin-only; reading drain status needs any credential; unknown origins are 404", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true);
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        Check.Equal(401, (await Send(h, "POST", Base + "/origins/Server%201/drain", null).ConfigureAwait(false)).Status, "no token");
                        Check.Equal(401, (await Send(h, "GET", Base + "/origins/Server%201/drain", null).ConfigureAwait(false)).Status, "no token on read");
                        Check.Equal(404, (await Mgmt(h, "POST", "/origins/ghost/drain").ConfigureAwait(false)).Status, "unknown origin");
                        Check.Equal(404, (await Mgmt(h, "GET", "/origins/" + Guid.NewGuid() + "/drain").ConfigureAwait(false)).Status, "unknown guid");

                        Resp user = await Mgmt(h, "POST", "/users", new { Username = "drainuser", Email = "drain@example.com", FirstName = "D", LastName = "U", Active = true, IsAdmin = false }).ConfigureAwait(false);
                        string userGuid = JsonDocument.Parse(user.Body).RootElement.GetProperty("GUID").GetString()!;
                        Resp writer = await Mgmt(h, "POST", "/credentials", new { UserGUID = userGuid, Name = "writer", Active = true, IsReadOnly = false }).ConfigureAwait(false);
                        string writerToken = JsonSerializer.Deserialize<Credential>(writer.Body, _Json)!.BearerToken;
                        Resp reader = await Mgmt(h, "POST", "/credentials", new { UserGUID = userGuid, Name = "reader", Active = true, IsReadOnly = true }).ConfigureAwait(false);
                        string readerToken = JsonSerializer.Deserialize<Credential>(reader.Body, _Json)!.BearerToken;

                        Check.Equal(403, (await Send(h, "POST", Base + "/origins/Server%201/drain", null, "Authorization", "Bearer " + writerToken).ConfigureAwait(false)).Status, "non-admin");
                        Check.Equal(403, (await Send(h, "POST", Base + "/origins/Server%201/undrain", null, "Authorization", "Bearer " + readerToken).ConfigureAwait(false)).Status, "read-only");
                        Check.Equal(200, (await Send(h, "GET", Base + "/origins/Server%201/drain", null, "Authorization", "Bearer " + readerToken).ConfigureAwait(false)).Status, "read-only can read");
                        Check.False(h.Settings.Origins[0].IsDraining, "nothing drained");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),

                Int("OpenApiDocumentsDrain", "The management OpenAPI document describes the drain routes and OriginDrainStatus", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true);
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        Resp doc = await Send(h, "GET", Base + "/openapi.json", null).ConfigureAwait(false);
                        Check.Equal(200, doc.Status, "document");
                        Check.Contains(doc.Body, "/origins/{guid}/drain", "drain path");
                        Check.Contains(doc.Body, "/origins/{guid}/undrain", "undrain path");
                        Check.Contains(doc.Body, "OriginDrainStatus", "schema");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: IntegrationSuiteId, displayName: "v7 integration: origin draining", cases: cases);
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

        private static ApiEndpoint Endpoint(string id, params string[] origins)
        {
            return new ApiEndpoint { Identifier = id, OriginServers = origins.ToList(), LoadBalancing = LoadBalancingMode.RoundRobin };
        }

        private static RequestFacts Facts(string clientIp)
        {
            return new RequestFacts { ClientIp = clientIp, PeerIp = clientIp, Headers = new NameValueCollection(StringComparer.OrdinalIgnoreCase) };
        }

        private static Dictionary<string, double> Gauge(string name)
        {
            Dictionary<string, double> values = new Dictionary<string, double>(StringComparer.Ordinal);
            object gate = new object();
            using (MeterListener listener = new MeterListener())
            {
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == name) l.EnableMeasurementEvents(instrument);
                };
                listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
                {
                    foreach (KeyValuePair<string, object?> tag in tags)
                        if (tag.Key == "origin") lock (gate) values[tag.Value?.ToString() ?? ""] = measurement;
                });
                listener.Start();
                listener.RecordObservableInstruments();
            }
            return values;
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

        private static LoggingModule CreateQuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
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

        private static async Task ExecRawAsync(string dbPath, string sql)
        {
            using (SqliteConnection conn = new SqliteConnection("Data Source=" + dbPath + ";Pooling=False"))
            {
                await conn.OpenAsync().ConfigureAwait(false);
                using (SqliteCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task<long> ScalarRawAsync(string dbPath, string sql)
        {
            using (SqliteConnection conn = new SqliteConnection("Data Source=" + dbPath + ";Pooling=False"))
            {
                await conn.OpenAsync().ConfigureAwait(false);
                using (SqliteCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    return Convert.ToInt64(await cmd.ExecuteScalarAsync().ConfigureAwait(false));
                }
            }
        }

        private static Task<Resp> Mgmt(ProxyHarness h, string method, string path, object? body = null)
        {
            string? payload = body == null ? null : JsonSerializer.Serialize(body, body.GetType());
            return Send(h, method, Base + path, payload, "Authorization", "Bearer " + AdminToken);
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

        #endregion
    }
}
