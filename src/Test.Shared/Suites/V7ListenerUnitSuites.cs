namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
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
    /// v7 listener model (L1), the management listener's bind settings (M1), and endpoint listener bindings (L3):
    /// validation rules, JSON round trips, the legacy <c>Webserver</c> alias, route matching by listener, and persistence.
    /// Network-free (database suites use a temporary database on the selected provider).
    /// </summary>
    public static class V7ListenerUnitSuites
    {
        private const string ValidationSuite = "V7_ListenerValidation";
        private const string ModelSuite = "V7_ListenerModel";
        private const string BindingSuite = "V7_EndpointListeners";

        /// <summary>
        /// All suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return new List<TestSuiteDescriptor> { Validation(), Model(), Bindings() }; }
        }

        private static TestSuiteDescriptor Validation()
        {
            string s = ValidationSuite;
            return new TestSuiteDescriptor(s, "v7 listener validation", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "ValidConfiguration", "Two HTTP listeners, a TCP listener, and the management listener on distinct ports are valid", () =>
                {
                    List<ListenerValidationIssue> issues = ListenerValidator.Validate(Listeners(Http("rest", "*", 8000), Http("s3", "*", 8001), Tcp("resp", "0.0.0.0", 6379)), Mgmt(9000));
                    Check.Equal(0, issues.Count, "no errors: " + Join(issues));
                }),
                PolicyTestKit.Case(s, "IdRequired", "A listener without an Id is an error naming the field", () =>
                {
                    ListenerValidationIssue i = Single(ListenerValidator.Validate(Listeners(Http(null, "*", 8000)), Mgmt(9000)));
                    Check.Equal(ListenerValidator.CodeIdRequired, i.Code, "code");
                    Check.Equal("Listeners.Http[0].Id", i.Field, "field");
                }),
                PolicyTestKit.Case(s, "IdInvalid", "An Id with characters other than letters, digits, '-', '_' is an error", () =>
                {
                    foreach (string bad in new[] { "has space", "a.b", "a/b", new string('x', 65) })
                    {
                        ListenerValidationIssue i = Single(ListenerValidator.Validate(Listeners(Http(bad, "*", 8000)), Mgmt(9000)));
                        Check.Equal(ListenerValidator.CodeIdInvalid, i.Code, "code for " + bad);
                    }
                    Check.True(ListenerValidator.IsValidId("rest_1-A"), "letters, digits, '-', '_'");
                }),
                PolicyTestKit.Case(s, "IdDuplicateAcrossLists", "An Id used twice (across Http and Tcp, ignoring case) is an error naming the listener", () =>
                {
                    ListenerValidationIssue i = Single(ListenerValidator.Validate(Listeners(Http("mcp", "*", 8000), Tcp("MCP", "0.0.0.0", 8004)), Mgmt(9000)));
                    Check.Equal(ListenerValidator.CodeIdDuplicate, i.Code, "code");
                    Check.Equal("MCP", i.ListenerId, "listener");
                    Check.Equal("Listeners.Tcp[0].Id", i.Field, "field");
                }),
                PolicyTestKit.Case(s, "PortInvalid", "Ports outside 1 to 65535 are errors, for HTTP and TCP listeners", () =>
                {
                    Check.Equal(ListenerValidator.CodePortInvalid, Single(ListenerValidator.Validate(Listeners(Http("a", "*", 0)), Mgmt(9000))).Code, "http 0");
                    Check.Equal(ListenerValidator.CodePortInvalid, Single(ListenerValidator.Validate(Listeners(Http("a", "*", 70000)), Mgmt(9000))).Code, "http 70000");
                    ListenerValidationIssue tcp = Single(ListenerValidator.Validate(Listeners(Tcp("t", "0.0.0.0", 0)), Mgmt(9000)));
                    Check.Equal(ListenerValidator.CodePortInvalid, tcp.Code, "tcp 0");
                    Check.Equal("Listeners.Tcp[0].Port", tcp.Field, "field");
                }),
                PolicyTestKit.Case(s, "AddressConflict", "Two listeners on the same address and port conflict; a wildcard overlaps every address; different addresses do not", () =>
                {
                    Check.Equal(ListenerValidator.CodeAddressConflict, Single(ListenerValidator.Validate(Listeners(Http("a", "127.0.0.1", 8000), Http("b", "127.0.0.1", 8000)), Mgmt(9000))).Code, "same address");
                    Check.Equal(ListenerValidator.CodeAddressConflict, Single(ListenerValidator.Validate(Listeners(Http("a", "*", 8000), Tcp("b", "10.0.0.1", 8000)), Mgmt(9000))).Code, "wildcard vs address, HTTP vs TCP");
                    Check.Equal(ListenerValidator.CodeAddressConflict, Single(ListenerValidator.Validate(Listeners(Http("a", "localhost", 8000), Http("b", "127.0.0.1", 8000)), Mgmt(9000))).Code, "localhost is 127.0.0.1");
                    Check.Equal(0, ListenerValidator.Validate(Listeners(Http("a", "127.0.0.1", 8000), Http("b", "10.0.0.1", 8000)), Mgmt(9000)).Count, "different addresses");
                    Check.True(ListenerValidator.AddressesOverlap("::", "[::1]"), ":: overlaps");
                    Check.False(ListenerValidator.AddressesOverlap("10.0.0.1", "10.0.0.2"), "distinct");
                }),
                PolicyTestKit.Case(s, "PortProbeAddresses", "The port-in-use probe checks the loopback addresses for a wildcard or localhost bind, else the bind address", () =>
                {
                    foreach (string wildcard in new[] { "*", "+", "0.0.0.0", "::", "[::]", "", "localhost" })
                    {
                        List<string> probed = ListenerPortProbe.AddressesToProbe(wildcard).Select(a => a.ToString()).ToList();
                        Check.Equal("127.0.0.1,::1", String.Join(",", probed), "'" + wildcard + "'");
                    }
                    Check.Equal("10.0.0.1", String.Join(",", ListenerPortProbe.AddressesToProbe("10.0.0.1").Select(a => a.ToString())), "IPv4 address");
                    Check.Equal("::1", String.Join(",", ListenerPortProbe.AddressesToProbe("[::1]").Select(a => a.ToString())), "bracketed IPv6 address");
                    Check.Equal(null, ListenerPortProbe.FindListener("127.0.0.1", 0), "port 0 is not probed");
                }),
                PolicyTestKit.Case(s, "ManagementPortConflict", "The management port may not equal any listener port, whatever the addresses", () =>
                {
                    ListenerValidationIssue i = Single(ListenerValidator.Validate(Listeners(Http("rest", "10.0.0.1", 9000)), Mgmt(9000, "127.0.0.1")));
                    Check.Equal(ListenerValidator.CodeManagementPortConflict, i.Code, "code");
                    Check.Equal("Management.Port", i.Field, "field");
                    Check.Contains(i.Message, "rest", "names the listener");
                    Check.Equal(ListenerValidator.CodeManagementPortConflict, Single(ListenerValidator.Validate(Listeners(Tcp("resp", "0.0.0.0", 9000)), Mgmt(9000))).Code, "TCP listener too");
                }),
                PolicyTestKit.Case(s, "ManagementPortInvalid", "A management port outside 1 to 65535 is an error", () =>
                {
                    Check.Equal(ListenerValidator.CodeManagementPortInvalid, Single(ListenerValidator.Validate(Listeners(), Mgmt(0))).Code, "0");
                    Check.Equal(ListenerValidator.CodeManagementPortInvalid, Single(ListenerValidator.Validate(Listeners(), Mgmt(65536))).Code, "65536");
                }),
                PolicyTestKit.Case(s, "ManagementDisabledSkipsChecks", "With Management.Enable false the management port is not checked", () =>
                {
                    ManagementSettings m = Mgmt(8000);
                    m.Enable = false;
                    Check.Equal(0, ListenerValidator.Validate(Listeners(Http("rest", "*", 8000)), m).Count, "no conflict");
                }),
                PolicyTestKit.Case(s, "HttpListenersRequired", "Endpoints with no HTTP listener is an error naming Listeners.Http and the upgrade guide; no endpoints is fine", () =>
                {
                    ListenerValidationIssue? i = ListenerValidator.CheckHttpListenersPresent(Listeners(Tcp("t", "0.0.0.0", 7000)), 2);
                    Check.True(i != null, "error");
                    Check.Equal(ListenerValidator.CodeHttpListenersRequired, i!.Code, "code");
                    Check.Equal("Listeners.Http", i.Field, "field");
                    Check.Contains(i.Message, "V6_TO_V7_MIGRATION.md", "names the guide");
                    Check.True(ListenerValidator.CheckHttpListenersPresent(Listeners(), 0) == null, "no endpoints");
                    Check.True(ListenerValidator.CheckHttpListenersPresent(Listeners(Http("a", "*", 8000)), 3) == null, "a listener");
                }),
                PolicyTestKit.Case(s, "EndpointWarnings", "Warnings: an endpoint whose listeners are all absent (inactive here), one absent listener, and a listener with no endpoint", () =>
                {
                    ListenersSettings l = Listeners(Http("rest", "*", 8000), Http("s3", "*", 8001), Http("ws", "*", 8002));
                    List<KeyValuePair<string, List<string>>> eps = new List<KeyValuePair<string, List<string>>>
                    {
                        new KeyValuePair<string, List<string>>("ep-rest", new List<string> { "rest", "mcp" }),
                        new KeyValuePair<string, List<string>>("ep-tcp", new List<string> { "resp" }),
                        new KeyValuePair<string, List<string>>("ep-s3", new List<string> { "S3" })
                    };
                    List<ListenerValidationIssue> w = ListenerValidator.EndpointWarnings(l, eps);
                    Check.True(w.All(x => x.IsWarning), "all warnings");
                    Check.True(w.Any(x => x.Code == ListenerValidator.CodeEndpointListenersNotFound && x.EndpointId == "ep-tcp"), "inactive endpoint: " + Join(w));
                    Check.True(w.Any(x => x.Code == ListenerValidator.CodeEndpointListenerNotFound && x.EndpointId == "ep-rest" && x.ListenerId == "mcp"), "one missing listener");
                    Check.True(w.Any(x => x.Code == ListenerValidator.CodeListenerWithoutEndpoints && x.ListenerId == "ws"), "listener without endpoints");
                    Check.False(w.Any(x => x.ListenerId == "s3"), "case-insensitive match serves s3");

                    eps.Add(new KeyValuePair<string, List<string>>("ep-all", new List<string>()));
                    Check.False(ListenerValidator.EndpointWarnings(l, eps).Any(x => x.Code == ListenerValidator.CodeListenerWithoutEndpoints), "an empty list serves every listener");
                }),
                PolicyTestKit.Case(s, "EndpointListenerIds", "PolicyValidator rejects invalid, duplicate, and too many endpoint listener IDs but not unknown ones", () =>
                {
                    Check.Equal(0, PolicyValidator.ValidateEndpointListeners(new List<string> { "rest", "not-on-this-instance" }).Count, "unknown is fine");
                    Check.Equal(1, PolicyValidator.ValidateEndpointListeners(new List<string> { "bad id" }).Count, "invalid");
                    Check.Equal(1, PolicyValidator.ValidateEndpointListeners(new List<string> { "a", "A" }).Count, "duplicate");
                    List<string> many = Enumerable.Range(0, PolicyValidator.MaxListeners + 1).Select(n => "l" + n).ToList();
                    Check.True(PolicyValidator.ValidateEndpointListeners(many).Count >= 1, "too many");
                })
            });
        }

        private static TestSuiteDescriptor Model()
        {
            string s = ModelSuite;
            return new TestSuiteDescriptor(s, "v7 listener settings model", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "JsonRoundTrip", "Listeners (HTTP with Watson protocol and TLS options, TCP) and the management bind settings survive a settings JSON round trip", () =>
                {
                    SwitchboardSettings original = new SwitchboardSettings();
                    HttpListenerSettings rest = new HttpListenerSettings("rest", "*", 8000);
                    rest.Protocols.EnableHttp2 = true;
                    rest.Ssl.MutuallyAuthenticate = true;
                    rest.IO.MaxRequests = 77;
                    original.Listeners.Http.Add(rest);
                    original.Listeners.Tcp.Add(new TcpListenerSettings { Id = "resp", IpAddress = "10.1.2.3", Port = 6379, Backlog = 100, MaxConnections = 5000, KeepAlive = false, KeepAliveTimeSeconds = 30, KeepAliveIntervalSeconds = 5, NoDelay = false });
                    original.Listeners.ShutdownTimeoutMs = 2500;
                    original.Management.Hostname = "127.0.0.1";
                    original.Management.Port = 9100;
                    string json = IntegrationSupport.Json.SerializeJson(original, false);
                    Check.False(json.Contains("PortSpecified"), "specified flags are not serialized");
                    SwitchboardSettings back = IntegrationSupport.Json.DeserializeJson<SwitchboardSettings>(json);
                    HttpListenerSettings h = back.Listeners.Http.Single();
                    Check.Equal("rest", h.Id, "id");
                    Check.Equal("*", h.Hostname, "hostname");
                    Check.Equal(8000, h.Port, "port");
                    Check.True(h.Protocols.EnableHttp2, "protocols pass through");
                    Check.True(h.Ssl.MutuallyAuthenticate, "ssl passes through");
                    Check.Equal(77, h.IO.MaxRequests, "io passes through");
                    TcpListenerSettings t = back.Listeners.Tcp.Single();
                    Check.Equal("resp", t.Id, "tcp id");
                    Check.Equal("10.1.2.3", t.IpAddress, "tcp address");
                    Check.Equal(6379, t.Port, "tcp port");
                    Check.Equal(100, t.Backlog, "backlog");
                    Check.Equal(5000, t.MaxConnections, "max connections");
                    Check.False(t.KeepAlive, "keepalive");
                    Check.Equal(30, t.KeepAliveTimeSeconds, "keepalive time");
                    Check.Equal(5, t.KeepAliveIntervalSeconds, "keepalive interval");
                    Check.False(t.NoDelay, "nodelay");
                    Check.Equal(2500, back.Listeners.ShutdownTimeoutMs, "shutdown timeout");
                    Check.Equal("127.0.0.1", back.Management.Hostname, "management hostname");
                    Check.Equal(9100, back.Management.Port, "management port");
                    Check.True(back.Management.PortSpecified, "port from the file counts as specified");
                    Check.True(back.Webserver == null, "no Webserver section written or read");
                }),
                PolicyTestKit.Case(s, "TargetConfigurationParses", "The plan's target sb.json (PepperX layout) parses into four HTTP and two TCP listeners", () =>
                {
                    string json = "{ \"Management\": { \"Hostname\": \"*\", \"Port\": 9000, \"Ssl\": { \"Enable\": false } },"
                        + " \"Listeners\": { \"Http\": ["
                        + " { \"Id\": \"rest\", \"Hostname\": \"*\", \"Port\": 8000, \"Ssl\": { \"Enable\": false } },"
                        + " { \"Id\": \"s3\", \"Hostname\": \"*\", \"Port\": 8001 }, { \"Id\": \"ws\", \"Hostname\": \"*\", \"Port\": 8002 },"
                        + " { \"Id\": \"mcp\", \"Hostname\": \"*\", \"Port\": 8003 } ],"
                        + " \"Tcp\": [ { \"Id\": \"mcp-tcp\", \"IpAddress\": \"0.0.0.0\", \"Port\": 8004, \"MaxConnections\": 10000, \"KeepAlive\": true },"
                        + " { \"Id\": \"resp\", \"IpAddress\": \"0.0.0.0\", \"Port\": 6379, \"MaxConnections\": 10000, \"KeepAlive\": true } ] } }";
                    SwitchboardSettings settings = IntegrationSupport.Json.DeserializeJson<SwitchboardSettings>(json);
                    Check.Equal(4, settings.Listeners.Http.Count, "http listeners");
                    Check.Equal(2, settings.Listeners.Tcp.Count, "tcp listeners");
                    Check.Equal("mcp", settings.Listeners.Http[3].Id, "fourth http id");
                    Check.Equal(10000, settings.Listeners.Tcp[1].MaxConnections, "tcp max connections");
                    Check.Equal(0, ListenerValidator.Validate(settings.Listeners, settings.Management).Count, "valid");
                }),
                PolicyTestKit.Case(s, "TcpDefaultsAndClamps", "TcpListenerSettings defaults and clamps", () =>
                {
                    TcpListenerSettings t = new TcpListenerSettings();
                    Check.Equal("0.0.0.0", t.IpAddress, "address default");
                    Check.Equal(512, t.Backlog, "backlog default");
                    Check.Equal(0, t.MaxConnections, "no limit by default");
                    Check.True(t.KeepAlive, "keepalive default");
                    Check.True(t.NoDelay, "nodelay default");
                    t.Backlog = 0;
                    t.MaxConnections = -5;
                    t.KeepAliveTimeSeconds = 0;
                    t.KeepAliveIntervalSeconds = 100000;
                    t.IpAddress = " ";
                    Check.Equal(1, t.Backlog, "backlog clamped");
                    Check.Equal(0, t.MaxConnections, "max connections clamped");
                    Check.Equal(1, t.KeepAliveTimeSeconds, "keepalive time clamped");
                    Check.Equal(600, t.KeepAliveIntervalSeconds, "keepalive interval clamped");
                    Check.Equal("0.0.0.0", t.IpAddress, "empty address reset");
                    ListenersSettings l = new ListenersSettings { Http = null!, Tcp = null!, ShutdownTimeoutMs = -1 };
                    Check.True(l.Http != null && l.Tcp != null, "lists never null");
                    Check.Equal(0, l.ShutdownTimeoutMs, "shutdown timeout clamped");
                }),
                PolicyTestKit.Case(s, "LegacyWebserverAlias", "A Webserver section sets the management bind settings and returns the deprecation warning", () =>
                {
                    SwitchboardSettings settings = IntegrationSupport.Json.DeserializeJson<SwitchboardSettings>(
                        "{ \"Webserver\": { \"Hostname\": \"127.0.0.1\", \"Port\": 8000, \"Ssl\": { \"Enable\": false } } }");
                    string? warning = settings.ApplyLegacyWebserver();
                    Check.True(warning != null, "warning");
                    Check.Contains(warning!, "Management.Port", "names the replacement");
                    Check.Contains(warning!, "V6_TO_V7_MIGRATION.md", "names the guide");
                    Check.Equal(8000, settings.Management.Port, "port from Webserver");
                    Check.Equal("127.0.0.1", settings.Management.Hostname, "hostname from Webserver");
                    Check.True(ReferenceEquals(settings.Webserver.Ssl, settings.Management.Ssl), "ssl from Webserver");
                    WatsonWebserver.Core.WebserverSettings web = settings.BuildManagementWebserverSettings();
                    Check.Equal(8000, web.Port, "management web server port");
                    Check.True(ReferenceEquals(settings.Management.Ssl, web.Ssl), "TLS settings shared");
                    Check.True(new SwitchboardSettings().ApplyLegacyWebserver() == null, "no warning without the section");
                }),
                PolicyTestKit.Case(s, "LegacyWebserverManagementWins", "When both sections set a port, Management.Port wins and the warning says so", () =>
                {
                    SwitchboardSettings settings = IntegrationSupport.Json.DeserializeJson<SwitchboardSettings>(
                        "{ \"Management\": { \"Port\": 9100 }, \"Webserver\": { \"Hostname\": \"127.0.0.1\", \"Port\": 8000 } }");
                    string? warning = settings.ApplyLegacyWebserver();
                    Check.Equal(9100, settings.Management.Port, "management wins");
                    Check.Equal("127.0.0.1", settings.Management.Hostname, "unset hostname still taken from Webserver");
                    Check.Contains(warning!, "Management.Port (9100)", "warning names the winner");
                    Check.Contains(warning!, "Webserver.Port (8000)", "warning names the ignored port");
                }),
                PolicyTestKit.Case(s, "ManagementBindDefaults", "Management bind defaults: *, 9000, TLS off, not specified", () =>
                {
                    ManagementSettings m = new ManagementSettings();
                    Check.Equal("*", m.Hostname, "hostname");
                    Check.Equal(9000, m.Port, "port");
                    Check.False(m.Ssl.Enable, "tls off");
                    Check.False(m.PortSpecified || m.HostnameSpecified || m.SslSpecified, "nothing specified");
                    m.Hostname = "";
                    m.Ssl = null!;
                    Check.Equal("*", m.Hostname, "empty hostname resets");
                    Check.True(m.Ssl != null, "null ssl resets");
                }),
                PolicyTestKit.Case(s, "HeaderTemplateListener", "The {listener} header template variable is the request's listener Id", () =>
                {
                    RequestFacts facts = PolicyTestKit.Facts();
                    facts.ListenerId = "s3";
                    Check.Equal("via-s3", HeaderTemplate.Expand("via-{listener}", facts), "rendered");
                })
            });
        }

        private static TestSuiteDescriptor Bindings()
        {
            string s = BindingSuite;
            return new TestSuiteDescriptor(s, "v7 endpoints bound to listeners", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "ServesListener", "An endpoint serves the listeners it names (ignoring case); an empty list serves every listener", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Listeners = new List<string> { "s3" } };
                    Check.True(ep.ServesListener("s3"), "named");
                    Check.True(ep.ServesListener("S3"), "case-insensitive");
                    Check.False(ep.ServesListener("rest"), "other listener");
                    Check.True(ep.ServesListener(null!), "no listener context");
                    Check.True(new ApiEndpoint().ServesListener("rest"), "empty list serves all");
                    ep.Listeners = null!;
                    Check.True(ep.Listeners != null && ep.Listeners.Count == 0, "null list reset");
                }),
                PolicyTestKit.Case(s, "RouteMatchingByListener", "The same path on two listeners matches each listener's endpoint; an endpoint bound elsewhere never matches", () =>
                {
                    List<ApiEndpoint> eps = new List<ApiEndpoint>
                    {
                        Ep("ep-rest", "/{*path}", "rest"),
                        Ep("ep-s3", "/{*path}", "s3"),
                        Ep("ep-only-s3", "/bucket", "s3")
                    };
                    Check.Equal("ep-rest", Match(eps, "/x", "rest"), "rest");
                    Check.Equal("ep-s3", Match(eps, "/x", "s3"), "s3");
                    Check.Equal("ep-only-s3", Match(eps, "/bucket", "s3"), "specific route within s3");
                    Check.Equal("ep-rest", Match(eps, "/bucket", "rest"), "s3-only endpoint not considered on rest");
                    Check.True(Match(eps, "/x", "mcp") == null, "no endpoint for mcp");
                    eps.Add(Ep("ep-any", "/{*path}"));
                    Check.Equal("ep-any", Match(eps, "/x", "mcp"), "empty list serves mcp");
                }),
                PolicyTestKit.AsyncCase(s, "Persistence", "Listeners are stored and read back by the database driver; an endpoint without them reads back empty", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("bound") { Listeners = new List<string> { "rest", "s3" } }).ConfigureAwait(false);
                        await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("unbound")).ConfigureAwait(false);
                        ApiEndpointConfig? bound = await db.Client.ApiEndpoints.GetByIdentifierAsync("bound").ConfigureAwait(false);
                        ApiEndpointConfig? unbound = await db.Client.ApiEndpoints.GetByIdentifierAsync("unbound").ConfigureAwait(false);
                        Check.Equal("rest,s3", String.Join(",", bound!.Listeners), "stored");
                        Check.Equal(0, unbound!.Listeners.Count, "empty");
                        bound.Listeners = new List<string> { "ws" };
                        await db.Client.ApiEndpoints.UpdateAsync(bound).ConfigureAwait(false);
                        Check.Equal("ws", String.Join(",", (await db.Client.ApiEndpoints.GetByIdentifierAsync("bound").ConfigureAwait(false))!.Listeners), "updated");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),
                PolicyTestKit.AsyncCase(s, "MigrationAddsColumn", "A database created before v7 (no listeners column) gains the column at startup and its rows read back empty", async () =>
                {
                    TestDatabaseLease lease = await TestDatabaseLease.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        IDatabaseDriver first = lease.CreateDriver();
                        await first.OpenAsync().ConfigureAwait(false);
                        await first.InitializeSchemaAsync().ConfigureAwait(false);
                        Switchboard.Core.Client.SwitchboardClient c1 = new Switchboard.Core.Client.SwitchboardClient(first);
                        await c1.ApiEndpoints.CreateAsync(new ApiEndpointConfig("old")).ConfigureAwait(false);
                        await lease.ExecuteRawAsync("ALTER TABLE api_endpoints DROP COLUMN listeners").ConfigureAwait(false);
                        first.Dispose();
                        TestDatabaseLease.ClearPools();

                        IDatabaseDriver second = lease.CreateDriver();
                        await second.OpenAsync().ConfigureAwait(false);
                        await second.InitializeSchemaAsync().ConfigureAwait(false);
                        await second.InitializeSchemaAsync().ConfigureAwait(false);
                        Switchboard.Core.Client.SwitchboardClient c2 = new Switchboard.Core.Client.SwitchboardClient(second);
                        ApiEndpointConfig? old = await c2.ApiEndpoints.GetByIdentifierAsync("old").ConfigureAwait(false);
                        Check.True(old != null && old.Listeners.Count == 0, "existing row reads back with an empty list");
                        second.Dispose();
                        Check.Equal(1L, await lease.CountColumnsAsync("api_endpoints", "listeners").ConfigureAwait(false), "column added once");
                    }
                    finally
                    {
                        TestDatabaseLease.ClearPools();
                        lease.Dispose();
                    }
                }),
                PolicyTestKit.AsyncCase(s, "ImportAndReload", "Settings import writes an endpoint's Listeners, and configuration reload projects them onto the live endpoint", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        SwitchboardSettings file = new SwitchboardSettings();
                        file.Origins.Add(new OriginServer { Identifier = "o1", Name = "o1", Hostname = "127.0.0.1", Port = 1 });
                        ApiEndpoint ep = V6IntKit.Endpoint("ep-s3", "o1", "/bucket");
                        ep.Listeners = new List<string> { "s3" };
                        file.Endpoints.Add(ep);
                        SettingsImportService import = new SettingsImportService(file, db.Client, Quiet());
                        await import.ImportAsync().ConfigureAwait(false);
                        ApiEndpointConfig? stored = await db.Client.ApiEndpoints.GetByIdentifierAsync("ep-s3").ConfigureAwait(false);
                        Check.Equal("s3", String.Join(",", stored!.Listeners), "imported");

                        SwitchboardSettings live = new SwitchboardSettings();
                        using (ConfigurationReloadService reload = new ConfigurationReloadService(live, db.Client, Quiet()))
                        {
                            await reload.ReloadAsync().ConfigureAwait(false);
                        }
                        ApiEndpoint? projected = live.Endpoints.FirstOrDefault(e => e.Identifier == "ep-s3");
                        Check.True(projected != null, "projected");
                        Check.Equal("s3", String.Join(",", projected!.Listeners), "listeners projected");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                })
            });
        }

        private static ApiEndpoint Ep(string id, string path, params string[] listeners)
        {
            ApiEndpoint ep = V6IntKit.Endpoint(id, "o1", path);
            ep.Listeners = new List<string>(listeners);
            return ep;
        }

        private static string? Match(List<ApiEndpoint> eps, string path, string listener)
        {
            RequestFacts facts = PolicyTestKit.Facts();
            facts.ListenerId = listener;
            return RouteMatcher.FindEndpoint(eps, "GET", path, facts)?.Endpoint.Identifier;
        }

        private static LoggingModule Quiet()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        private static ListenersSettings Listeners(params object[] listeners)
        {
            ListenersSettings l = new ListenersSettings();
            foreach (object o in listeners)
            {
                if (o is HttpListenerSettings h) l.Http.Add(h);
                else if (o is TcpListenerSettings t) l.Tcp.Add(t);
            }
            return l;
        }

        private static HttpListenerSettings Http(string? id, string host, int port)
        {
            HttpListenerSettings h = new HttpListenerSettings { Id = id, Hostname = host };
            h.Port = port;
            return h;
        }

        private static TcpListenerSettings Tcp(string id, string address, int port)
        {
            return new TcpListenerSettings { Id = id, IpAddress = address, Port = port };
        }

        private static ManagementSettings Mgmt(int port, string host = "*")
        {
            return new ManagementSettings { Hostname = host, Port = port };
        }

        private static ListenerValidationIssue Single(List<ListenerValidationIssue> issues)
        {
            Check.Equal(1, issues.Count, "exactly one issue: " + Join(issues));
            return issues[0];
        }

        private static string Join(IEnumerable<ListenerValidationIssue> issues)
        {
            return String.Join(" | ", issues.Select(i => i.ToString()));
        }
    }
}
