namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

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
    /// v7 origin items O1 (origin <c>Type</c> and the TCP connect health check), O2 (<c>HealthFrom</c>: shared
    /// health, passive ejection, and the state owner), and O4 (origin <c>Labels</c> on metrics and spans). The
    /// unit suite is network-free (validation, resolution, selection, persistence and migration, import,
    /// reload, and telemetry); the integration suite runs real health checks, proxying, and management calls.
    /// </summary>
    public static class V7OriginSuites
    {
        #region Private-Members

        private const string UnitSuiteId = "V7Unit_Origins";
        private const string IntegrationSuiteId = "V7Int_Origins";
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
                #region Model

                Sync("ModelDefaults", "Type defaults to Http, HealthFrom to null, Labels to empty; blank HealthFrom and null Labels normalize", () =>
                {
                    OriginServer o = new OriginServer { Identifier = "o" };
                    OriginServerConfig c = new OriginServerConfig("c");
                    Check.Equal(OriginTypeEnum.Http, o.Type, "runtime type");
                    Check.Equal(OriginTypeEnum.Http, c.Type, "config type");
                    Check.True(o.HealthFrom == null && c.HealthFrom == null, "no HealthFrom");
                    Check.Equal(0, o.Labels.Count + c.Labels.Count, "no labels");
                    o.HealthFrom = "   ";
                    c.HealthFrom = " src ";
                    o.Labels = null!;
                    Check.True(o.HealthFrom == null, "blank is null");
                    Check.Equal("src", c.HealthFrom, "trimmed");
                    Check.True(o.Labels != null && o.Labels.Count == 0, "null labels become empty");
                    Check.True(ReferenceEquals(o, o.StateOwner), "owns its state");
                }),

                Sync("TypeJsonRoundTrip", "Type serializes as a string and reads back", () =>
                {
                    OriginServerConfig c = new OriginServerConfig("t1") { Type = OriginTypeEnum.Tcp, HealthFrom = "src" };
                    c.Labels = new Dictionary<string, string> { { "node_id", "n1" } };
                    string json = JsonSerializer.Serialize(c);
                    Check.Contains(json, "\"Type\":\"Tcp\"", "string enum");
                    OriginServerConfig back = JsonSerializer.Deserialize<OriginServerConfig>(json)!;
                    Check.Equal(OriginTypeEnum.Tcp, back.Type, "type");
                    Check.Equal("src", back.HealthFrom, "health from");
                    Check.Equal("n1", back.Labels["node_id"], "label");
                    OriginServer runtime = JsonSerializer.Deserialize<OriginServer>("{\"Identifier\":\"r\",\"Hostname\":\"h\",\"Type\":\"Tcp\"}")!;
                    Check.Equal(OriginTypeEnum.Tcp, runtime.Type, "settings-file origin type");
                }),

                #endregion

                #region Validation

                Sync("EndpointOriginTypeCodes", "Each endpoint and origin type mismatch has its own error code", () =>
                {
                    Check.True(OriginValidator.CheckEndpointOrigin(OriginTypeEnum.Http, "ep", "o", OriginTypeEnum.Http, out string? c1, out string? m1) && c1 == null && m1 == null, "http to http");
                    Check.True(OriginValidator.CheckEndpointOrigin(OriginTypeEnum.Tcp, "ep", "o", OriginTypeEnum.Tcp, out _, out _), "tcp to tcp");
                    Check.False(OriginValidator.CheckEndpointOrigin(OriginTypeEnum.Http, "ep", "o", OriginTypeEnum.Tcp, out string? c2, out string? m2), "http endpoint, tcp origin");
                    Check.Equal(OriginValidator.HttpEndpointRequiresHttpOriginCode, c2, "http code");
                    Check.Contains(m2 ?? "", "'o'", "message names origin");
                    Check.False(OriginValidator.CheckEndpointOrigin(OriginTypeEnum.Tcp, "ep", "o", OriginTypeEnum.Http, out string? c3, out _), "tcp endpoint, http origin");
                    Check.Equal(OriginValidator.TcpEndpointRequiresTcpOriginCode, c3, "tcp code");
                    Check.True(c2 != c3, "distinct codes");
                }),

                Sync("HealthFromRules", "HealthFrom must name an existing origin other than itself, one level only", () =>
                {
                    Dictionary<string, string?> map = new Dictionary<string, string?>
                    {
                        { "src", null },
                        { "f1", "src" },
                        { "f2", "f1" },
                        { "lone", null }
                    };
                    Check.Equal(0, OriginValidator.ValidateHealthFrom("lone", "src", map).Count, "valid follower");
                    Check.Contains(String.Join(" ", OriginValidator.ValidateHealthFrom("f1", "src", map)), "HealthFrom source of f2", "a followed origin cannot follow");
                    Check.Equal(0, OriginValidator.ValidateHealthFrom("lone", null, map).Count, "none is valid");
                    Check.Contains(String.Join(" ", OriginValidator.ValidateHealthFrom("lone", "lone", map)), "itself", "self");
                    Check.Contains(String.Join(" ", OriginValidator.ValidateHealthFrom("lone", "ghost", map)), "does not exist", "missing");
                    Check.Contains(String.Join(" ", OriginValidator.ValidateHealthFrom("f2", "f1", map)), "only one level", "chain");
                    Check.Contains(String.Join(" ", OriginValidator.ValidateHealthFrom("src", "lone", map)), "HealthFrom source of f1", "a source cannot follow");
                    Check.Equal(0, OriginValidator.ValidateHealthFrom("src", "src2", new Dictionary<string, string?> { { "src", "src2" }, { "src2", null } }).Count, "no followers: valid");
                }),

                Sync("LabelRules", "Labels: at most 4, key pattern, reserved keys, value length", () =>
                {
                    Check.Equal(0, OriginValidator.ValidateLabels(null).Count, "null");
                    Check.Equal(0, OriginValidator.ValidateLabels(new Dictionary<string, string>
                    {
                        { "node_id", "n1" }, { "zone", "a" }, { "rack_7", "r" }, { "k", new string('v', 64) }
                    }).Count, "four valid labels");
                    Check.Contains(String.Join(" ", OriginValidator.ValidateLabels(new Dictionary<string, string>
                    {
                        { "a", "1" }, { "b", "2" }, { "c", "3" }, { "d", "4" }, { "e", "5" }
                    })), "maximum is 4", "five labels");
                    foreach (string bad in new[] { "Node", "1a", "a-b", "_a", "", "a" + new string('b', 32) })
                        Check.True(OriginValidator.ValidateLabels(new Dictionary<string, string> { { bad, "x" } }).Count == 1, "bad key '" + bad + "'");
                    Check.Equal(0, OriginValidator.ValidateLabels(new Dictionary<string, string> { { "a" + new string('b', 31), "x" } }).Count, "32-character key");
                    foreach (string reserved in new[] { "origin", "endpoint", "code", "reason", "le", "job", "instance", "listener" })
                        Check.Contains(String.Join(" ", OriginValidator.ValidateLabels(new Dictionary<string, string> { { reserved, "x" } })), "reserved", "reserved '" + reserved + "'");
                    Check.Contains(String.Join(" ", OriginValidator.ValidateLabels(new Dictionary<string, string> { { "k", new string('v', 65) } })), "maximum is 64", "long value");
                    Check.Contains(String.Join(" ", OriginValidator.ValidateLabels(new Dictionary<string, string> { { "k", null! } })), "no value", "null value");
                    Check.True(OriginValidator.IsValidLabelKey("node_id") && !OriginValidator.IsValidLabelKey("origin") && !OriginValidator.IsValidLabelKey(null), "IsValidLabelKey");
                }),

                Sync("FindProblems", "Startup and reload validation reports type mismatches, HealthFrom, and labels with their codes", () =>
                {
                    OriginServer http = Origin("h1");
                    OriginServer tcp = Origin("t1", OriginTypeEnum.Tcp);
                    OriginServer self = Origin("self");
                    self.HealthFrom = "self";
                    OriginServer labelled = Origin("l1");
                    labelled.Labels = new Dictionary<string, string> { { "origin", "x" } };
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "ep", OriginServers = new List<string> { "h1", "t1" } };
                    List<string> problems = ConfigurationReloadService.FindPolicyProblems(
                        new List<ApiEndpoint> { ep }, new List<OriginServer> { http, tcp, self, labelled });
                    Check.True(problems.Any(p => p.StartsWith(OriginValidator.HttpEndpointRequiresHttpOriginCode + ":") && p.Contains("'t1'")), "type mismatch: " + String.Join(" | ", problems));
                    Check.True(problems.Any(p => p.StartsWith(OriginValidator.InvalidHealthFromCode + ":") && p.Contains("'self'")), "self HealthFrom");
                    Check.True(problems.Any(p => p.StartsWith(OriginValidator.InvalidOriginLabelsCode + ":") && p.Contains("'l1'")), "reserved label");
                    Check.False(problems.Any(p => p.Contains("'h1'")), "valid origin not reported");
                }),

                Sync("TcpOriginIgnoresSsl", "A Tcp origin with Ssl true skips the scheme and TLS checks; an Http origin with the same settings does not", () =>
                {
                    OriginServer tcp = Origin("t1", OriginTypeEnum.Tcp);
                    tcp.Ssl = true;
                    tcp.Connection.Tls = new OriginTlsSettings { TrustedCaCertificateFile = "/missing/ca.pem", ServerName = "https://not-a-host", ClientKeyFile = "/missing/c.key" };
                    tcp.Connection.Protocol = OriginProtocolEnum.Http3;
                    tcp.Connection.ExpandAddresses = true;
                    Check.Equal(0, PolicyValidator.ValidateOrigin(tcp, tcp.Ssl, tcp.Type).Count, "tcp: " + String.Join(" | ", PolicyValidator.ValidateOrigin(tcp, tcp.Ssl, tcp.Type)));
                    Check.Equal(0, PolicyValidator.ValidateOrigin(tcp, false, OriginTypeEnum.Tcp).Count, "tcp with Ssl false");

                    OriginServer http = Origin("h1");
                    http.Ssl = true;
                    http.Connection.Tls = tcp.Connection.Tls;
                    List<string> httpProblems = PolicyValidator.ValidateOrigin(http, http.Ssl, http.Type);
                    Check.True(httpProblems.Exists(e => e.Contains("TrustedCaCertificateFile")), "http: CA file checked");
                    Check.True(httpProblems.Exists(e => e.Contains("ServerName")), "http: server name checked");
                    Check.True(PolicyValidator.ValidateOrigin(http, http.Ssl).Exists(e => e.Contains("TrustedCaCertificateFile")), "two-argument overload is Http");

                    List<string> reload = ConfigurationReloadService.FindPolicyProblems(new List<ApiEndpoint>(), new List<OriginServer> { tcp });
                    Check.False(reload.Any(p => p.Contains("'t1'")), "reload reports nothing for the tcp origin: " + String.Join(" | ", reload));
                }),

                Sync("EarlyReturnLogSlowStart", "The early-return log line mentions slow start for Http origins only", () =>
                {
                    OriginServer http = Origin("h1");
                    http.SlowStartMs = 5000;
                    OriginServer tcp = Origin("t1", OriginTypeEnum.Tcp);
                    tcp.SlowStartMs = 5000;
                    Check.Contains(HealthCheckService.EarlyReturnMessage(http), "with slow start over 5000ms", "http");
                    Check.False(HealthCheckService.EarlyReturnMessage(tcp).Contains("slow start"), "tcp: " + HealthCheckService.EarlyReturnMessage(tcp));
                    Check.Contains(HealthCheckService.EarlyReturnMessage(tcp), "returned to routing early", "tcp line");
                }),

                #endregion

                #region State-Owner

                Sync("ResolverFollowsOneLevel", "OriginStateResolver follows valid HealthFrom and reports the rest", () =>
                {
                    OriginServer src = Origin("src");
                    OriginServer follower = Origin("follower");
                    follower.HealthFrom = "src";
                    OriginServer chained = Origin("chained");
                    chained.HealthFrom = "follower";
                    OriginServer missing = Origin("missing");
                    missing.HealthFrom = "ghost";
                    OriginServer self = Origin("self");
                    self.HealthFrom = "self";
                    List<OriginServer> all = new List<OriginServer> { src, follower, chained, missing, self };

                    List<string> unresolved = OriginStateResolver.Resolve(all);
                    Check.True(ReferenceEquals(src, follower.StateOwner), "follower owner is source");
                    Check.True(ReferenceEquals(src, src.StateOwner), "source owns itself");
                    Check.True(ReferenceEquals(chained, chained.StateOwner), "chain not followed");
                    Check.True(ReferenceEquals(missing, missing.StateOwner), "missing not followed");
                    Check.True(ReferenceEquals(self, self.StateOwner), "self not followed");
                    Check.Equal("chained,missing,self", String.Join(",", unresolved.OrderBy(x => x, StringComparer.Ordinal)), "unresolved");

                    Dictionary<string, OriginServer> byId = all.ToDictionary(o => o.Identifier, StringComparer.Ordinal);
                    Check.True(ReferenceEquals(src, OriginStateResolver.ResolveStateOwner(follower, byId)), "live lookup");

                    follower.HealthFrom = null;
                    OriginStateResolver.Resolve(all);
                    Check.True(ReferenceEquals(follower, follower.StateOwner), "cleared HealthFrom owns its state again");
                }),

                Sync("SelectorUsesStateOwner", "A follower is available only while its source is healthy and not ejected", () =>
                {
                    OriginServer src = Origin("src");
                    OriginServer follower = Origin("follower");
                    follower.HealthFrom = "src";
                    List<OriginServer> all = new List<OriginServer> { src, follower };
                    OriginStateResolver.Resolve(all);
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "ep", OriginServers = new List<string> { "follower" } };
                    Random rng = new Random(1);

                    src.Healthy = false;
                    follower.Healthy = true;
                    Check.True(OriginSelector.Select(ep, all, "1.1.1.1", null, null, rng, DateTime.UtcNow) == null, "source down: follower unavailable");

                    src.Healthy = true;
                    follower.Healthy = false;
                    Check.True(ReferenceEquals(follower, OriginSelector.Select(ep, all, "1.1.1.1", null, null, rng, DateTime.UtcNow)), "source up: follower available though its own flag is false");

                    lock (src.Lock) src.EjectedUntilUtc = DateTime.UtcNow.AddMinutes(1);
                    Check.True(OriginSelector.Select(ep, all, "1.1.1.1", null, null, rng, DateTime.UtcNow) == null, "source ejected: follower unavailable");
                }),

                Sync("SelectorSkipsTcpOrigins", "An HTTP endpoint never selects a Tcp origin", () =>
                {
                    OriginServer tcp = Origin("tcp", OriginTypeEnum.Tcp);
                    OriginServer http = Origin("http");
                    tcp.Healthy = true;
                    http.Healthy = true;
                    List<OriginServer> all = new List<OriginServer> { tcp, http };
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "ep", OriginServers = new List<string> { "tcp", "http" } };
                    Random rng = new Random(2);
                    for (int i = 0; i < 20; i++)
                        Check.Equal("http", OriginSelector.Select(ep, all, "1.1.1.1", null, null, rng, DateTime.UtcNow)?.Identifier, "selection " + i);
                    ep.OriginServers = new List<string> { "tcp" };
                    Check.True(OriginSelector.Select(ep, all, "1.1.1.1", null, null, rng, DateTime.UtcNow) == null, "only tcp: nothing");
                }),

                Sync("HealthStatusFromSource", "The health snapshot of a follower is its source's, with HealthFrom set", () =>
                {
                    OriginServer src = Origin("src");
                    OriginServer follower = Origin("follower", OriginTypeEnum.Tcp);
                    follower.HealthFrom = "src";
                    OriginStateResolver.Resolve(new List<OriginServer> { src, follower });
                    src.Healthy = true;
                    lock (src.Lock)
                    {
                        src.LastError = "src error";
                        src.HealthCheckSuccess = 3;
                        src.CheckHistory.Add(new HealthCheckRecord(DateTime.UtcNow, true));
                    }

                    OriginServerHealthStatus st = OriginServerHealthStatus.FromOrigin(follower);
                    Check.Equal("follower", st.Identifier, "own identifier");
                    Check.Equal("src", st.HealthFrom, "health from");
                    Check.Equal(OriginTypeEnum.Tcp, st.Type, "own type");
                    Check.True(st.IsHealthy, "source health");
                    Check.Equal("src error", st.LastError, "source error");
                    Check.Equal(3, st.ConsecutiveSuccesses, "source counters");
                    Check.Equal(1, st.History.Count, "source history");
                    Check.True(OriginServerHealthStatus.FromOrigin(src).HealthFrom == null, "source has no HealthFrom");
                }),

                Sync("HealthStatusEwmaAndEjection", "The health snapshot reports the origin's own latency EWMA and its owner's ejection end", () =>
                {
                    OriginServer src = Origin("src");
                    OriginServer follower = Origin("follower");
                    follower.HealthFrom = "src";
                    OriginStateResolver.Resolve(new List<OriginServer> { src, follower });

                    OriginServerHealthStatus fresh = OriginServerHealthStatus.FromOrigin(follower);
                    Check.True(fresh.LatencyEwmaMs == null, "no sample: null EWMA");
                    Check.True(fresh.EjectedUntilUtc == null, "not ejected: null");

                    DateTime until = DateTime.UtcNow.AddMinutes(5);
                    lock (follower.Lock)
                    {
                        follower.EwmaLatencyMs = 12.5;
                        follower.HasLatencySample = true;
                    }
                    lock (src.Lock) { src.EjectedUntilUtc = until; }

                    OriginServerHealthStatus st = OriginServerHealthStatus.FromOrigin(follower);
                    Check.Equal(12.5, st.LatencyEwmaMs!.Value, "own EWMA");
                    Check.Equal(until, st.EjectedUntilUtc!.Value, "owner's ejection end");
                    Check.True(OriginServerHealthStatus.FromOrigin(src).LatencyEwmaMs == null, "EWMA stays per origin");

                    lock (src.Lock) { src.EjectedUntilUtc = DateTime.UtcNow.AddMinutes(-1); }
                    Check.True(OriginServerHealthStatus.FromOrigin(follower).EjectedUntilUtc == null, "a past ejection end is not reported");
                }),

                #endregion

                #region Persistence

                Db("PersistRoundTrip", "Type, HealthFrom, and Labels round-trip through create, read, enumerate, update, and delete", async db =>
                {
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("src") { Hostname = "h", Port = 1 });
                    OriginServerConfig c = new OriginServerConfig("o1") { Hostname = "h", Port = 2, Type = OriginTypeEnum.Tcp, HealthFrom = "src" };
                    c.Labels = new Dictionary<string, string> { { "node_id", "n1" }, { "zone", "z" } };
                    await db.Client.OriginServers.CreateAsync(c);

                    OriginServerConfig byId = (await db.Client.OriginServers.GetByIdentifierAsync("o1"))!;
                    Check.Equal(OriginTypeEnum.Tcp, byId.Type, "type");
                    Check.Equal("src", byId.HealthFrom, "health from");
                    Check.Equal("n1|z", byId.Labels["node_id"] + "|" + byId.Labels["zone"], "labels");
                    OriginServerConfig byGuid = (await db.Client.OriginServers.GetByGuidAsync(c.GUID))!;
                    Check.Equal(2, byGuid.Labels.Count, "labels by guid");
                    EnumerationResult<OriginServerConfig> page = await db.Client.OriginServers.EnumerateAsync(new EnumerationQuery());
                    Check.Equal(2, page.Objects.Single(o => o.Identifier == "o1").Labels.Count, "labels in enumeration");
                    Check.Equal(0, page.Objects.Single(o => o.Identifier == "src").Labels.Count, "no labels on source");
                    Check.Equal(OriginTypeEnum.Http, page.Objects.Single(o => o.Identifier == "src").Type, "default type");

                    byId.Type = OriginTypeEnum.Http;
                    byId.HealthFrom = null;
                    byId.Labels = new Dictionary<string, string> { { "zone", "y" }, { "rack", "r1" } };
                    await db.Client.OriginServers.UpdateAsync(byId);
                    OriginServerConfig updated = (await db.Client.OriginServers.GetByIdentifierAsync("o1"))!;
                    Check.Equal(OriginTypeEnum.Http, updated.Type, "type updated");
                    Check.True(updated.HealthFrom == null, "health from cleared");
                    Check.Equal("rack=r1,zone=y", String.Join(",", updated.Labels.OrderBy(l => l.Key).Select(l => l.Key + "=" + l.Value)), "labels replaced");

                    updated.Labels = new Dictionary<string, string>();
                    await db.Client.OriginServers.UpdateAsync(updated);
                    Check.Equal(0, (await db.Client.OriginServers.GetByIdentifierAsync("o1"))!.Labels.Count, "labels cleared");

                    updated.Labels = new Dictionary<string, string> { { "node_id", "n9" } };
                    await db.Client.OriginServers.UpdateAsync(updated);
                    Check.Equal(1L, await ScalarAsync(db, "SELECT COUNT(*) FROM origin_labels WHERE origin_identifier = 'o1'"), "one label row");
                    await db.Client.OriginServers.DeleteByIdentifierAsync("o1");
                    Check.Equal(0L, await ScalarAsync(db, "SELECT COUNT(*) FROM origin_labels"), "labels deleted with the origin");
                }),

                Db("MigrationAddsColumns", "A v6 database gains type, health_from, and origin_labels; old rows read Http, null, and no labels", async db =>
                {
                    await db.Client.OriginServers.CreateAsync(new OriginServerConfig("old") { Hostname = "h", Port = 3 });
                    await db.Driver.CloseAsync();
                    TestDatabaseLease.ClearPools();
                    await ExecRawAsync(db, "DROP TABLE origin_labels");
                    await ExecRawAsync(db, "ALTER TABLE origin_servers DROP COLUMN type");
                    await ExecRawAsync(db, "ALTER TABLE origin_servers DROP COLUMN health_from");
                    Check.Equal(0L, await db.CountColumnsAsync("origin_servers", "type", "health_from"), "v6 schema");

                    IDatabaseDriver driver = db.Lease.CreateDriver();
                    try
                    {
                        await driver.OpenAsync();
                        await driver.InitializeSchemaAsync();
                        await driver.InitializeSchemaAsync();
                        using (Switchboard.Core.Client.SwitchboardClient client = new Switchboard.Core.Client.SwitchboardClient(driver))
                        {
                            OriginServerConfig old = (await client.OriginServers.GetByIdentifierAsync("old"))!;
                            Check.Equal(OriginTypeEnum.Http, old.Type, "default type");
                            Check.True(old.HealthFrom == null, "no health from");
                            Check.Equal(0, old.Labels.Count, "no labels");
                            old.Labels = new Dictionary<string, string> { { "node_id", "n1" } };
                            old.Type = OriginTypeEnum.Tcp;
                            await client.OriginServers.UpdateAsync(old);
                            OriginServerConfig again = (await client.OriginServers.GetByIdentifierAsync("old"))!;
                            Check.Equal(OriginTypeEnum.Tcp, again.Type, "writable type");
                            Check.Equal("n1", again.Labels["node_id"], "writable labels");
                        }
                    }
                    finally
                    {
                        await driver.CloseAsync();
                        driver.Dispose();
                        TestDatabaseLease.ClearPools();
                    }
                    Check.Equal(2L, await db.CountColumnsAsync("origin_servers", "type", "health_from"), "columns added once");
                }),

                Db("ImportAndReload", "Settings import copies the fields; reload projects them onto live origins and re-resolves the owner", async db =>
                {
                    SwitchboardSettings source = new SwitchboardSettings();
                    source.Origins.Add(Origin("src"));
                    OriginServer follower = Origin("follower", OriginTypeEnum.Tcp);
                    follower.HealthFrom = "src";
                    follower.Labels = new Dictionary<string, string> { { "node_id", "n2" } };
                    source.Origins.Add(follower);
                    await new SettingsImportService(source, db.Client, _Logging).ImportAsync();

                    OriginServerConfig imported = (await db.Client.OriginServers.GetByIdentifierAsync("follower"))!;
                    Check.Equal(OriginTypeEnum.Tcp, imported.Type, "imported type");
                    Check.Equal("src", imported.HealthFrom, "imported health from");
                    Check.Equal("n2", imported.Labels["node_id"], "imported label");

                    SwitchboardSettings live = new SwitchboardSettings();
                    using (ConfigurationReloadService svc = new ConfigurationReloadService(live, db.Client, _Logging))
                    {
                        Check.True(await svc.ReloadAsync(), "first reload");
                        OriginServer f = live.Origins.Single(o => o.Identifier == "follower");
                        Check.Equal(OriginTypeEnum.Tcp, f.Type, "projected type");
                        Check.Equal("src", f.HealthFrom, "projected health from");
                        Check.Equal("n2", f.Labels["node_id"], "projected label");

                        imported.Labels = new Dictionary<string, string> { { "node_id", "n3" } };
                        await db.Client.OriginServers.UpdateAsync(imported);
                        Check.True(await svc.ReloadAsync(), "a label change is a configuration change");
                        Check.Equal("n3", live.Origins.Single(o => o.Identifier == "follower").Labels["node_id"], "label reloaded");
                    }
                }),

                #endregion

                #region Telemetry

                Sync("LabelsOnMetricsAndSpans", "Origin labels are attributes on origin, lb, and failover metrics and on spans; invalid keys are dropped", () =>
                {
                    string id = "lbl-" + Guid.NewGuid().ToString("N");
                    string ep = "ep-" + Guid.NewGuid().ToString("N");
                    SwitchboardSettings root = new SwitchboardSettings();
                    OriginServer o = Origin(id);
                    o.Labels = new Dictionary<string, string> { { "node_id", "n1" }, { "zone", "z1" }, { "origin", "shadow" }, { "Bad", "x" } };
                    o.Healthy = true;
                    root.Origins.Add(o);
                    OriginServer follower = Origin(id + "-f");
                    follower.HealthFrom = id;
                    follower.Labels = new Dictionary<string, string> { { "node_id", "n1" } };
                    root.Origins.Add(follower);
                    OriginStateResolver.Resolve(root.Origins);

                    try
                    {
                        SwitchboardTelemetry.SetSettings(root);
                        List<Sample> samples = Capture(true, () =>
                        {
                            SwitchboardTelemetry.RecordOriginRequest(id, 200, "1.1");
                            SwitchboardTelemetry.RecordSelection(ep, id);
                            SwitchboardTelemetry.RecordHealthCheck(id, false, TelemetryLabels.HealthReason.Timeout);
                            SwitchboardTelemetry.RecordEjection(id);
                            SwitchboardTelemetry.RecordFailover(ep, id);
                        });

                        foreach (string name in new[] { "switchboard_origin_requests_total", "switchboard_lb_selections_total", "switchboard_origin_health_checks_total", "switchboard_origin_ejections_total" })
                        {
                            Sample s = samples.Single(x => x.Name == name && x.Tag("origin") == id);
                            Check.Equal("n1", s.Tag("node_id"), name + " node_id");
                            Check.Equal("z1", s.Tag("zone"), name + " zone");
                            Check.False(s.Tags.ContainsKey("Bad"), name + " invalid key dropped");
                        }

                        Sample failover = samples.Single(x => x.Name == "switchboard_failovers_total" && x.Tag("endpoint") == ep);
                        Check.Equal("n1", failover.Tag("node_id"), "failover node_id");
                        Check.False(failover.Tags.ContainsKey("origin"), "failover keeps no origin attribute");

                        Sample up = samples.Single(x => x.Name == "switchboard_origin_up" && x.Tag("origin") == id);
                        Check.Equal("n1", up.Tag("node_id"), "gauge label");
                        Check.Equal(1.0, up.Value, "source up");
                        Sample followerUp = samples.Single(x => x.Name == "switchboard_origin_up" && x.Tag("origin") == id + "-f");
                        Check.Equal(1.0, followerUp.Value, "follower reports source health though its own flag is false");
                        Check.True(samples.Any(x => x.Name == "switchboard_origin_ejected" && x.Tag("origin") == id && x.Tag("node_id") == "n1"), "ejected gauge label");

                        using (Activity activity = new Activity("proxy test"))
                        {
                            SwitchboardTelemetry.TagOriginLabels(activity, id);
                            Check.Equal("n1", activity.GetTagItem("switchboard.origin.label.node_id") as string, "span label");
                            Check.True(activity.GetTagItem("switchboard.origin.label.origin") == null, "reserved key not on span");
                            SwitchboardTelemetry.TagOriginLabels(activity, "unknown-origin");
                            SwitchboardTelemetry.TagOriginLabels(null, id);
                        }

                        List<Sample> plain = Capture(false, () => SwitchboardTelemetry.RecordOriginRequest("plain-" + id, 200, "1.1"));
                        Check.Equal(3, plain.Single(x => x.Name == "switchboard_origin_requests_total").Tags.Count, "unknown origin: no labels added");
                    }
                    finally
                    {
                        SwitchboardTelemetry.ClearSettings();
                    }
                })

                #endregion
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v7 unit: origin Type, HealthFrom, and Labels", cases: cases);
        }

        /// <summary>
        /// Build the integration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Int("TcpOriginDownWhenRefused", "A Tcp origin is healthy while its port accepts connections and down once it refuses them", async ct =>
                {
                    using (TcpEndpointStub stub = new TcpEndpointStub())
                    {
                        ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, configure: s =>
                        {
                            s.Origins.Add(new OriginServer
                            {
                                Identifier = "tcp-1",
                                Hostname = "127.0.0.1",
                                Port = stub.Port,
                                Type = OriginTypeEnum.Tcp,
                                HealthCheckIntervalMs = 1000,
                                UnhealthyThreshold = 2,
                                HealthyThreshold = 1,
                                HealthCheckUrl = "/never-requested"
                            });
                        });
                        try
                        {
                            await h.StartAsync(ct).ConfigureAwait(false);
                            OriginServer tcp = h.Settings.Origins.Single(o => o.Identifier == "tcp-1");
                            await WaitFor(() => tcp.Healthy, "tcp origin healthy").ConfigureAwait(false);
                            Check.True(stub.Accepted > 0, "health check connected");

                            stub.Stop();
                            await WaitFor(() => !tcp.Healthy, "tcp origin down after the port refuses").ConfigureAwait(false);
                            Check.True(!String.IsNullOrEmpty(tcp.LastError), "connection error recorded: " + tcp.LastError);
                            Check.True(h.Settings.Origins[0].Healthy, "http origin unaffected");
                        }
                        finally
                        {
                            h.Dispose();
                        }
                    }
                }),

                Int("TcpOriginSslNoTlsClient", "A Tcp origin with Ssl true and unreadable TLS files is probed by TCP connect, with no TLS client and no TLS warning", async ct =>
                {
                    using (TcpEndpointStub stub = new TcpEndpointStub())
                    {
                        System.Collections.Concurrent.ConcurrentQueue<string> lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
                        LoggingModule logging = new LoggingModule();
                        logging.Settings.EnableConsole = false;
                        logging.Settings.MinimumSeverity = Severity.Debug;
                        logging.MessageLogged += entry =>
                        {
                            if (entry?.Message != null) lines.Enqueue(entry.Message);
                        };

                        SwitchboardSettings settings = new SwitchboardSettings();
                        settings.Origins.Clear();
                        OriginServer tcp = new OriginServer
                        {
                            Identifier = "tcp-ssl",
                            Hostname = "127.0.0.1",
                            Port = stub.Port,
                            Type = OriginTypeEnum.Tcp,
                            Ssl = true,
                            HealthCheckIntervalMs = 1000,
                            UnhealthyThreshold = 2,
                            HealthyThreshold = 1
                        };
                        tcp.Connection.Tls = new OriginTlsSettings { TrustedCaCertificateFile = "/missing/ca.pem" };
                        settings.Origins.Add(tcp);

                        using (HealthCheckService health = new HealthCheckService(settings, logging, new SerializationHelper.Serializer()))
                        {
                            await WaitFor(() => tcp.Healthy, "tcp origin healthy").ConfigureAwait(false);
                            Check.True(stub.Accepted > 0, "probed by TCP connect");
                        }
                        Check.False(lines.Any(l => l.Contains("origin tcp-ssl: ")), "no TLS warning: " + String.Join(" | ", lines.Where(l => l.Contains("tcp-ssl"))));
                    }
                }),

                Int("HttpEndpointSkipsTcpOrigin", "A Tcp origin listed on an HTTP endpoint never receives requests", async ct =>
                {
                    using (TcpEndpointStub stub = new TcpEndpointStub())
                    {
                        ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, configure: s =>
                        {
                            s.Origins.Add(new OriginServer { Identifier = "tcp-1", Hostname = "127.0.0.1", Port = stub.Port, Type = OriginTypeEnum.Tcp, HealthCheckIntervalMs = 1000, HealthyThreshold = 1 });
                            s.Endpoints[0].OriginServers = new List<string> { "tcp-1", "Server 1" };
                        });
                        try
                        {
                            await h.StartAsync(ct).ConfigureAwait(false);
                            for (int i = 0; i < 6; i++)
                            {
                                Resp r = await Send(h, "GET", "/api/users", null).ConfigureAwait(false);
                                Check.Equal(200, r.Status, "request " + i);
                                Check.Equal("Server 1", r.Header("x-sb-origin-id"), "served by the http origin");
                            }
                        }
                        finally
                        {
                            h.Dispose();
                        }
                    }
                }),

                Int("FollowerTracksSource", "A follower runs no health check, goes down with its source, and recovers with it", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, waitForHealthy: false, configure: s =>
                    {
                        s.Origins[1].HealthFrom = "Server 1";
                        s.Endpoints[0].OriginServers = new List<string> { "Server 2" };
                    });
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        OriginServer src = h.Settings.Origins[0];
                        OriginServer follower = h.Settings.Origins[1];
                        await WaitFor(() => src.Healthy, "source healthy").ConfigureAwait(false);
                        Check.True(ReferenceEquals(src, follower.StateOwner), "follower resolved to source");
                        h.Origins[1].ResetCounters();

                        Resp ok = await Send(h, "GET", "/api/users", null).ConfigureAwait(false);
                        Check.Equal(200, ok.Status, "follower serves while source healthy");
                        Check.Equal("Server 2", ok.Header("x-sb-origin-id"), "served by follower");

                        h.Origins[0].HealthStatusCode = 500;
                        await WaitFor(() => !src.Healthy, "source down").ConfigureAwait(false);
                        Check.Equal(502, (await Send(h, "GET", "/api/users", null).ConfigureAwait(false)).Status, "follower out of rotation with its source");

                        h.Origins[0].HealthStatusCode = 200;
                        await WaitFor(() => src.Healthy, "source recovered").ConfigureAwait(false);
                        Check.Equal(200, (await Send(h, "GET", "/api/users", null).ConfigureAwait(false)).Status, "follower back in rotation");
                        Check.Equal(0, h.Origins[1].HealthCheckCount, "follower was never probed");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),

                Int("FollowerFailuresEjectSource", "Passive failures on a follower eject its source, which takes the whole group out of rotation", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, waitForHealthy: false, configure: s =>
                    {
                        s.Origins[0].MaxFailures = 2;
                        s.Origins[0].EjectionDurationMs = 60000;
                        s.Origins[1].HealthFrom = "Server 1";
                        s.Endpoints[0].OriginServers = new List<string> { "Server 2" };
                        s.Endpoints.Add(new ApiEndpoint
                        {
                            Identifier = "src-endpoint",
                            Name = "Source",
                            Unauthenticated = new ApiEndpointGroup
                            {
                                ParameterizedUrls = new Dictionary<string, List<string>> { { "GET", new List<string> { "/v7/source-only" } } }
                            },
                            OriginServers = new List<string> { "Server 1" }
                        });
                    });
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        await WaitFor(() => h.Settings.Origins[0].Healthy, "source healthy").ConfigureAwait(false);
                        Check.Equal(200, (await Send(h, "GET", "/v7/source-only", null).ConfigureAwait(false)).Status, "source serves before");

                        h.Origins[1].ForcedStatusCode = 500;
                        await Send(h, "GET", "/api/users", null).ConfigureAwait(false);
                        await Send(h, "GET", "/api/users", null).ConfigureAwait(false);
                        DateTime? until;
                        lock (h.Settings.Origins[0].Lock) until = h.Settings.Origins[0].EjectedUntilUtc;
                        Check.True(until.HasValue && until.Value > DateTime.UtcNow, "source ejected by follower failures");
                        Check.Equal(502, (await Send(h, "GET", "/v7/source-only", null).ConfigureAwait(false)).Status, "source out of rotation though it serves fine");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),

                Int("ManagementValidation", "The management API rejects bad Labels, HealthFrom, and type mismatches with distinct codes", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true);
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);

                        OriginServerConfig badLabels = new OriginServerConfig("bad-labels") { Hostname = "127.0.0.1", Port = 1 };
                        badLabels.Labels = new Dictionary<string, string> { { "endpoint", "x" } };
                        Resp r1 = await Mgmt(h, "POST", "/origins", badLabels).ConfigureAwait(false);
                        Check.Equal(400, r1.Status, "reserved label");
                        Check.Contains(r1.Body, OriginValidator.InvalidOriginLabelsCode, "labels code");

                        Resp r2 = await Mgmt(h, "POST", "/origins", new OriginServerConfig("ghost-follower") { Hostname = "127.0.0.1", Port = 1, HealthFrom = "ghost" }).ConfigureAwait(false);
                        Check.Equal(400, r2.Status, "missing source");
                        Check.Contains(r2.Body, OriginValidator.InvalidHealthFromCode, "health from code");

                        Resp r3 = await Mgmt(h, "POST", "/origins", new OriginServerConfig("selfish") { Hostname = "127.0.0.1", Port = 1, HealthFrom = "selfish" }).ConfigureAwait(false);
                        Check.Equal(400, r3.Status, "self source");

                        // A database source origin mapped to a database endpoint: settings-file origins cannot be updated or
                        // deleted through the API (L3.7), so the update and delete rules are checked on it.
                        OriginServerConfig source = new OriginServerConfig("db-src") { Hostname = "127.0.0.1", Port = h.Settings.Origins[0].Port };
                        Check.Equal(201, (await Mgmt(h, "POST", "/origins", source).ConfigureAwait(false)).Status, "database source origin");
                        Check.Equal(201, (await Mgmt(h, "POST", "/endpoints", new ApiEndpointConfig("db-ep") { Name = "db-ep", LoadBalancingMode = "RoundRobin" }).ConfigureAwait(false)).Status, "database endpoint");
                        Check.Equal(201, (await Mgmt(h, "POST", "/mappings", new EndpointOriginMapping("db-ep", "db-src")).ConfigureAwait(false)).Status, "database mapping");

                        OriginServerConfig follower = new OriginServerConfig("follower") { Hostname = "127.0.0.1", Port = 2, HealthFrom = "db-src", Type = OriginTypeEnum.Tcp };
                        follower.Labels = new Dictionary<string, string> { { "node_id", "n1" } };
                        Resp created = await Mgmt(h, "POST", "/origins", follower).ConfigureAwait(false);
                        Check.Equal(201, created.Status, "valid follower: " + created.Body);

                        Resp read = await Mgmt(h, "GET", "/origins/" + follower.GUID, null).ConfigureAwait(false);
                        OriginServerConfig back = JsonSerializer.Deserialize<OriginServerConfig>(read.Body, _Json)!;
                        Check.Equal(OriginTypeEnum.Tcp, back.Type, "type round-trip");
                        Check.Equal("db-src", back.HealthFrom, "health from round-trip");
                        Check.Equal("n1", back.Labels["node_id"], "labels round-trip");

                        Resp chain = await Mgmt(h, "POST", "/origins", new OriginServerConfig("chain") { Hostname = "127.0.0.1", Port = 3, HealthFrom = "follower" }).ConfigureAwait(false);
                        Check.Equal(400, chain.Status, "two levels");
                        Check.Contains(chain.Body, "only one level", "chain message");

                        Resp map = await Mgmt(h, "POST", "/mappings", new EndpointOriginMapping("test-endpoint", "follower")).ConfigureAwait(false);
                        Check.Equal(400, map.Status, "tcp origin on an http endpoint");
                        Check.Contains(map.Body, OriginValidator.HttpEndpointRequiresHttpOriginCode, "mapping type code");

                        source.Type = OriginTypeEnum.Tcp;
                        Resp retype = await Mgmt(h, "PUT", "/origins/" + source.GUID, source).ConfigureAwait(false);
                        Check.Equal(400, retype.Status, "mapped origin cannot become Tcp");
                        Check.Contains(retype.Body, OriginValidator.HttpEndpointRequiresHttpOriginCode, "update type code");

                        Resp del = await Mgmt(h, "DELETE", "/origins/" + source.GUID, null).ConfigureAwait(false);
                        Check.Equal(409, del.Status, "source with followers cannot be deleted");
                        Check.Contains(del.Body, OriginValidator.OriginHasHealthFollowersCode, "delete code");

                        Resp validate = await Mgmt(h, "POST", "/config/validate", new ConfigValidationRequest
                        {
                            Origins = new List<OriginServerConfig>
                            {
                                new OriginServerConfig("v-http") { Hostname = "h", Port = 1 },
                                new OriginServerConfig("v-tcp") { Hostname = "h", Port = 2, Type = OriginTypeEnum.Tcp, HealthFrom = "v-missing" }
                            },
                            Mappings = new List<EndpointOriginMapping> { new EndpointOriginMapping("v-ep", "v-tcp") }
                        }).ConfigureAwait(false);
                        Check.Equal(200, validate.Status, "validate");
                        Check.Contains(validate.Body, OriginValidator.HttpEndpointRequiresHttpOriginCode, "validate type code");
                        Check.Contains(validate.Body, OriginValidator.InvalidHealthFromCode, "validate health from code");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),

                Int("ManagementHealthShowsHealthFrom", "The origin health API reports HealthFrom and the source's state for a follower", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2" }, enableManagement: true, waitForHealthy: false, configure: s =>
                    {
                        s.Origins[1].HealthFrom = "Server 1";
                    });
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        await WaitFor(() => h.Settings.Origins[0].Healthy, "source healthy").ConfigureAwait(false);
                        Guid guid = new OriginServerConfig("Server 2").GUID;
                        Resp r = await Mgmt(h, "GET", "/origins/" + guid + "/health", null).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "health: " + r.Body);
                        OriginServerHealthStatus st = JsonSerializer.Deserialize<OriginServerHealthStatus>(r.Body, _Json)!;
                        Check.Equal("Server 1", st.HealthFrom, "health from");
                        Check.True(st.IsHealthy, "source state");
                        Check.True(st.History.Count > 0, "source history");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: IntegrationSuiteId, displayName: "v7 integration: origin Type, HealthFrom, and Labels", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static OriginServer Origin(string id, OriginTypeEnum type = OriginTypeEnum.Http)
        {
            return new OriginServer { Identifier = id, Name = id, Hostname = "127.0.0.1", Port = 9, Type = type };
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
                await Task.Delay(200).ConfigureAwait(false);
            }
        }

        private static Task<long> ScalarAsync(TempDatabase db, string sql)
        {
            return db.ScalarRawAsync(sql);
        }

        private static async Task ExecRawAsync(TempDatabase db, string sql)
        {
            await db.ExecuteRawAsync(sql).ConfigureAwait(false);
        }

        private static List<Sample> Capture(bool pullObservable, Action? record)
        {
            List<Sample> samples = new List<Sample>();
            object gate = new object();

            using (MeterListener listener = new MeterListener())
            {
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.SourceName) l.EnableMeasurementEvents(instrument);
                };
                listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
                {
                    lock (gate) samples.Add(ToSample(instrument.Name, measurement, tags));
                });
                listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, state) =>
                {
                    lock (gate) samples.Add(ToSample(instrument.Name, measurement, tags));
                });
                listener.Start();

                record?.Invoke();
                if (pullObservable) listener.RecordObservableInstruments();
            }

            return samples;
        }

        private static Sample ToSample(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            Sample sample = new Sample { Name = name, Value = value };
            foreach (KeyValuePair<string, object?> tag in tags)
                sample.Tags[tag.Key] = tag.Value?.ToString() ?? "";
            return sample;
        }

        private static Task<Resp> Mgmt(ProxyHarness h, string method, string path, object? body)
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

        private sealed class Sample
        {
            public string Name { get; set; } = "";

            public double Value { get; set; }

            public Dictionary<string, string> Tags { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

            public string? Tag(string key)
            {
                return Tags.TryGetValue(key, out string? value) ? value : null;
            }
        }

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

        // A loopback TCP listener that accepts and closes connections, then refuses them once stopped.
        private sealed class TcpEndpointStub : IDisposable
        {
            private readonly TcpListener _Listener;
            private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
            private int _Accepted;
            private bool _Stopped;

            public TcpEndpointStub()
            {
                Port = TestPorts.Next();
                _Listener = new TcpListener(IPAddress.Loopback, Port);
                _Listener.Start();
                _ = Task.Run(AcceptLoopAsync);
            }

            public int Port { get; }

            public int Accepted => Volatile.Read(ref _Accepted);

            public void Stop()
            {
                if (_Stopped) return;
                _Stopped = true;
                try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
                try { _Listener.Stop(); } catch (SocketException) { }
            }

            public void Dispose()
            {
                Stop();
                _Cts.Dispose();
            }

            private async Task AcceptLoopAsync()
            {
                while (!_Cts.IsCancellationRequested)
                {
                    try
                    {
                        using (TcpClient client = await _Listener.AcceptTcpClientAsync(_Cts.Token).ConfigureAwait(false))
                        {
                            Interlocked.Increment(ref _Accepted);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (SocketException)
                    {
                        return;
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                }
            }
        }

        #endregion
    }
}
