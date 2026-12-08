namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 listeners end to end: the management API on its own listener (M1), one web server per HTTP listener (L2),
    /// endpoints bound to listeners (L3), startup errors, and the database poll on a gateway-only instance (M1.11).
    /// Every listener binds 127.0.0.1 on a port from <see cref="TestPorts"/>.
    /// </summary>
    public static class V7ListenerIntegrationSuites
    {
        private const string ManagementSuite = "V7Int_ManagementListener";
        private const string ListenerSuite = "V7Int_HttpListeners";
        private const string BindingSuite = "V7Int_EndpointListeners";

        /// <summary>
        /// All suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return new List<TestSuiteDescriptor> { Management(), Listeners(), Bindings() }; }
        }

        #region Management

        private static TestSuiteDescriptor Management()
        {
            string s = ManagementSuite;
            return new TestSuiteDescriptor(s, "v7 management listener (integration)", new List<TestCaseDescriptor>
            {
                Case(s, "NotOnGatewayPort", "Management, OpenAPI, and Swagger paths on a gateway listener reach the origin's catch-all route; the management listener serves them", 1,
                    st => CatchAll(st), async h =>
                    {
                        string token = h.Settings.Management.AdminToken ?? "";
                        V6Response gw = await V6IntKit.GetAsync(h, "/_sb/v1.0/endpoints", "Authorization", "Bearer " + token).ConfigureAwait(false);
                        V6IntKit.Status(200, gw, "gateway");
                        Check.Equal("o1", gw.OriginId, "management path proxied to the origin");
                        Check.Equal("o1", (await V6IntKit.GetAsync(h, "/openapi.json").ConfigureAwait(false)).OriginId, "openapi path proxied");
                        Check.Equal("o1", (await V6IntKit.GetAsync(h, "/swagger").ConfigureAwait(false)).OriginId, "swagger path proxied");

                        int before = h.Origins[0].RequestCount;
                        V6Response mgmt = await Mgmt(h, "/_sb/v1.0/endpoints", token).ConfigureAwait(false);
                        V6IntKit.Status(200, mgmt, "management listener");
                        Check.True(mgmt.OriginId == null, "answered by Switchboard");
                        V6Response doc = await Mgmt(h, "/openapi.json", null).ConfigureAwait(false);
                        V6IntKit.Status(200, doc, "openapi on management");
                        Check.Contains(doc.Body, "Switchboard Test API", "the gateway document");
                        V6IntKit.Status(200, await Mgmt(h, "/swagger", null).ConfigureAwait(false), "swagger on management");
                        Check.Equal(before, h.Origins[0].RequestCount, "management listener requests never reach the origin");
                    }, management: true),
                Case(s, "ManagementPathHintOnGateway", "A management, OpenAPI, or Swagger path that matches no gateway route is a 404 naming the management port; other unmatched paths are unchanged", 1,
                    null, async h =>
                    {
                        string token = h.Settings.Management.AdminToken ?? "";
                        string hint = "The management API is served on port " + h.ManagementPort + ", not on this gateway port.";
                        foreach (string path in new[] { "/_sb/v1.0/endpoints", "/_sb/v1.0", "/openapi.json", "/swagger", "/swagger/index.html" })
                        {
                            V6Response r = await V6IntKit.GetAsync(h, path, "Authorization", "Bearer " + token).ConfigureAwait(false);
                            Check.Equal(404, r.Status, path + " status");
                            Check.Contains(r.Body, hint, path + " names the management port");
                            Check.True(r.OriginId == null, path + " answered by Switchboard");
                        }

                        V6Response other = await V6IntKit.GetAsync(h, "/not-a-gateway-route").ConfigureAwait(false);
                        Check.Equal(400, other.Status, "other unmatched path keeps its status");
                        Check.Contains(other.Body, "No matching API endpoint found", "other unmatched path keeps its description");
                        Check.False(other.Body.Contains("management API", StringComparison.Ordinal), "no management hint for other paths");
                        Check.Equal(0, h.Origins[0].RequestCount, "origin not called");
                    }, management: true),
                Case(s, "ManagementPathNoHintWhenDisabled", "With Management.Enable false a management path on a gateway listener keeps the no-route response", 1,
                    null, async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/_sb/v1.0/endpoints").ConfigureAwait(false);
                        Check.Equal(400, r.Status, "no route");
                        Check.False(r.Body.Contains("management API", StringComparison.Ordinal), "no hint for a disabled management API");
                    }),
                Case(s, "LivenessOnEveryListener", "/_sb/health answers on the gateway listener and the management listener", 1, null, async h =>
                {
                    V6Response gw = await V6IntKit.GetAsync(h, "/_sb/health").ConfigureAwait(false);
                    V6Response mg = await Mgmt(h, "/_sb/health", null).ConfigureAwait(false);
                    Check.Equal(200, gw.Status, "gateway");
                    Check.Equal(200, mg.Status, "management");
                    Check.Equal("OK", mg.Body, "body");
                }, management: true),
                Case(s, "UnknownManagementRoute", "An unknown path on the management listener is a 404 and never reaches an origin", 1, st => CatchAll(st), async h =>
                {
                    V6Response r = await Mgmt(h, "/not-a-route", null).ConfigureAwait(false);
                    Check.Equal(404, r.Status, "not found");
                    Check.Equal(0, h.Origins[0].RequestCount, "origin not called");
                }, management: true),
                Case(s, "DisabledStartsNoListener", "With Management.Enable false nothing listens on the management port", 1, null, async h =>
                {
                    bool refused = false;
                    try
                    {
                        await Mgmt(h, "/_sb/health", null).ConfigureAwait(false);
                    }
                    catch (HttpRequestException)
                    {
                        refused = true;
                    }
                    Check.True(refused, "connection refused");
                    Check.Equal(200, (await V6IntKit.GetAsync(h, "/_sb/health").ConfigureAwait(false)).Status, "gateway liveness");
                }),
                Case(s, "LegacyWebserverAlias", "A v6 Webserver section binds the management listener", 1, st =>
                {
                    int port = st.Management.Port;
                    ManagementSettings m = new ManagementSettings { Enable = true, AdminToken = st.Management.AdminToken };
                    st.Management = m;
                    st.Webserver = new WatsonWebserver.Core.WebserverSettings("127.0.0.1", port);
                }, async h =>
                {
                    Check.Equal(h.ManagementPort, h.Settings.Management.Port, "management port taken from Webserver");
                    V6IntKit.Status(200, await Mgmt(h, "/_sb/v1.0/endpoints", h.Settings.Management.AdminToken).ConfigureAwait(false), "management API on the Webserver port");
                }, management: true),
                Case(s, "GatewayOnlyPollsDatabase", "With the management API off, an endpoint added to the database is picked up by the poll (M1.11)", 1, st => st.Endpoints.Clear(), async h =>
                {
                    SwitchboardClient client = OpenClient(h.Database, out IDatabaseDriver driver);
                    try
                    {
                        OriginServerConfig? origin = await client.OriginServers.GetByIdentifierAsync("o1").ConfigureAwait(false);
                        Check.True(origin != null, "origin imported");
                        ApiEndpointConfig ep = await client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("late") { Name = "late" }).ConfigureAwait(false);
                        await client.EndpointRoutes.CreateAsync(new EndpointRoute("late", "GET", "/api/late", requiresAuthentication: false) { EndpointGUID = ep.GUID }).ConfigureAwait(false);
                        await client.EndpointOriginMappings.CreateAsync(new EndpointOriginMapping("late", "o1", 0) { EndpointGUID = ep.GUID, OriginGUID = origin!.GUID }).ConfigureAwait(false);
                    }
                    finally
                    {
                        driver.Dispose();
                    }
                    V6Response r = await PollUntilAsync(() => V6IntKit.GetAsync(h, "/api/late"), x => x.Status == 200, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                    Check.Equal("o1", r.OriginId, "routed after the poll");
                }),
                StartupError(s, "ErrorNoHttpListeners", "Endpoints with no HTTP listener refuse to start, naming Listeners.Http and the upgrade guide",
                    st => st.Listeners.Http.Clear(), false, ex =>
                    {
                        Check.True(ex.Issues.Any(i => i.Code == ListenerValidator.CodeHttpListenersRequired), "code: " + ex.Message);
                        Check.Contains(ex.Message, "Listeners.Http", "names the setting");
                        Check.Contains(ex.Message, "V6_TO_V7_MIGRATION.md", "names the guide");
                    }),
                StartupError(s, "ErrorManagementPortConflict", "A management port equal to a listener port refuses to start",
                    st => st.Management.Port = st.Listeners.Http[0].Port, true, ex =>
                    {
                        Check.True(ex.Issues.Any(i => i.Code == ListenerValidator.CodeManagementPortConflict), "code: " + ex.Message);
                        Check.Contains(ex.Message, "Management.Port", "names the setting");
                    }),
                StartupError(s, "ErrorDuplicateListenerId", "Duplicate listener IDs refuse to start",
                    st => st.Listeners.Http.Add(new HttpListenerSettings("DEFAULT", "127.0.0.1", TestPorts.Next())), false, ex =>
                        Check.True(ex.Issues.Any(i => i.Code == ListenerValidator.CodeIdDuplicate), "code: " + ex.Message))
            });
        }

        #endregion

        #region Listeners

        private static TestSuiteDescriptor Listeners()
        {
            string s = ListenerSuite;
            return new TestSuiteDescriptor(s, "v7 HTTP listeners (integration)", new List<TestCaseDescriptor>
            {
                Case(s, "TwoPorts", "Two HTTP listeners on two ports both serve an unbound endpoint and report their own listener Id", 1, st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("second", "127.0.0.1", TestPorts.Next()));
                    ApiEndpoint ep = V6IntKit.Endpoint("ep", "o1", "/api/who");
                    ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Set, "X-Listener", "{listener}"));
                    Only(st, ep);
                }, async h =>
                {
                    Check.Equal(2, h.Daemon!.Listeners.Count, "two web servers");
                    V6Response a = await V6IntKit.GetAsync(h, "/api/who").ConfigureAwait(false);
                    V6Response b = await V6IntKit.SendUrlAsync(Second(h, "/api/who"), HttpMethod.Get, null, null).ConfigureAwait(false);
                    V6IntKit.Status(200, a, "first");
                    V6IntKit.Status(200, b, "second");
                    Check.Equal("default", a.Header("X-Listener"), "first listener id");
                    Check.Equal("second", b.Header("X-Listener"), "second listener id");
                    Check.Equal(200, (await V6IntKit.SendUrlAsync(Second(h, "/_sb/health"), HttpMethod.Get, null, null).ConfigureAwait(false)).Status, "liveness on the second listener");
                }),
                Case(s, "TlsAndPlain", "One TLS listener and one plain listener serve the same endpoint", 1, st =>
                {
                    HttpListenerSettings tls = new HttpListenerSettings("tls", "127.0.0.1", TestPorts.Next(), true);
                    tls.Ssl.SslCertificate = V6Certificates.Server();
                    st.Listeners.Http.Add(tls);
                    Only(st, V6IntKit.Endpoint("ep", "o1", "/api/x"));
                }, async h =>
                {
                    V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/x").ConfigureAwait(false), "plain");
                    HttpListenerSettings tls = h.Settings.Listeners.Http[1];
                    using (HttpClientHandler handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (req, cert, chain, errors) => true })
                    using (HttpClient client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) })
                    {
                        HttpResponseMessage resp = await client.GetAsync("https://127.0.0.1:" + tls.Port + "/api/x").ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "https");
                    }
                    bool plainRefused = false;
                    try
                    {
                        V6Response r = await V6IntKit.SendUrlAsync("http://127.0.0.1:" + tls.Port + "/api/x", HttpMethod.Get, null, null).ConfigureAwait(false);
                        plainRefused = r.Status != 200;
                    }
                    catch (HttpRequestException)
                    {
                        plainRefused = true;
                    }
                    Check.True(plainRefused, "plain HTTP is not served on the TLS listener");
                }),
                new TestCaseDescriptor(s, "BindFailureNamesListener", "A listener whose port is taken stops startup, names the listener, and the listeners already started are stopped", async ct =>
                {
                    int firstPort = TestPorts.Next();
                    TcpListener blocker = new TcpListener(IPAddress.Loopback, TestPorts.Next());
                    blocker.Start();
                    int busyPort = ((IPEndPoint)blocker.LocalEndpoint).Port;
                    ProxyHarness h = new ProxyHarness(V6IntKit.Names(1), configure: st =>
                    {
                        st.Listeners.Http.Clear();
                        st.Listeners.Http.Add(new HttpListenerSettings("first", "127.0.0.1", firstPort));
                        st.Listeners.Http.Add(new HttpListenerSettings("busy", "127.0.0.1", busyPort));
                    }, waitForHealthy: false);
                    try
                    {
                        ListenerConfigurationException? caught = null;
                        try
                        {
                            await h.StartAsync(ct).ConfigureAwait(false);
                        }
                        catch (ListenerConfigurationException ex)
                        {
                            caught = ex;
                        }
                        Check.True(caught != null, "startup failed");
                        Check.Equal("busy", caught!.ListenerId, "listener id");
                        Check.Contains(caught.Message, "busy", "message names the listener");
                        TcpListener probe = new TcpListener(IPAddress.Loopback, firstPort);
                        probe.Start();
                        probe.Stop();
                    }
                    finally
                    {
                        blocker.Stop();
                        h.Dispose();
                    }
                }),
                PortInUse(s, "PortInUseOnLoopbackStopsWildcard", "A wildcard listener whose port another process serves on 127.0.0.1 stops startup with ListenerPortInUse", IPAddress.Loopback, "*"),
                PortInUse(s, "PortInUseOnWildcardStopsLoopback", "A 127.0.0.1 listener whose port another process serves on the wildcard address stops startup with ListenerPortInUse", IPAddress.Any, "127.0.0.1"),
                PortInUse(s, "PortInUseOnLoopbackStopsLocalhost", "A localhost listener whose port another process serves on 127.0.0.1 stops startup with ListenerPortInUse", IPAddress.Loopback, "localhost"),
                Case(s, "SamePortTwoAddressesStarts", "Listeners of one instance on the same port and different addresses start (no ListenerPortInUse)", 1, st =>
                {
                    TcpListenerSettings tcp = new TcpListenerSettings();
                    tcp.Id = "v6";
                    tcp.IpAddress = "::1";
                    tcp.Port = st.Listeners.Http[0].Port;
                    st.Listeners.Tcp.Add(tcp);
                }, async h =>
                {
                    Check.Equal("127.0.0.1", h.Listener.Hostname, "the HTTP listener binds 127.0.0.1");
                    V6Response r = await V6IntKit.GetAsync(h, "/_sb/health").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "the HTTP listener serves");
                    Check.True(h.Daemon!.Drainables.FindListenerHost("v6")!.IsBound, "the TCP listener on ::1 and the same port is bound");
                }),
                Case(s, "ShutdownStopsEveryListener", "Disposing the daemon stops every listener", 1, st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("second", "127.0.0.1", TestPorts.Next()));
                }, async h =>
                {
                    int second = h.Settings.Listeners.Http[1].Port;
                    int mgmt = h.ManagementPort;
                    h.Daemon!.Dispose();
                    await Task.Delay(200).ConfigureAwait(false);
                    foreach (int port in new[] { h.ProxyPort, second, mgmt })
                    {
                        TcpListener probe = new TcpListener(IPAddress.Loopback, port);
                        probe.Start();
                        probe.Stop();
                    }
                }, management: true)
            });
        }

        #endregion

        #region Bindings

        private static TestSuiteDescriptor Bindings()
        {
            string s = BindingSuite;
            return new TestSuiteDescriptor(s, "v7 endpoints bound to listeners (integration)", new List<TestCaseDescriptor>
            {
                Case(s, "SamePathTwoOrigins", "The same path on two listeners reaches different origins", 2, st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("s3", "127.0.0.1", TestPorts.Next()));
                    Only(st, Bound(V6IntKit.Endpoint("ep-rest", "o1", "/api/obj"), "default"), Bound(V6IntKit.Endpoint("ep-s3", "o2", "/api/obj"), "s3"));
                }, async h =>
                {
                    Check.Equal("o1", (await V6IntKit.GetAsync(h, "/api/obj").ConfigureAwait(false)).OriginId, "default listener");
                    Check.Equal("o2", (await V6IntKit.SendUrlAsync(Second(h, "/api/obj"), HttpMethod.Get, null, null).ConfigureAwait(false)).OriginId, "s3 listener");
                }),
                Case(s, "BoundElsewhereNotServed", "An endpoint bound to s3 does not answer on the default listener", 1, st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("s3", "127.0.0.1", TestPorts.Next()));
                    Only(st, Bound(V6IntKit.Endpoint("ep-s3", "o1", "/api/bucket"), "s3"));
                }, async h =>
                {
                    Check.Equal(400, (await V6IntKit.GetAsync(h, "/api/bucket").ConfigureAwait(false)).Status, "no endpoint on default");
                    Check.Equal(200, (await V6IntKit.SendUrlAsync(Second(h, "/api/bucket"), HttpMethod.Get, null, null).ConfigureAwait(false)).Status, "served on s3");
                }),
                Case(s, "EmptyListServesAll", "An endpoint with no Listeners serves every HTTP listener", 1, st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("s3", "127.0.0.1", TestPorts.Next()));
                    Only(st, V6IntKit.Endpoint("ep", "o1", "/api/any"));
                }, async h =>
                {
                    Check.Equal(200, (await V6IntKit.GetAsync(h, "/api/any").ConfigureAwait(false)).Status, "default");
                    Check.Equal(200, (await V6IntKit.SendUrlAsync(Second(h, "/api/any"), HttpMethod.Get, null, null).ConfigureAwait(false)).Status, "s3");
                }),
                Case(s, "HostRoutingWithinListener", "Host routing still selects between endpoints bound to the same listener", 2, st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("s3", "127.0.0.1", TestPorts.Next()));
                    ApiEndpoint a = Bound(V6IntKit.Endpoint("ep-a", "o1", "/api/h"), "s3");
                    a.Hosts = new List<string> { "a.example.com" };
                    ApiEndpoint b = Bound(V6IntKit.Endpoint("ep-b", "o2", "/api/h"), "s3");
                    b.Hosts = new List<string> { "b.example.com" };
                    Only(st, a, b);
                }, async h =>
                {
                    Check.Equal("o1", (await V6IntKit.SendUrlAsync(Second(h, "/api/h"), HttpMethod.Get, "a.example.com", null).ConfigureAwait(false)).OriginId, "host a");
                    Check.Equal("o2", (await V6IntKit.SendUrlAsync(Second(h, "/api/h"), HttpMethod.Get, "b.example.com", null).ConfigureAwait(false)).OriginId, "host b");
                    Check.Equal(400, (await V6IntKit.GetHostAsync(h, "a.example.com", "/api/h").ConfigureAwait(false)).Status, "not on default");
                }),
                Case(s, "UnknownListenerWarnsAndIsInactive", "An endpoint bound only to an unknown listener is accepted, inactive here, and /config/validate warns", 1, st =>
                {
                    Only(st, Bound(V6IntKit.Endpoint("ep-tcp", "o1", "/api/r"), "resp"));
                }, async h =>
                {
                    Check.Equal(400, (await V6IntKit.GetAsync(h, "/api/r").ConfigureAwait(false)).Status, "inactive");
                    V6Response v = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/config/validate"), HttpMethod.Post, null, null, "Authorization", "Bearer " + h.Settings.Management.AdminToken).ConfigureAwait(false);
                    V6IntKit.Status(200, v, "validate");
                    Check.Contains(v.Body, ListenerValidator.CodeEndpointListenersNotFound, "warning code");
                    Check.Contains(v.Body, ListenerValidator.CodeListenerWithoutEndpoints, "the default listener has no endpoint");
                }, management: true),
                Case(s, "ManagementApiRoundTrip", "Listeners set through the management API on a database endpoint are stored, returned, and applied to routing", 1, st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("s3", "127.0.0.1", TestPorts.Next()));
                    Only(st);
                }, async h =>
                {
                    // Endpoints from the settings file keep their file definition at runtime, so the endpoint lives in the database.
                    SwitchboardClient client = OpenClient(h.Database, out IDatabaseDriver driver);
                    try
                    {
                        OriginServerConfig? origin = await client.OriginServers.GetByIdentifierAsync("o1").ConfigureAwait(false);
                        ApiEndpointConfig created = await client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("ep") { Name = "ep" }).ConfigureAwait(false);
                        await client.EndpointRoutes.CreateAsync(new EndpointRoute("ep", "GET", "/api/m", requiresAuthentication: false) { EndpointGUID = created.GUID }).ConfigureAwait(false);
                        await client.EndpointOriginMappings.CreateAsync(new EndpointOriginMapping("ep", "o1", 0) { EndpointGUID = created.GUID, OriginGUID = origin!.GUID }).ConfigureAwait(false);
                    }
                    finally
                    {
                        driver.Dispose();
                    }
                    await PollUntilAsync(() => V6IntKit.GetAsync(h, "/api/m"), x => x.Status == 200, TimeSpan.FromSeconds(20)).ConfigureAwait(false);

                    string token = "Bearer " + h.Settings.Management.AdminToken;
                    V6Response list = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/endpoints"), HttpMethod.Get, null, null, "Authorization", token).ConfigureAwait(false);
                    V6IntKit.Status(200, list, "list");
                    JsonObject? ep = FindByIdentifier(JsonNode.Parse(list.Body), "ep");
                    Check.True(ep != null, "endpoint listed: " + list.Body);
                    string guid = (ep!["GUID"] ?? ep["guid"])!.GetValue<string>();
                    string url = h.ManagementUrl("/_sb/v1.0/endpoints/" + guid);
                    V6Response get = await V6IntKit.SendUrlAsync(url, HttpMethod.Get, null, null, "Authorization", token).ConfigureAwait(false);
                    V6IntKit.Status(200, get, "get");
                    JsonObject cfg = JsonNode.Parse(get.Body)!.AsObject();
                    Check.True(cfg.ContainsKey("Listeners"), "Listeners in the response: " + get.Body);
                    cfg["Listeners"] = new JsonArray("s3");
                    V6Response put = await V6IntKit.SendUrlAsync(url, HttpMethod.Put, null, cfg.ToJsonString(), "Authorization", token).ConfigureAwait(false);
                    V6IntKit.Status(200, put, "put");
                    Check.Contains(put.Body, "\"s3\"", "returned");
                    cfg["Listeners"] = new JsonArray("bad id");
                    V6Response bad = await V6IntKit.SendUrlAsync(url, HttpMethod.Put, null, cfg.ToJsonString(), "Authorization", token).ConfigureAwait(false);
                    Check.Equal(400, bad.Status, "invalid id rejected");
                    await PollUntilAsync(() => V6IntKit.GetAsync(h, "/api/m"), x => x.Status == 400, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                    Check.Equal(200, (await V6IntKit.SendUrlAsync(Second(h, "/api/m"), HttpMethod.Get, null, null).ConfigureAwait(false)).Status, "s3 still served");
                }, management: true),
                new TestCaseDescriptor(s, "TwoInstancesOneDatabase", "Two instances on one database with different listener sets: the endpoint bound to s3 is served only by the instance that has s3", async ct =>
                {
                    ProxyHarness a = new ProxyHarness(V6IntKit.Names(1), enableManagement: true, configure: st => st.Endpoints.Clear());
                    ProxyHarness? b = null;
                    try
                    {
                        await a.StartAsync(ct).ConfigureAwait(false);
                        TestDatabaseLease db = a.Database;
                        b = new ProxyHarness(new List<string> { "b1" }, configure: st =>
                        {
                            st.Endpoints.Clear();
                            st.Listeners.Http[0].Id = "s3";
                        }, database: db);
                        await b.StartAsync(ct).ConfigureAwait(false);

                        SwitchboardClient client = OpenClient(db, out IDatabaseDriver driver);
                        try
                        {
                            OriginServerConfig? origin = await client.OriginServers.GetByIdentifierAsync("o1").ConfigureAwait(false);
                            ApiEndpointConfig ep = await client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("shared") { Name = "shared", Listeners = new List<string> { "s3" } }).ConfigureAwait(false);
                            await client.EndpointRoutes.CreateAsync(new EndpointRoute("shared", "GET", "/api/shared", requiresAuthentication: false) { EndpointGUID = ep.GUID }).ConfigureAwait(false);
                            await client.EndpointOriginMappings.CreateAsync(new EndpointOriginMapping("shared", "o1", 0) { EndpointGUID = ep.GUID, OriginGUID = origin!.GUID }).ConfigureAwait(false);
                        }
                        finally
                        {
                            driver.Dispose();
                        }

                        ProxyHarness bh = b;
                        V6Response viaB = await PollUntilAsync(() => V6IntKit.GetAsync(bh, "/api/shared"), x => x.Status == 200, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                        Check.Equal("o1", viaB.OriginId, "served by the instance with s3");
                        V6Response v = await PollUntilAsync(
                            () => V6IntKit.SendUrlAsync(a.ManagementUrl("/_sb/v1.0/config/validate"), HttpMethod.Post, null, null, "Authorization", "Bearer " + a.Settings.Management.AdminToken),
                            x => x.Body.Contains(ListenerValidator.CodeEndpointListenersNotFound), TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                        Check.Contains(v.Body, "shared", "warning names the endpoint");
                        Check.Equal(400, (await V6IntKit.GetAsync(a, "/api/shared").ConfigureAwait(false)).Status, "inactive on the instance without s3");
                    }
                    finally
                    {
                        b?.Dispose();
                        a.Dispose();
                    }
                })
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string suiteId, string caseId, string name, int origins, Action<SwitchboardSettings>? configure, Func<ProxyHarness, Task> body, bool management = false)
        {
            return V6IntKit.Case(suiteId, caseId, name, origins, configure, body, management);
        }

        // Another process (a socket in the test) listens on the port at blockerAddress; the harness listener "busy" binds
        // the same port at listenerHost. Startup stops before any listener is bound, naming the listener and the address
        // that answered.
        private static TestCaseDescriptor PortInUse(string suiteId, string caseId, string name, IPAddress blockerAddress, string listenerHost)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, async ct =>
            {
                TcpListener blocker = new TcpListener(blockerAddress, TestPorts.Next());
                blocker.Start();
                int busyPort = ((IPEndPoint)blocker.LocalEndpoint).Port;
                int firstPort = TestPorts.Next();
                ProxyHarness h = new ProxyHarness(V6IntKit.Names(1), configure: st =>
                {
                    st.Listeners.Http.Clear();
                    st.Listeners.Http.Add(new HttpListenerSettings("first", "127.0.0.1", firstPort));
                    st.Listeners.Http.Add(new HttpListenerSettings("busy", listenerHost, busyPort));
                }, waitForHealthy: false);
                try
                {
                    ListenerConfigurationException? caught = null;
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                    }
                    catch (ListenerConfigurationException ex)
                    {
                        caught = ex;
                    }
                    Check.True(caught != null, "startup failed");
                    Check.Equal("busy", caught!.ListenerId, "listener id");
                    Check.Contains(caught.Message, ListenerValidator.CodePortInUse, "code");
                    Check.Contains(caught.Message, "port " + busyPort, "names the port");
                    Check.Contains(caught.Message, ":" + busyPort, "names the address that answered");
                    Check.Contains(caught.Message, "Listeners.Http[1].Port", "names the setting");
                    TcpListener probe = new TcpListener(IPAddress.Loopback, firstPort);
                    probe.Start();
                    probe.Stop();
                }
                finally
                {
                    blocker.Stop();
                    h.Dispose();
                }
            });
        }

        private static TestCaseDescriptor StartupError(string suiteId, string caseId, string name, Action<SwitchboardSettings> configure, bool management, Action<ListenerConfigurationException> verify)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, async ct =>
            {
                ProxyHarness h = new ProxyHarness(V6IntKit.Names(1), enableManagement: management, configure: configure, waitForHealthy: false);
                try
                {
                    ListenerConfigurationException? caught = null;
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                    }
                    catch (ListenerConfigurationException ex)
                    {
                        caught = ex;
                    }
                    Check.True(caught != null, "startup refused");
                    verify(caught!);
                }
                finally
                {
                    h.Dispose();
                }
            });
        }

        private static void CatchAll(SwitchboardSettings st)
        {
            Only(st, V6IntKit.Endpoint("catch-all", "o1", "/{*path}"));
        }

        private static void Only(SwitchboardSettings st, params ApiEndpoint[] endpoints)
        {
            st.Endpoints.Clear();
            st.Endpoints.AddRange(endpoints);
        }

        private static ApiEndpoint Bound(ApiEndpoint ep, params string[] listeners)
        {
            ep.Listeners = new List<string>(listeners);
            return ep;
        }

        private static string Second(ProxyHarness h, string path)
        {
            return "http://127.0.0.1:" + h.Settings.Listeners.Http[1].Port + path;
        }

        private static Task<V6Response> Mgmt(ProxyHarness h, string path, string? token)
        {
            if (token == null) return V6IntKit.SendUrlAsync(h.ManagementUrl(path), HttpMethod.Get, null, null);
            return V6IntKit.SendUrlAsync(h.ManagementUrl(path), HttpMethod.Get, null, null, "Authorization", "Bearer " + token);
        }

        private static JsonObject? FindByIdentifier(JsonNode? node, string identifier)
        {
            if (node is JsonObject obj)
            {
                JsonNode? id = obj["Identifier"] ?? obj["identifier"];
                if (id is JsonValue v && v.TryGetValue(out string? text) && text == identifier) return obj;
                foreach (KeyValuePair<string, JsonNode?> kvp in obj)
                {
                    JsonObject? found = FindByIdentifier(kvp.Value, identifier);
                    if (found != null) return found;
                }
            }
            else if (node is JsonArray arr)
            {
                foreach (JsonNode? item in arr)
                {
                    JsonObject? found = FindByIdentifier(item, identifier);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static SwitchboardClient OpenClient(TestDatabaseLease database, out IDatabaseDriver driver)
        {
            driver = database.CreateDriver();
            driver.OpenAsync().GetAwaiter().GetResult();
            return new SwitchboardClient(driver);
        }

        private static async Task<V6Response> PollUntilAsync(Func<Task<V6Response>> send, Func<V6Response, bool> done, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow.Add(timeout);
            V6Response last = await send().ConfigureAwait(false);
            while (!done(last))
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met within " + timeout.TotalSeconds + "s; last " + last);
                await Task.Delay(250).ConfigureAwait(false);
                last = await send().ConfigureAwait(false);
            }
            return last;
        }

        #endregion
    }
}
