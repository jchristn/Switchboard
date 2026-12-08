namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 items T1 to T5 and P1 (TCP proxy). The unit suite covers the model, validation codes, the PROXY protocol v2
    /// header (byte-exact against hand-built bytes), origin selection and passive ejection, the reload signature, storage
    /// and enumeration of <c>tcp_endpoints</c>, the configuration reload, settings import, and the metric names. The
    /// integration suite (<c>V7TcpSuites.Integration.cs</c>) relays over real sockets on loopback.
    /// </summary>
    public static partial class V7TcpSuites
    {
        #region Private-Members

        private const string UnitSuiteId = "V7Unit_Tcp";

        private static readonly LoggingModule _Logging = CreateQuietLogging();

        #endregion

        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get { return new List<TestSuiteDescriptor> { UnitSuite() }; }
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

                Sync("ModelDefaultsAndClamps", "TcpEndpoint defaults and clamps its timeouts", () =>
                {
                    TcpEndpoint e = new TcpEndpoint();
                    Check.Equal("", e.Identifier, "identifier");
                    Check.True(e.Listener == null, "listener");
                    Check.Equal(LoadBalancingMode.RoundRobin, e.LoadBalancing, "mode");
                    Check.Equal(5000, e.ConnectTimeoutMs, "connect");
                    Check.Equal(0, e.IdleTimeoutMs, "idle");
                    Check.Equal(0L, e.MaxConnectionLifetimeMs, "lifetime");
                    Check.Equal(30000, e.DrainTimeoutMs, "drain");
                    Check.Equal(TcpProxyProtocolEnum.None, e.ProxyProtocol, "proxy protocol");
                    e.ConnectTimeoutMs = 1;
                    Check.Equal(100, e.ConnectTimeoutMs, "connect min");
                    e.IdleTimeoutMs = -5;
                    Check.Equal(0, e.IdleTimeoutMs, "idle min");
                    e.MaxConnectionLifetimeMs = long.MaxValue;
                    Check.Equal(604800000L, e.MaxConnectionLifetimeMs, "lifetime max");
                    e.DrainTimeoutMs = int.MaxValue;
                    Check.Equal(3600000, e.DrainTimeoutMs, "drain max");
                    e.Listener = "  ";
                    Check.True(e.Listener == null, "blank listener is null");
                    e.OriginServers = null!;
                    Check.Equal(0, e.OriginServers.Count, "null origins");
                    e.IpFilter = null!;
                    Check.False(e.IpFilter.Enabled, "null filter");
                }),

                Sync("JsonRoundTrip", "A settings-file TCP endpoint reads enums as strings and round-trips", () =>
                {
                    string json = "{\"Identifier\":\"redis\",\"Listener\":\"tcp1\",\"OriginServers\":[\"r1\",\"r2\"],\"LoadBalancing\":\"LeastConnections\","
                        + "\"ProxyProtocol\":\"V2\",\"IpFilter\":{\"Enabled\":true,\"Mode\":\"Deny\",\"Cidrs\":[\"10.0.0.0/8\"]}}";
                    TcpEndpoint e = JsonSerializer.Deserialize<TcpEndpoint>(json)!;
                    Check.Equal("redis", e.Identifier, "id");
                    Check.Equal(LoadBalancingMode.LeastConnections, e.LoadBalancing, "mode");
                    Check.Equal(TcpProxyProtocolEnum.V2, e.ProxyProtocol, "proxy");
                    Check.Equal(IpFilterModeEnum.Deny, e.IpFilter.Mode, "filter mode");
                    string back = JsonSerializer.Serialize(e);
                    Check.Contains(back, "\"LoadBalancing\":\"LeastConnections\"", "mode as string");
                    Check.Contains(back, "\"ProxyProtocol\":\"V2\"", "proxy as string");
                    SwitchboardSettings settings = JsonSerializer.Deserialize<SwitchboardSettings>("{\"TcpEndpoints\":[" + json + "]}")!;
                    Check.Equal(1, settings.TcpEndpoints.Count, "settings list");
                }),

                Sync("SignatureCoversEveryField", "The reload signature changes when any field changes", () =>
                {
                    List<Action<TcpEndpoint>> edits = new List<Action<TcpEndpoint>>
                    {
                        e => e.Name = "other",
                        e => e.Listener = "tcp2",
                        e => e.OriginServers = new List<string> { "a", "c" },
                        e => e.LoadBalancing = LoadBalancingMode.Random,
                        e => e.ConnectTimeoutMs = 999,
                        e => e.IdleTimeoutMs = 999,
                        e => e.MaxConnectionLifetimeMs = 999,
                        e => e.DrainTimeoutMs = 999,
                        e => e.IpFilter.Enabled = true,
                        e => e.IpFilter.Mode = IpFilterModeEnum.Deny,
                        e => e.IpFilter.Cidrs = new List<string> { "10.0.0.1" },
                        e => e.ProxyProtocol = TcpProxyProtocolEnum.V2,
                        e => e.History = new HistoryPolicy { SampleRate = 0.5 }
                    };
                    Check.Equal(13, edits.Count, "one edit per configurable field besides Identifier");
                    foreach (Action<TcpEndpoint> edit in edits)
                    {
                        TcpEndpoint a = Endpoint("ep", "tcp1", "a", "b");
                        TcpEndpoint b = a.Clone();
                        edit(b);
                        Check.True(a.Signature() != b.Signature(), "signature changed: " + b.Signature());
                    }
                    TcpEndpoint original = Endpoint("ep", "tcp1", "a");
                    original.IpFilter.Cidrs.Add("10.0.0.0/8");
                    TcpEndpoint copy = original.Clone();
                    copy.IpFilter.Cidrs.Add("11.0.0.0/8");
                    Check.Equal(1, original.IpFilter.Cidrs.Count, "clone copies the filter");
                }),

                #endregion

                #region Validation

                Sync("ValidatorAcceptsValid", "A valid endpoint has no issues", () =>
                {
                    List<ListenerValidationIssue> issues = TcpEndpointValidator.Validate(Endpoint("ep", "tcp1", "t1"), Listeners(), Types(), null, false);
                    Check.Equal(0, issues.Count, "issues: " + String.Join(" | ", issues.Select(i => i.Code)));
                }),

                Sync("ValidatorCodes", "Each TCP endpoint rule has its own error code", () =>
                {
                    List<string> codes = new List<string>();
                    codes.Add(Single(new TcpEndpoint { Listener = "tcp1", OriginServers = new List<string> { "t1" } }, null, TcpEndpointValidator.CodeIdentifierInvalid));
                    codes.Add(Single(Endpoint("ep", null, "t1"), null, TcpEndpointValidator.CodeListenerRequired));
                    codes.Add(Single(Endpoint("ep", "nope", "t1"), null, TcpEndpointValidator.CodeListenerNotFound));
                    codes.Add(Single(Endpoint("ep", "web", "t1"), null, TcpEndpointValidator.CodeListenerNotTcp));
                    codes.Add(Single(Endpoint("ep", "tcp1", "t1"), new List<TcpEndpoint> { Endpoint("other", "TCP1", "t1") }, TcpEndpointValidator.CodeListenerInUse));
                    codes.Add(Single(Endpoint("ep", "tcp1"), null, TcpEndpointValidator.CodeOriginsRequired));
                    codes.Add(Single(Endpoint("ep", "tcp1", "t1", "t1"), null, TcpEndpointValidator.CodeOriginsInvalid));
                    codes.Add(Single(Endpoint("ep", "tcp1", "missing"), null, TcpEndpointValidator.CodeOriginNotFound));
                    codes.Add(Single(Endpoint("ep", "tcp1", "h1"), null, OriginValidator.TcpEndpointRequiresTcpOriginCode));
                    TcpEndpoint weighted = Endpoint("ep", "tcp1", "t1");
                    weighted.LoadBalancing = LoadBalancingMode.Weighted;
                    codes.Add(Single(weighted, null, TcpEndpointValidator.CodeLoadBalancingUnsupported));
                    TcpEndpoint badCidr = Endpoint("ep", "tcp1", "t1");
                    badCidr.IpFilter.Cidrs.Add("not-a-cidr");
                    codes.Add(Single(badCidr, null, TcpEndpointValidator.CodeIpFilterInvalid));
                    Check.Equal(codes.Count, codes.Distinct().Count(), "distinct codes");

                    TcpEndpoint many = Endpoint("ep", "tcp1", Enumerable.Range(0, 65).Select(i => "o" + i).ToArray());
                    Check.True(TcpEndpointValidator.Validate(many, Listeners(), null, null, false).Any(i => i.Code == TcpEndpointValidator.CodeOriginsInvalid), "65 origins");
                    foreach (LoadBalancingMode mode in new[] { LoadBalancingMode.PowerOfTwoChoices, LoadBalancingMode.LatencyBased })
                    {
                        TcpEndpoint e = Endpoint("ep", "tcp1", "t1");
                        e.LoadBalancing = mode;
                        Check.True(TcpEndpointValidator.Validate(e, Listeners(), Types(), null, false).Any(i => i.Code == TcpEndpointValidator.CodeLoadBalancingUnsupported), mode + " rejected");
                    }
                }),

                Sync("ListenerMissingIsWarningForValidate", "A listener this instance lacks is a warning in /config/validate and an error in the API", () =>
                {
                    ListenerValidationIssue warn = TcpEndpointValidator.Validate(Endpoint("ep", "elsewhere", "t1"), Listeners(), Types(), null, true).Single();
                    Check.True(warn.IsWarning, "warning");
                    Check.Equal(TcpEndpointValidator.CodeListenerNotFound, warn.Code, "code");
                    ListenerValidationIssue err = TcpEndpointValidator.Validate(Endpoint("ep", "elsewhere", "t1"), Listeners(), Types(), null, false).Single();
                    Check.False(err.IsWarning, "error");
                }),

                #endregion

                #region PROXY-v2

                Sync("ProxyV2Ipv4ByteExact", "The PROXY v2 header for TCP over IPv4 matches the specification byte for byte", () =>
                {
                    byte[] header = ProxyProtocolV2.Build(new IPEndPoint(IPAddress.Parse("192.0.2.10"), 51000), new IPEndPoint(IPAddress.Parse("198.51.100.7"), 6379), null);
                    byte[] expected = Concat(
                        Sig(), new byte[] { 0x21, 0x11, 0x00, 0x0C },
                        new byte[] { 192, 0, 2, 10 }, new byte[] { 198, 51, 100, 7 },
                        new byte[] { 0xC7, 0x38 }, new byte[] { 0x18, 0xEB });
                    CheckBytes(expected, header, "ipv4");
                }),

                Sync("ProxyV2Ipv6WithTlv", "The PROXY v2 header for TCP over IPv6 with the listener TLV matches byte for byte", () =>
                {
                    byte[] header = ProxyProtocolV2.Build(new IPEndPoint(IPAddress.Parse("2001:db8::1"), 443), new IPEndPoint(IPAddress.Parse("2001:db8::2"), 8443), "tcp1");
                    byte[] src = IPAddress.Parse("2001:db8::1").GetAddressBytes();
                    byte[] dst = IPAddress.Parse("2001:db8::2").GetAddressBytes();
                    byte[] expected = Concat(
                        Sig(), new byte[] { 0x21, 0x21, 0x00, 36 + 3 + 4 },
                        src, dst, new byte[] { 0x01, 0xBB }, new byte[] { 0x20, 0xFB },
                        new byte[] { 0xE0, 0x00, 0x04 }, Encoding.ASCII.GetBytes("tcp1"));
                    CheckBytes(expected, header, "ipv6");
                }),

                Sync("ProxyV2MappedAndMixed", "IPv4-mapped addresses are sent as IPv4; a mixed pair is sent as IPv6", () =>
                {
                    byte[] mapped = ProxyProtocolV2.Build(new IPEndPoint(IPAddress.Parse("::ffff:127.0.0.1"), 1), new IPEndPoint(IPAddress.Parse("::ffff:127.0.0.1"), 2), null);
                    Check.Equal((byte)0x11, mapped[13], "mapped is TCP4");
                    Check.Equal(28, mapped.Length, "TCP4 length");
                    byte[] mixed = ProxyProtocolV2.Build(new IPEndPoint(IPAddress.Parse("127.0.0.1"), 1), new IPEndPoint(IPAddress.Parse("::1"), 2), null);
                    Check.Equal((byte)0x21, mixed[13], "mixed is TCP6");
                    Check.Equal(52, mixed.Length, "TCP6 length");
                    Check.Equal(ProxyProtocolV2.ListenerIdTlvType, (byte)0xE0, "TLV in the custom range");
                }),

                #endregion

                #region Selection

                Sync("SelectionRoundRobinAndSkips", "Selection rotates, and skips unhealthy, ejected, draining, full, and non-Tcp origins", () =>
                {
                    OriginServer a = Tcp("a"), b = Tcp("b"), sick = Tcp("sick"), ejected = Tcp("ejected"), drained = Tcp("drained"), full = Tcp("full");
                    OriginServer http = new OriginServer { Identifier = "http", Hostname = "127.0.0.1", Port = 9 };
                    http.Healthy = true;
                    sick.Healthy = false;
                    ejected.EjectedUntilUtc = DateTime.UtcNow.AddMinutes(1);
                    drained.ApplyDrain(true, DateTime.UtcNow);
                    full.MaxParallelRequests = 1;
                    full.TcpConnectionOpened();
                    List<OriginServer> origins = new List<OriginServer> { a, b, sick, ejected, drained, full, http };
                    TcpEndpoint ep = Endpoint("ep", "tcp1", "a", "sick", "ejected", "drained", "full", "http", "b", "unknown");
                    List<string> firsts = new List<string>();
                    for (int i = 0; i < 4; i++)
                    {
                        List<OriginServer> c = TcpOriginSelector.Candidates(ep, origins, DateTime.UtcNow);
                        Check.Equal(2, c.Count, "only a and b");
                        firsts.Add(c[0].Identifier);
                    }
                    Check.Equal(2, firsts.Distinct().Count(), "rotates: " + String.Join(",", firsts));
                }),

                Sync("SelectionLeastConnections", "LeastConnections orders by open TCP connections", () =>
                {
                    OriginServer a = Tcp("a"), b = Tcp("b"), c = Tcp("c");
                    a.TcpConnectionOpened(); a.TcpConnectionOpened();
                    c.TcpConnectionOpened();
                    TcpEndpoint ep = Endpoint("ep", "tcp1", "a", "b", "c");
                    ep.LoadBalancing = LoadBalancingMode.LeastConnections;
                    List<OriginServer> order = TcpOriginSelector.Candidates(ep, new List<OriginServer> { a, b, c }, DateTime.UtcNow);
                    Check.Equal("b,c,a", String.Join(",", order.Select(o => o.Identifier)), "least first");
                }),

                Sync("SelectionRandomAndHealthFrom", "Random returns every eligible origin; a HealthFrom follower uses its source's health", () =>
                {
                    OriginServer src = Tcp("src"), follower = Tcp("follower");
                    follower.HealthFrom = "src";
                    OriginStateResolver.Resolve(new List<OriginServer> { src, follower });
                    src.Healthy = false;
                    follower.Healthy = true;
                    TcpEndpoint ep = Endpoint("ep", "tcp1", "src", "follower");
                    ep.LoadBalancing = LoadBalancingMode.Random;
                    Check.Equal(0, TcpOriginSelector.Candidates(ep, new List<OriginServer> { src, follower }, DateTime.UtcNow).Count, "follower unhealthy with its source");
                    src.Healthy = true;
                    Check.Equal(2, TcpOriginSelector.Candidates(ep, new List<OriginServer> { src, follower }, DateTime.UtcNow, new Random(1)).Count, "both");
                }),

                Sync("PassiveEjectionOnStateOwner", "Connect failures eject the state owner at MaxFailures; a success clears them", () =>
                {
                    OriginServer o = Tcp("o");
                    o.MaxFailures = 2;
                    Check.False(TcpOriginSelector.RecordConnectResult(o, false, null), "first failure");
                    Check.True(TcpOriginSelector.RecordConnectResult(o, false, null), "second failure ejects");
                    Check.True(o.EjectedUntilUtc.HasValue, "ejected");
                    Check.False(TcpOriginSelector.IsAvailableForNewConnections(o, DateTime.UtcNow), "not available");
                    TcpOriginSelector.RecordConnectResult(o, true, null);
                    Check.False(o.EjectedUntilUtc.HasValue, "success clears");
                    o.MaxFailures = 0;
                    for (int i = 0; i < 10; i++) TcpOriginSelector.RecordConnectResult(o, false, null);
                    Check.False(o.EjectedUntilUtc.HasValue, "MaxFailures 0 never ejects");
                }),

                #endregion

                #region Storage

                Db("StorageRoundTrip", "tcp_endpoints stores every field, the origin order, and the IP filter entries", async db =>
                {
                    TcpEndpointConfig c = TcpEndpointConfig.FromEndpoint(Endpoint("ep", "tcp1", "z", "a", "m"));
                    c.Name = "Redis";
                    c.LoadBalancing = LoadBalancingMode.LeastConnections;
                    c.ConnectTimeoutMs = 1234;
                    c.IdleTimeoutMs = 5678;
                    c.MaxConnectionLifetimeMs = 3000000000L;
                    c.DrainTimeoutMs = 4321;
                    c.ProxyProtocol = TcpProxyProtocolEnum.V2;
                    c.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "10.0.0.0/8", "192.168.1.1" } };
                    await db.Client.TcpEndpoints.CreateAsync(c);

                    TcpEndpointConfig? back = await db.Client.TcpEndpoints.GetByIdentifierAsync("ep");
                    Check.True(back != null, "found");
                    Check.Equal(c.Signature(), back!.Signature(), "every field");
                    Check.True(back.ModifiedUtc.HasValue, "modified set");
                    TcpEndpointConfig? byGuid = await db.Client.TcpEndpoints.GetByGuidAsync(c.GUID);
                    Check.True(byGuid != null && byGuid.Identifier == "ep", "by guid");

                    back.OriginServers = new List<string> { "m" };
                    back.IpFilter.Cidrs.Clear();
                    await db.Client.TcpEndpoints.UpdateAsync(back);
                    TcpEndpointConfig? updated = await db.Client.TcpEndpoints.GetByIdentifierAsync("ep");
                    Check.Equal("m", String.Join(",", updated!.OriginServers), "origins replaced");
                    Check.Equal(0, updated.IpFilter.Cidrs.Count, "cidrs replaced");
                    Check.Equal(c.CreatedUtc.ToString("o").Substring(0, 19), updated.CreatedUtc.ToString("o").Substring(0, 19), "created kept");

                    await db.Client.TcpEndpoints.DeleteByIdentifierAsync("ep");
                    Check.False(await db.Client.TcpEndpoints.ExistsByIdentifierAsync("ep"), "deleted");
                    Check.Equal(0, await db.Client.TcpEndpoints.CountAsync(), "count");
                }),

                Db("StorageListenerUnique", "The listener_id column is unique", async db =>
                {
                    await db.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(Endpoint("a", "tcp1", "o")));
                    bool threw = false;
                    try { await db.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(Endpoint("b", "tcp1", "o"))); }
                    catch (System.Data.Common.DbException) { threw = true; }
                    Check.True(threw, "second endpoint on the listener rejected");
                }),

                Db("EnumerationEmpty", "Enumerating no TCP endpoints is an empty final page", async db =>
                {
                    EnumerationResult<TcpEndpointConfig> r = await db.Client.TcpEndpoints.EnumerateAsync(new EnumerationQuery());
                    Check.Equal(0, r.Objects.Count, "objects");
                    Check.Equal(0L, r.TotalRecords, "total");
                    Check.True(r.EndOfResults && r.ContinuationToken == null, "end");
                }),

                Db("EnumerationPagesAndOrderings", "Three pages through skip and through the token, every ordering, and search", async db =>
                {
                    for (int i = 0; i < 9; i++)
                        await db.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(Named("ep" + i, "L" + i, "name-" + (char)('i' - i))));

                    foreach (EnumerationOrderEnum order in Enum.GetValues<EnumerationOrderEnum>())
                    {
                        List<string> bySkip = new List<string>();
                        List<string> byToken = new List<string>();
                        EnumerationQuery tokenQuery = new EnumerationQuery { MaxResults = 3, Ordering = order };
                        for (int page = 0; page < 3; page++)
                        {
                            EnumerationResult<TcpEndpointConfig> s = await db.Client.TcpEndpoints.EnumerateAsync(new EnumerationQuery { MaxResults = 3, Skip = page * 3, Ordering = order });
                            Check.Equal(3, s.Objects.Count, order + " skip page " + page);
                            Check.Equal(9L, s.TotalRecords, "total");
                            bySkip.AddRange(s.Objects.Select(o => o.Identifier));

                            EnumerationResult<TcpEndpointConfig> t = await db.Client.TcpEndpoints.EnumerateAsync(tokenQuery);
                            byToken.AddRange(t.Objects.Select(o => o.Identifier));
                            Check.True(t.Objects.All(o => o.OriginServers.Count == 1), "origins loaded per page");
                            if (page < 2) Check.True(t.ContinuationToken != null, "token");
                            else Check.True(t.EndOfResults, "end after three pages");
                            tokenQuery.ContinuationToken = t.ContinuationToken;
                        }
                        Check.Equal(String.Join(",", bySkip), String.Join(",", byToken), order + " same order");
                        Check.Equal(9, bySkip.Distinct().Count(), order + " no repeats");
                    }

                    EnumerationResult<TcpEndpointConfig> asc = await db.Client.TcpEndpoints.EnumerateAsync(new EnumerationQuery { Ordering = EnumerationOrderEnum.NameAscending });
                    Check.Equal("name-a", asc.Objects[0].Name, "name ascending");
                    EnumerationResult<TcpEndpointConfig> found = await db.Client.TcpEndpoints.EnumerateAsync(new EnumerationQuery { Search = "L7" });
                    Check.Equal("ep7", found.Objects.Single().Identifier, "search by listener");
                }),

                Db("EnumerationPageSizeClamped", "A page holds at most 1000 TCP endpoints", async db =>
                {
                    for (int i = 0; i < 1005; i++)
                        await db.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(Named("ep" + i.ToString("D4"), "L" + i, null)));
                    EnumerationResult<TcpEndpointConfig> r = await db.Client.TcpEndpoints.EnumerateAsync(new EnumerationQuery { MaxResults = 5000 });
                    Check.Equal(1000, r.Objects.Count, "clamped");
                    Check.Equal(5L, r.RecordsRemaining, "remaining");
                }),

                #endregion

                #region Reload-and-Import

                Db("ReloadPicksUpChanges", "The configuration reload adds, changes (IP filter entries included), and removes TCP endpoints", async db =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    settings.TcpEndpoints.Add(Endpoint("file", "tcp0", "o"));
                    ConfigurationReloadService reload = new ConfigurationReloadService(settings, db.Client, _Logging);
                    try
                    {
                        await reload.ReloadAsync();
                        await db.Client.TcpEndpoints.CreateAsync(TcpEndpointConfig.FromEndpoint(Endpoint("db", "tcp1", "o")));
                        Check.True(await reload.ReloadAsync(), "added");
                        Check.Equal("file,db", String.Join(",", settings.TcpEndpoints.Select(t => t.Identifier)), "settings-file first");
                        Check.False(await reload.ReloadAsync(), "unchanged");

                        TcpEndpointConfig stored = (await db.Client.TcpEndpoints.GetByIdentifierAsync("db"))!;
                        stored.IpFilter.Cidrs.Add("10.1.0.0/16");
                        await db.Client.TcpEndpoints.UpdateAsync(stored);
                        Check.True(await reload.ReloadAsync(), "cidr change detected");
                        Check.Equal("10.1.0.0/16", settings.TcpEndpoints.Single(t => t.Identifier == "db").IpFilter.Cidrs.Single(), "cidr applied");

                        await db.Client.TcpEndpoints.DeleteByIdentifierAsync("db");
                        Check.True(await reload.ReloadAsync(), "removed");
                        Check.Equal("file", String.Join(",", settings.TcpEndpoints.Select(t => t.Identifier)), "only the file endpoint");
                    }
                    finally
                    {
                        reload.Dispose();
                    }
                }),

                Db("SettingsImport", "Settings-file TCP endpoints are imported once, with their lists", async db =>
                {
                    SwitchboardSettings settings = new SwitchboardSettings();
                    TcpEndpoint e = Endpoint("imp", "tcp1", "o1", "o2");
                    e.IpFilter.Cidrs.Add("127.0.0.1");
                    settings.TcpEndpoints.Add(e);
                    SettingsImportService import = new SettingsImportService(settings, db.Client, _Logging);
                    Check.True(await import.HasItemsToImportAsync(), "has items");
                    ImportResult first = await import.ImportAsync();
                    Check.Equal(1, first.TcpEndpointsImported, "imported");
                    ImportResult second = await import.ImportAsync();
                    Check.Equal(1, second.TcpEndpointsSkipped, "skipped");
                    TcpEndpointConfig? stored = await db.Client.TcpEndpoints.GetByIdentifierAsync("imp");
                    Check.Equal(e.Signature(), stored!.Signature(), "stored as configured");
                }),

                #endregion

                #region OpenAPI

                Sync("OpenApiDescribesTcpEndpoints", "The management OpenAPI document describes the TCP endpoint routes and schemas", () =>
                {
                    using (JsonDocument doc = JsonDocument.Parse(new SwitchboardOpenApiDocumentGenerator().GenerateManagementApiDocument()))
                    {
                        JsonElement paths = doc.RootElement.GetProperty("paths");
                        JsonElement schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
                        string prefix = paths.EnumerateObject().Select(p => p.Name).First(n => n.EndsWith("/origins", StringComparison.Ordinal));
                        prefix = prefix.Substring(0, prefix.Length - "/origins".Length);
                        foreach (string path in new[] { "/tcp-endpoints", "/tcp-endpoints/enumerate", "/tcp-endpoints/{guid}", "/tcp-endpoints/status", "/tcp-endpoints/status/enumerate" })
                            Check.True(paths.TryGetProperty(prefix + path, out _), "path " + path);
                        foreach (string schema in new[] { "TcpEndpointConfig", "TcpEndpointStatus", "TcpEndpointConfigEnumerationResult", "TcpEndpointStatusEnumerationResult", "IpFilterPolicy" })
                            Check.True(schemas.TryGetProperty(schema, out _), "schema " + schema);
                        Check.True(schemas.GetProperty("OriginServerHealthStatus").GetProperty("properties").TryGetProperty("TcpConnections", out _), "health TcpConnections");
                        string modes = schemas.GetProperty("TcpEndpointConfig").GetProperty("properties").GetProperty("LoadBalancing").GetProperty("enum").ToString();
                        Check.Contains(modes, "LeastConnections", "supported modes listed");
                        Check.False(modes.Contains("Weighted"), "unsupported modes not listed");
                    }
                }),

                #endregion

                #region Telemetry

                Sync("MetricNamesAndLabels", "TCP metrics use the documented names and the listener, endpoint, origin, and outcome labels", () =>
                {
                    List<KeyValuePair<string, Dictionary<string, string>>> seen = new List<KeyValuePair<string, Dictionary<string, string>>>();
                    object gate = new object();
                    using (MeterListener listener = new MeterListener())
                    {
                        listener.InstrumentPublished = (instrument, l) =>
                        {
                            if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name.StartsWith("switchboard_tcp_", StringComparison.Ordinal))
                                l.EnableMeasurementEvents(instrument);
                        };
                        MeasurementCallback<long> onLong = (instrument, value, tags, state) => Capture(seen, gate, instrument.Name, tags);
                        MeasurementCallback<double> onDouble = (instrument, value, tags, state) => Capture(seen, gate, instrument.Name, tags);
                        listener.SetMeasurementEventCallback(onLong);
                        listener.SetMeasurementEventCallback(onDouble);
                        listener.Start();

                        TcpTelemetry.RecordConnection("unit-l", "unit-e", null, TcpTelemetry.Outcome.RejectedFilter);
                        TcpTelemetry.RecordActive("unit-l", "unit-e", "unit-o", 1);
                        TcpTelemetry.RecordActive("unit-l", "unit-e", "unit-o", -1);
                        TcpTelemetry.RecordDuration("unit-l", "unit-e", "unit-o", 1.5, TcpTelemetry.CloseReason.IdleTimeout);
                        System.Diagnostics.TagList bytesTags = TcpTelemetry.BytesTags("unit-l", "unit-e", "unit-o", TcpTelemetry.Direction.ClientToOrigin);
                        TcpTelemetry.RecordBytes(10, in bytesTags);
                        TcpTelemetry.RecordConnectFailure("unit-l", "unit-e", "unit-o", TcpTelemetry.ConnectFailure.Refused);
                    }

                    List<KeyValuePair<string, Dictionary<string, string>>> mine;
                    lock (gate) mine = seen.Where(s => s.Value.TryGetValue("listener", out string? l) && l == "unit-l").ToList();
                    string[] names = { "switchboard_tcp_connections_total", "switchboard_tcp_active_connections", "switchboard_tcp_connection_duration_seconds", "switchboard_tcp_bytes_total", "switchboard_tcp_connect_failures_total" };
                    foreach (string name in names) Check.True(mine.Any(m => m.Key == name), "recorded " + name);
                    Dictionary<string, string> conn = mine.First(m => m.Key == "switchboard_tcp_connections_total").Value;
                    Check.Equal("rejected_filter", conn["outcome"], "outcome");
                    Check.Equal("none", conn["origin"], "no origin");
                    Check.Equal("client_to_origin", mine.First(m => m.Key == "switchboard_tcp_bytes_total").Value["direction"], "direction");
                    Check.Equal("idle_timeout", mine.First(m => m.Key == "switchboard_tcp_connection_duration_seconds").Value["reason"], "reason");
                    Check.Equal("refused", mine.First(m => m.Key == "switchboard_tcp_connect_failures_total").Value["reason"], "failure reason");
                    Check.True(SwitchboardTelemetry.TunnelDurationHistogramNames.Contains("switchboard_tcp_connection_duration_seconds"), "duration uses the tunnel buckets");
                }),

                #endregion
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v7 unit: TCP proxy", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TcpEndpoint Endpoint(string id, string? listener, params string[] origins)
        {
            return new TcpEndpoint { Identifier = id, Listener = listener, OriginServers = origins.ToList() };
        }

        private static TcpEndpoint Named(string id, string listener, string? name)
        {
            TcpEndpoint e = Endpoint(id, listener, "o-" + id);
            e.Name = name;
            return e;
        }

        private static OriginServer Tcp(string id)
        {
            OriginServer o = new OriginServer { Identifier = id, Name = id, Hostname = "127.0.0.1", Port = 9, Type = OriginTypeEnum.Tcp };
            o.Healthy = true;
            return o;
        }

        private static ListenersSettings Listeners()
        {
            ListenersSettings l = new ListenersSettings();
            l.Http.Clear();
            l.Http.Add(new HttpListenerSettings("web", "127.0.0.1", 8000));
            l.Tcp.Add(new TcpListenerSettings { Id = "tcp1", IpAddress = "127.0.0.1", Port = 6379 });
            return l;
        }

        private static Dictionary<string, OriginTypeEnum> Types()
        {
            return new Dictionary<string, OriginTypeEnum>(StringComparer.Ordinal) { { "t1", OriginTypeEnum.Tcp }, { "h1", OriginTypeEnum.Http } };
        }

        private static string Single(TcpEndpoint endpoint, List<TcpEndpoint>? others, string expected)
        {
            List<ListenerValidationIssue> issues = TcpEndpointValidator.Validate(endpoint, Listeners(), Types(), others, false);
            Check.True(issues.Any(i => i.Code == expected), "expected " + expected + ", got " + String.Join(" | ", issues.Select(i => i.Code)));
            return expected;
        }

        private static byte[] Sig()
        {
            return new byte[] { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A };
        }

        private static byte[] Concat(params byte[][] parts)
        {
            return parts.SelectMany(p => p).ToArray();
        }

        private static void CheckBytes(byte[] expected, byte[] actual, string label)
        {
            Check.Equal(BitConverter.ToString(expected), BitConverter.ToString(actual), label);
        }

        private static void Capture(List<KeyValuePair<string, Dictionary<string, string>>> seen, object gate, string name, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> tag in tags) map[tag.Key] = tag.Value?.ToString() ?? "";
            lock (gate) seen.Add(new KeyValuePair<string, Dictionary<string, string>>(name, map));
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

        private static LoggingModule CreateQuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        #endregion
    }
}
