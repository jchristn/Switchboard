#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 L4 and H2.2: the read-only listener API (enumeration, single listener, bound state, endpoint counts, TCP
    /// listener hosts), the <c>listener</c> telemetry label and span attribute, the request history <c>listener_id</c>
    /// column and filter, and the listener-level history default.
    /// </summary>
    public static class V7ListenerApiSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V7Unit_ListenerApi";
        private const string IntSuiteId = "V7Int_ListenerApi";
        private const string Base = "/_sb/v1.0";

        private static readonly HttpClient _Http = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromSeconds(5),
            UseProxy = false
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "DescribeHttpListeners", "HTTP listeners report address, port, TLS, history default, and the endpoints they serve (an empty Listeners list serves every listener)", () =>
                {
                    SwitchboardSettings st = new SwitchboardSettings();
                    HttpListenerSettings rest = new HttpListenerSettings("rest", "*", 8000);
                    HttpListenerSettings s3 = new HttpListenerSettings("s3", "10.0.0.1", 8443, true) { History = new HistoryPolicy { SampleRate = 0.25 } };
                    st.Listeners.Http.Add(rest);
                    st.Listeners.Http.Add(s3);
                    st.Endpoints.Add(new ApiEndpoint { Identifier = "all" });
                    st.Endpoints.Add(new ApiEndpoint { Identifier = "only-s3", Listeners = new List<string> { "S3" } });
                    st.Endpoints.Add(new ApiEndpoint { Identifier = "only-rest", Listeners = new List<string> { "rest" } });

                    List<ListenerInfo> list = ManagementService.DescribeListeners(st, null, null);
                    Check.Equal(2, list.Count, "two listeners");
                    ListenerInfo r = list[0];
                    Check.Equal("rest", r.Id, "rest id");
                    Check.Equal(ListenerTypeEnum.Http, r.Type, "type");
                    Check.Equal("*", r.Address, "address");
                    Check.Equal(8000, r.Port, "port");
                    Check.False(r.Tls, "no TLS");
                    Check.False(r.Bound, "not running, not bound");
                    Check.Equal("all,only-rest", String.Join(",", r.Endpoints), "rest endpoints");
                    Check.Equal(2, r.EndpointCount, "rest count");
                    Check.True(r.History == null, "no history default");
                    Check.Equal(ListenerInfo.SettingsFileSource, r.Source, "source");
                    ListenerInfo t = list[1];
                    Check.True(t.Tls, "TLS");
                    Check.Equal("all,only-s3", String.Join(",", t.Endpoints), "listener names compared without case");
                    Check.Equal(0.25, t.History!.SampleRate, "history default");
                }),
                PolicyTestKit.Case(s, "DescribeEndpointCap", "Endpoints lists at most 100 identifiers while EndpointCount is the full count", () =>
                {
                    SwitchboardSettings st = new SwitchboardSettings();
                    st.Listeners.Http.Add(new HttpListenerSettings("rest", "*", 8000));
                    for (int i = 0; i < 130; i++) st.Endpoints.Add(new ApiEndpoint { Identifier = "ep" + i.ToString("D3") });
                    ListenerInfo r = ManagementService.DescribeListeners(st, null, null).Single();
                    Check.Equal(130, r.EndpointCount, "full count");
                    Check.Equal(ListenerInfo.MaxEndpoints, r.Endpoints.Count, "capped list");
                    Check.Equal("ep000", r.Endpoints[0], "configuration order");
                }),
                PolicyTestKit.Case(s, "DescribeTcpListeners", "A TCP listener is unbound without a host, and reports bound, connections, and endpoints from a registered IListenerHost", () =>
                {
                    SwitchboardSettings st = new SwitchboardSettings();
                    st.Listeners.Tcp.Add(new TcpListenerSettings { Id = "resp", IpAddress = "0.0.0.0", Port = 6379 });
                    ListenerInfo before = ManagementService.DescribeListeners(st, null, new DrainableRegistry()).Single();
                    Check.Equal(ListenerTypeEnum.Tcp, before.Type, "type");
                    Check.Equal("0.0.0.0", before.Address, "address");
                    Check.Equal(6379, before.Port, "port");
                    Check.False(before.Bound, "no host, not bound");
                    Check.Equal(0, before.EndpointCount, "no endpoints");

                    DrainableRegistry registry = new DrainableRegistry();
                    FakeListenerHost host = new FakeListenerHost("RESP") { Bound = true, Active = 7, Endpoints = 1 };
                    registry.Register(host);
                    ListenerInfo after = ManagementService.DescribeListeners(st, null, registry).Single();
                    Check.True(after.Bound, "bound from the host (identifier compared without case)");
                    Check.Equal(7, after.InFlight, "connections");
                    Check.Equal(1, after.EndpointCount, "endpoints");
                    Check.False(after.Tls, "never TLS");
                }),
                PolicyTestKit.Case(s, "Registry", "DrainableRegistry ignores duplicates, finds listener hosts by identifier, and unregisters", () =>
                {
                    DrainableRegistry registry = new DrainableRegistry();
                    FakeListenerHost host = new FakeListenerHost("tcp-a");
                    registry.Register(host);
                    registry.Register(host);
                    Check.Equal(1, registry.All.Count, "registered once");
                    Check.True(ReferenceEquals(host, registry.FindListenerHost("TCP-A")), "found");
                    Check.True(registry.FindListenerHost("other") == null, "unknown");
                    Check.True(registry.FindListenerHost(null) == null, "null");
                    Check.True(registry.Unregister(host), "unregistered");
                    Check.False(registry.Unregister(host), "already gone");
                    Check.Throws<ArgumentNullException>(() => registry.Register(null!), "null rejected");
                }),
                PolicyTestKit.Case(s, "ListenerHistoryJson", "Listeners.Http[].History round-trips through the settings JSON and is null by default", () =>
                {
                    SwitchboardSettings original = new SwitchboardSettings();
                    original.Listeners.Http.Add(new HttpListenerSettings("s3", "*", 8001) { History = new HistoryPolicy { SampleRate = 0.01, AlwaysRecordErrors = false } });
                    original.Listeners.Http.Add(new HttpListenerSettings("rest", "*", 8000));
                    SwitchboardSettings back = IntegrationSupport.Json.DeserializeJson<SwitchboardSettings>(IntegrationSupport.Json.SerializeJson(original, false));
                    Check.Equal(0.01, back.Listeners.Http[0].History!.SampleRate, "sample rate");
                    Check.False(back.Listeners.Http[0].History!.AlwaysRecordErrors, "errors flag");
                    Check.True(back.Listeners.Http[1].History == null, "absent stays null");
                }),
                PolicyTestKit.Case(s, "HistoryListenerFilterParsed", "The history query-string parameter 'listener' sets ListenerId", () =>
                {
                    NameValueCollection q = new NameValueCollection { { "listener", "s3" } };
                    Check.True(EnumerationQueryParser.TryParse(q, out RequestHistoryEnumerationQuery query, out string? error), "parsed: " + error);
                    Check.Equal("s3", query.ListenerId, "listener filter");
                }),
                PolicyTestKit.Case(s, "TelemetryListenerLabel", "Request count, duration, and body size metrics carry the listener label; a missing listener is 'none'", () =>
                {
                    string ep = "ep-" + Guid.NewGuid().ToString("N");
                    List<KeyValuePair<string, string?>> seen = CaptureListenerTags(ep, () =>
                    {
                        SwitchboardTelemetry.RecordRequest(ep, "GET", 200, "s3");
                        SwitchboardTelemetry.RecordDuration(ep, "o1", 0.01, "s3");
                        SwitchboardTelemetry.RecordBodySizes(ep, 10, 20, "s3");
                        SwitchboardTelemetry.RecordRequest(ep, "GET", 200);
                    });
                    Check.Equal(1, seen.Count(k => k.Key == "switchboard_requests_total" && k.Value == "s3"), "requests labeled");
                    Check.Equal(1, seen.Count(k => k.Key == "switchboard_requests_total" && k.Value == "none"), "legacy overload is none");
                    Check.Equal(1, seen.Count(k => k.Key == "switchboard_request_duration_seconds" && k.Value == "s3"), "duration labeled");
                    Check.Equal(1, seen.Count(k => k.Key == "switchboard_request_body_bytes" && k.Value == "s3"), "request body labeled");
                    Check.Equal(1, seen.Count(k => k.Key == "switchboard_response_body_bytes" && k.Value == "s3"), "response body labeled");
                    Check.Equal("none", SwitchboardTelemetry.ListenerLabel(null), "null label");
                    Check.Equal("none", SwitchboardTelemetry.ListenerLabel(""), "empty label");
                }),
                PolicyTestKit.Case(s, "ListenerInfoJson", "ListenerInfo serializes Type as a string and Endpoints never null", () =>
                {
                    ListenerInfo info = new ListenerInfo { Id = "resp", Type = ListenerTypeEnum.Tcp, Endpoints = null! };
                    string json = JsonSerializer.Serialize(info);
                    Check.Contains(json, "\"Type\":\"Tcp\"", "string enum");
                    Check.Contains(json, "\"Endpoints\":[]", "empty list");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Listener API, telemetry, history listener (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(s, "GetFieldsAndBound", "GET /listeners/{id} reports a running HTTP listener as bound with its endpoints; unknown is 404; no token is 401", st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("second", "127.0.0.1", TestPorts.Next()));
                    ApiEndpoint bound = V6IntKit.Endpoint("only-second", "o1", "/api/second");
                    bound.Listeners = new List<string> { "second" };
                    st.Endpoints.Add(bound);
                }, async h =>
                {
                    Resp r = await Mgmt(h, "GET", "/listeners/default", null).ConfigureAwait(false);
                    Check.Equal(200, r.Status, "get: " + r.Body);
                    JsonNode d = JsonNode.Parse(r.Body)!;
                    Check.Equal("Http", d["Type"]!.GetValue<string>(), "type");
                    Check.Equal("127.0.0.1", d["Address"]!.GetValue<string>(), "address");
                    Check.Equal(h.ProxyPort, d["Port"]!.GetValue<int>(), "port");
                    Check.True(d["Bound"]!.GetValue<bool>(), "bound");
                    Check.False(d["Tls"]!.GetValue<bool>(), "no TLS");
                    Check.Equal("SettingsFile", d["Source"]!.GetValue<string>(), "source");
                    List<string> endpoints = d["Endpoints"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
                    Check.True(endpoints.Contains("test-endpoint"), "unbound endpoint serves default");
                    Check.False(endpoints.Contains("only-second"), "bound elsewhere");

                    JsonNode second = JsonNode.Parse((await Mgmt(h, "GET", "/listeners/SECOND", null).ConfigureAwait(false)).Body)!;
                    Check.True(second["Endpoints"]!.AsArray().Any(x => x!.GetValue<string>() == "only-second"), "bound endpoint listed (id compared without case)");
                    Check.Equal(d["EndpointCount"]!.GetValue<int>() + 1, second["EndpointCount"]!.GetValue<int>(), "one more endpoint");

                    Check.Equal(404, (await Mgmt(h, "GET", "/listeners/nope", null).ConfigureAwait(false)).Status, "unknown");
                    Check.Equal(401, (await SendRaw(h, "GET", Base + "/listeners", null, false).ConfigureAwait(false)).Status, "no token");
                    Check.Equal(401, (await SendRaw(h, "GET", Base + "/listeners/default", null, false).ConfigureAwait(false)).Status, "no token on get");
                }),
                Case(s, "TcpListenerHost", "A TCP listener reports the IListenerHost registered with the daemon's Drainables", st =>
                {
                    st.Listeners.Tcp.Add(new TcpListenerSettings { Id = "resp", IpAddress = "127.0.0.1", Port = TestPorts.Next() });
                }, async h =>
                {
                    // The daemon registers the TcpListenerHost it starts: bound, no TCP endpoint, no connections.
                    JsonNode before = JsonNode.Parse((await Mgmt(h, "GET", "/listeners/resp", null).ConfigureAwait(false)).Body)!;
                    Check.Equal("Tcp", before["Type"]!.GetValue<string>(), "type");
                    Check.True(before["Bound"]!.GetValue<bool>(), "the daemon's host is bound");
                    Check.Equal(0, before["EndpointCount"]!.GetValue<int>(), "no TCP endpoint");
                    IListenerHost? found = h.Daemon!.Drainables.FindListenerHost("resp");
                    Check.True(found != null, "registered");
                    IListenerHost real = found!;

                    // Whatever host is registered is what the API reports.
                    h.Daemon!.Drainables.Unregister(real);
                    JsonNode unbound = JsonNode.Parse((await Mgmt(h, "GET", "/listeners/resp", null).ConfigureAwait(false)).Body)!;
                    Check.False(unbound["Bound"]!.GetValue<bool>(), "unbound without a host");
                    FakeListenerHost host = new FakeListenerHost("resp") { Bound = true, Active = 3, Endpoints = 1 };
                    h.Daemon!.Drainables.Register(host);
                    JsonNode after = JsonNode.Parse((await Mgmt(h, "GET", "/listeners/resp", null).ConfigureAwait(false)).Body)!;
                    Check.True(after["Bound"]!.GetValue<bool>(), "bound");
                    Check.Equal(3, after["InFlight"]!.GetValue<int>(), "connections");
                    Check.Equal(1, after["EndpointCount"]!.GetValue<int>(), "endpoints");
                    h.Daemon!.Drainables.Unregister(host);
                    h.Daemon!.Drainables.Register(real);
                }),
                Case(s, "EnumerationClampAndEmptyPage", "maxResults is clamped to 1..1000 and a search that matches nothing is an empty page", ManyListeners, async h =>
                {
                    JsonNode big = JsonNode.Parse((await Mgmt(h, "GET", "/listeners?maxResults=5000", null).ConfigureAwait(false)).Body)!;
                    Check.Equal(1000, big["MaxResults"]!.GetValue<int>(), "clamped high");
                    Check.Equal(7, big["Objects"]!.AsArray().Count, "every listener");
                    Check.True(big["EndOfResults"]!.GetValue<bool>(), "end");
                    JsonNode small = JsonNode.Parse((await Mgmt(h, "GET", "/listeners?maxResults=0", null).ConfigureAwait(false)).Body)!;
                    Check.Equal(1, small["MaxResults"]!.GetValue<int>(), "clamped low");
                    JsonNode none = JsonNode.Parse((await Mgmt(h, "GET", "/listeners?search=zzz-nothing", null).ConfigureAwait(false)).Body)!;
                    Check.Equal(0, none["TotalRecords"]!.GetValue<int>(), "no records");
                    Check.Equal(0, none["Objects"]!.AsArray().Count, "no objects");
                    Check.True(none["EndOfResults"]!.GetValue<bool>(), "end");
                    JsonNode tcp = JsonNode.Parse((await Mgmt(h, "GET", "/listeners?search=tcp", null).ConfigureAwait(false)).Body)!;
                    Check.Equal(4, tcp["TotalRecords"]!.GetValue<int>(), "search matches the type");
                }),
                Case(s, "ThreePagesBySkip", "skip pages through every listener in three pages with consistent counts", ManyListeners, async h =>
                {
                    List<string> seen = new List<string>();
                    for (int page = 0; page < 3; page++)
                    {
                        JsonNode p = JsonNode.Parse((await Mgmt(h, "GET", "/listeners?maxResults=3&ordering=NameAscending&skip=" + (page * 3), null).ConfigureAwait(false)).Body)!;
                        Check.Equal(7, p["TotalRecords"]!.GetValue<int>(), "total");
                        Check.Equal(page * 3, p["Skip"]!.GetValue<int>(), "skip echoed");
                        foreach (JsonNode? o in p["Objects"]!.AsArray()) seen.Add(o!["Id"]!.GetValue<string>());
                        Check.Equal(7 - seen.Count, p["RecordsRemaining"]!.GetValue<int>(), "remaining");
                        Check.Equal(page == 2, p["EndOfResults"]!.GetValue<bool>(), "end only on the last page");
                    }
                    Check.Equal(String.Join(",", AllIds()), String.Join(",", seen), "every listener once, in order");
                }),
                Case(s, "ThreePagesByToken", "continuationToken pages through every listener in three pages, then a stale token is 400", ManyListeners, async h =>
                {
                    List<string> seen = new List<string>();
                    string? token = null;
                    int pages = 0;
                    for (int guard = 0; guard < 10; guard++)
                    {
                        string path = "/listeners?maxResults=3&ordering=NameAscending" + (token == null ? "" : "&continuationToken=" + Uri.EscapeDataString(token));
                        JsonNode p = JsonNode.Parse((await Mgmt(h, "GET", path, null).ConfigureAwait(false)).Body)!;
                        pages++;
                        foreach (JsonNode? o in p["Objects"]!.AsArray()) seen.Add(o!["Id"]!.GetValue<string>());
                        if (p["EndOfResults"]!.GetValue<bool>()) break;
                        token = p["ContinuationToken"]!.GetValue<string>();
                    }
                    Check.Equal(3, pages, "three pages");
                    Check.Equal(String.Join(",", AllIds()), String.Join(",", seen), "every listener once, in order");

                    string bogus = Switchboard.Core.Database.ContinuationTokenCodec.Encode("not-a-listener");
                    Resp stale = await Mgmt(h, "GET", "/listeners?continuationToken=" + Uri.EscapeDataString(bogus), null).ConfigureAwait(false);
                    Check.Equal(400, stale.Status, "stale token: " + stale.Body);
                }),
                Case(s, "GetEqualsPostAndOrderings", "GET and POST /listeners/enumerate return the same page for every ordering, sorted by Id", ManyListeners, async h =>
                {
                    foreach (string ordering in new[] { "CreatedAscending", "CreatedDescending", "NameAscending", "NameDescending" })
                    {
                        Resp get = await Mgmt(h, "GET", "/listeners?maxResults=4&skip=1&ordering=" + ordering.ToLowerInvariant(), null).ConfigureAwait(false);
                        Resp post = await Mgmt(h, "POST", "/listeners/enumerate", new { MaxResults = 4, Skip = 1, Ordering = ordering }).ConfigureAwait(false);
                        Check.Equal(200, get.Status, "GET " + ordering + ": " + get.Body);
                        Check.Equal(200, post.Status, "POST " + ordering + ": " + post.Body);
                        Check.Equal(Normalize(get.Body), Normalize(post.Body), ordering + " GET == POST");

                        JsonNode all = JsonNode.Parse((await Mgmt(h, "GET", "/listeners?ordering=" + ordering, null).ConfigureAwait(false)).Body)!;
                        List<string> ids = all["Objects"]!.AsArray().Select(o => o!["Id"]!.GetValue<string>()).ToList();
                        List<string> expected = AllIds();
                        if (ordering.EndsWith("Descending", StringComparison.Ordinal)) expected.Reverse();
                        Check.Equal(String.Join(",", expected), String.Join(",", ids), ordering + " order");
                    }

                    Resp empty = await Mgmt(h, "POST", "/listeners/enumerate", null).ConfigureAwait(false);
                    Check.Equal(100, JsonNode.Parse(empty.Body)!["MaxResults"]!.GetValue<int>(), "empty body uses the defaults");
                    string body = (await Mgmt(h, "GET", "/listeners?maxResults=2", null).ConfigureAwait(false)).Body;
                    string[] names = new[] { "Success", "MaxResults", "Skip", "ContinuationToken", "EndOfResults", "TotalRecords", "RecordsRemaining", "TotalMs", "Objects" };
                    int last = -1;
                    foreach (string name in names)
                    {
                        int at = body.IndexOf("\"" + name + "\"", StringComparison.Ordinal);
                        Check.True(at > last, name + " in envelope order");
                        last = at;
                    }
                }),
                Case(s, "EmptyCollection", "With no listeners the collection is empty: no objects, zero counts, EndOfResults, no token", st =>
                {
                    st.Endpoints.Clear();
                    st.Listeners.Http.Clear();
                }, async h =>
                {
                    JsonNode p = JsonNode.Parse((await Mgmt(h, "GET", "/listeners", null).ConfigureAwait(false)).Body)!;
                    Check.Equal(0, p["TotalRecords"]!.GetValue<int>(), "total");
                    Check.Equal(0, p["RecordsRemaining"]!.GetValue<int>(), "remaining");
                    Check.Equal(0, p["Objects"]!.AsArray().Count, "objects");
                    Check.True(p["EndOfResults"]!.GetValue<bool>(), "end");
                    Check.True(p["ContinuationToken"] == null, "no token");
                }, waitForHealthy: false),
                Case(s, "HistoryListenerColumnAndDefault", "History records the listener, the 'listener' filter selects by it, and a listener History default applies to endpoints without their own", st =>
                {
                    HttpListenerSettings quiet = new HttpListenerSettings("quiet", "127.0.0.1", TestPorts.Next()) { History = new HistoryPolicy { Enabled = false } };
                    HttpListenerSettings loud = new HttpListenerSettings("loud", "127.0.0.1", TestPorts.Next());
                    st.Listeners.Http.Add(quiet);
                    st.Listeners.Http.Add(loud);
                    st.RequestHistory.Enable = true;
                }, async h =>
                {
                    RequestHistoryCaptureService svc = HistoryService(h);
                    for (int i = 0; i < 3; i++) V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "default");
                    for (int i = 0; i < 2; i++) V6IntKit.Status(200, await V6IntKit.SendUrlAsync(ListenerUrl(h, "loud", "/api/users"), HttpMethod.Get, null, null).ConfigureAwait(false), "loud");
                    for (int i = 0; i < 4; i++) V6IntKit.Status(200, await V6IntKit.SendUrlAsync(ListenerUrl(h, "quiet", "/api/users"), HttpMethod.Get, null, null).ConfigureAwait(false), "quiet");
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.Equal(5L, svc.Written, "quiet listener default disabled history");
                    Check.Equal(4L, svc.Disabled, "quiet requests disabled");

                    JsonNode byDefault = JsonNode.Parse((await Mgmt(h, "GET", "/history?listener=default", null).ConfigureAwait(false)).Body)!;
                    Check.Equal(3, byDefault["TotalRecords"]!.GetValue<int>(), "default listener records");
                    Check.True(byDefault["Objects"]!.AsArray().All(o => o!["ListenerId"]!.GetValue<string>() == "default"), "ListenerId stored");
                    JsonNode byLoud = JsonNode.Parse((await Mgmt(h, "POST", "/history/enumerate", new { ListenerId = "loud" }).ConfigureAwait(false)).Body)!;
                    Check.Equal(2, byLoud["TotalRecords"]!.GetValue<int>(), "loud records through the JSON body");
                    JsonNode byQuiet = JsonNode.Parse((await Mgmt(h, "GET", "/history?listener=quiet", null).ConfigureAwait(false)).Body)!;
                    Check.Equal(0, byQuiet["TotalRecords"]!.GetValue<int>(), "nothing from the quiet listener");
                }),
                Case(s, "EndpointHistoryBeatsListenerDefault", "An endpoint's own History wins over its listener's default", st =>
                {
                    st.Listeners.Http[0].History = new HistoryPolicy { Enabled = false };
                    V6IntKit.Single(ep => ep.History = new HistoryPolicy { Enabled = true })(st);
                    st.RequestHistory.Enable = true;
                }, async h =>
                {
                    RequestHistoryCaptureService svc = HistoryService(h);
                    for (int i = 0; i < 3; i++) V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "request");
                    Check.True(await svc.FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                    Check.Equal(3L, svc.Written, "endpoint policy wins");
                }),
                Case(s, "MetricsAndSpanCarryListener", "A proxied request is counted with its listener label and its server span carries switchboard.listener.id", st =>
                {
                    st.Listeners.Http.Add(new HttpListenerSettings("traced", "127.0.0.1", TestPorts.Next()));
                }, async h =>
                {
                    ConcurrentBag<string> tags = new ConcurrentBag<string>();
                    ConcurrentBag<string> spans = new ConcurrentBag<string>();
                    using (MeterListener meters = new MeterListener())
                    using (ActivityListener activities = new ActivityListener())
                    {
                        meters.InstrumentPublished = (instrument, l) =>
                        {
                            if (instrument.Meter.Name == SwitchboardTelemetry.SourceName
                                && (instrument.Name == "switchboard_requests_total" || instrument.Name == "switchboard_request_duration_seconds"))
                                l.EnableMeasurementEvents(instrument);
                        };
                        meters.SetMeasurementEventCallback<long>((instrument, value, t, state) => Collect(instrument.Name, t, tags));
                        meters.SetMeasurementEventCallback<double>((instrument, value, t, state) => Collect(instrument.Name, t, tags));
                        meters.Start();

                        activities.ShouldListenTo = source => source.Name == SwitchboardTelemetry.SourceName;
                        activities.Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded;
                        activities.ActivityStopped = activity =>
                        {
                            object? id = activity.GetTagItem(SwitchboardTelemetry.ListenerIdAttribute);
                            if (id is string text) spans.Add(text);
                        };
                        ActivitySource.AddActivityListener(activities);

                        V6Response r = await V6IntKit.SendUrlAsync(ListenerUrl(h, "traced", "/api/users"), HttpMethod.Get, null, null).ConfigureAwait(false);
                        V6IntKit.Status(200, r, "traced listener");

                        // The request counter and the server span finish after the response is sent.
                        await V6IntKit.WaitUntilAsync(() => tags.Contains("switchboard_requests_total|traced") && spans.Contains("traced"), 5000).ConfigureAwait(false);
                    }
                    Check.True(tags.Contains("switchboard_requests_total|traced"), "request counter labeled: " + String.Join(";", tags));
                    Check.True(tags.Contains("switchboard_request_duration_seconds|traced"), "duration labeled");
                    Check.True(spans.Contains("traced"), "span attribute set: " + String.Join(";", spans));
                }),
                Case(s, "SettingsEditListeners", "PUT /settings replaces Listeners (restart required): added HTTP and TCP listeners are stored, and a body without Listeners keeps them", null, async h =>
                {
                    JsonObject root = await GetSettingsAsync(h).ConfigureAwait(false);
                    Check.True(root["Listeners"]?["Tcp"] is JsonArray && root["restartRequiredSettings"] is JsonArray, "settings shape: " + root.ToJsonString());
                    Check.True(root["restartRequiredSettings"]!.AsArray().Any(x => x!.GetValue<string>() == "Listeners"), "Listeners needs a restart");
                    JsonArray http = root["Listeners"]!["Http"]!.AsArray();
                    http.Add(new JsonObject { ["Id"] = "added", ["Hostname"] = "127.0.0.1", ["Port"] = TestPorts.Next() });
                    root["Listeners"]!["Tcp"]!.AsArray().Add(new JsonObject { ["Id"] = "resp", ["IpAddress"] = "127.0.0.1", ["Port"] = TestPorts.Next(), ["MaxConnections"] = 50 });
                    Resp put = await SendRaw(h, "PUT", Base + "/settings", root.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "put: " + put.Body);

                    Check.True(h.Settings.Listeners.Http.Any(l => l.Id == "added"), "HTTP listener stored");
                    TcpListenerSettings tcp = h.Settings.Listeners.Tcp.Single(l => l.Id == "resp");
                    Check.Equal(50, tcp.MaxConnections, "TCP listener fields stored");
                    JsonObject after = await GetSettingsAsync(h).ConfigureAwait(false);
                    Check.Equal(2, after["Listeners"]!["Http"]!.AsArray().Count, "both HTTP listeners in GET");

                    // Listeners are read at startup: the new listener is not bound until a restart.
                    Resp addedResp = await Mgmt(h, "GET", "/listeners/added", null).ConfigureAwait(false);
                    Check.Equal(200, addedResp.Status, "added listener described: " + addedResp.Body);
                    JsonNode added = JsonNode.Parse(addedResp.Body)!;
                    Check.False(added["Bound"]!.GetValue<bool>(), "not bound without a restart");

                    after.Remove("Listeners");
                    Check.Equal(200, (await SendRaw(h, "PUT", Base + "/settings", after.ToJsonString()).ConfigureAwait(false)).Status, "put without Listeners");
                    Check.Equal(2, h.Settings.Listeners.Http.Count, "omitted Listeners are kept");
                }),
                Case(s, "SettingsListenerErrors", "PUT /settings rejects listener problems with 400, each issue in the error Context with its code and field, and changes nothing", null, async h =>
                {
                    int port = h.Settings.Listeners.Http[0].Port;

                    JsonObject dup = await GetSettingsAsync(h).ConfigureAwait(false);
                    dup["Listeners"]!["Http"]!.AsArray().Add(new JsonObject { ["Id"] = "DEFAULT", ["Hostname"] = "10.9.9.9", ["Port"] = TestPorts.Next() });
                    dup["Listeners"]!["Tcp"]!.AsArray().Add(new JsonObject { ["Id"] = "bad id", ["IpAddress"] = "127.0.0.1", ["Port"] = 0 });
                    List<JsonNode> issues = await RejectedAsync(h, dup).ConfigureAwait(false);
                    CheckIssue(issues, ListenerValidator.CodeIdDuplicate, "Listeners.Http[1].Id");
                    CheckIssue(issues, ListenerValidator.CodeIdInvalid, "Listeners.Tcp[0].Id");
                    CheckIssue(issues, ListenerValidator.CodePortInvalid, "Listeners.Tcp[0].Port");

                    JsonObject mgmt = await GetSettingsAsync(h).ConfigureAwait(false);
                    mgmt["Listeners"]!["Http"]![0]!["Port"] = h.Settings.Management.Port;
                    issues = await RejectedAsync(h, mgmt).ConfigureAwait(false);
                    CheckIssue(issues, ListenerValidator.CodeManagementPortConflict, "Management.Port");

                    JsonObject clash = await GetSettingsAsync(h).ConfigureAwait(false);
                    clash["Listeners"]!["Tcp"]!.AsArray().Add(new JsonObject { ["Id"] = "clash", ["IpAddress"] = "0.0.0.0", ["Port"] = port });
                    issues = await RejectedAsync(h, clash).ConfigureAwait(false);
                    CheckIssue(issues, ListenerValidator.CodeAddressConflict, "Listeners.Tcp[0].Port");

                    // Endpoints are configured (the harness has one), so an empty HTTP list would stop the next startup.
                    JsonObject none = await GetSettingsAsync(h).ConfigureAwait(false);
                    none["Listeners"]!["Http"] = new JsonArray();
                    issues = await RejectedAsync(h, none).ConfigureAwait(false);
                    CheckIssue(issues, ListenerValidator.CodeHttpListenersRequired, "Listeners.Http");

                    Check.Equal(1, h.Settings.Listeners.Http.Count, "nothing applied");
                    Check.Equal(port, h.Settings.Listeners.Http[0].Port, "port unchanged");
                    Check.Equal(0, h.Settings.Listeners.Tcp.Count, "no TCP listener added");
                }),
                Case(s, "SettingsMaskPfxPasswords", "GET /settings masks listener and management certificate passwords; a masked value keeps the stored one, and a masked value with no stored listener of that Id is 400", st =>
                {
                    HttpListenerSettings later = new HttpListenerSettings("tls-later", "127.0.0.1", TestPorts.Next());
                    later.Ssl.PfxCertificatePassword = "listener-pfx-secret";
                    st.Listeners.Http.Add(later);
                    st.Management.Ssl.PfxCertificatePassword = "management-pfx-secret";
                }, async h =>
                {
                    Resp get = await SendRaw(h, "GET", Base + "/settings", null).ConfigureAwait(false);
                    Check.Equal(200, get.Status, "get");
                    Check.False(get.Body.Contains("listener-pfx-secret"), "listener password not returned");
                    Check.False(get.Body.Contains("management-pfx-secret"), "management password not returned");
                    JsonObject root = JsonNode.Parse(get.Body)!.AsObject();
                    Check.Equal("********", root["Listeners"]!["Http"]![1]!["Ssl"]!["PfxCertificatePassword"]!.GetValue<string>(), "listener masked");
                    Check.Equal("********", root["Management"]!["Ssl"]!["PfxCertificatePassword"]!.GetValue<string>(), "management masked");

                    // Round trip with the masks: the stored passwords stay.
                    root["Listeners"]!["Http"]![1]!["Port"] = TestPorts.Next();
                    Resp put = await SendRaw(h, "PUT", Base + "/settings", root.ToJsonString()).ConfigureAwait(false);
                    Check.Equal(200, put.Status, "put: " + put.Body);
                    Check.Equal("listener-pfx-secret", h.Settings.Listeners.Http.Single(l => l.Id == "tls-later").Ssl.PfxCertificatePassword, "listener password kept");
                    Check.Equal("management-pfx-secret", h.Settings.Management.Ssl.PfxCertificatePassword, "management password kept");

                    // A renamed listener cannot take a stored password by mask.
                    JsonObject renamed = await GetSettingsAsync(h).ConfigureAwait(false);
                    renamed["Listeners"]!["Http"]![1]!["Id"] = "tls-renamed";
                    List<JsonNode> issues = await RejectedAsync(h, renamed).ConfigureAwait(false);
                    CheckIssue(issues, "ListenerPasswordUnknown", "Listeners.Http[1].Ssl.PfxCertificatePassword");

                    // A new value replaces the stored one.
                    JsonObject changed = await GetSettingsAsync(h).ConfigureAwait(false);
                    changed["Listeners"]!["Http"]![1]!["Ssl"]!["PfxCertificatePassword"] = "rotated";
                    Check.Equal(200, (await SendRaw(h, "PUT", Base + "/settings", changed.ToJsonString()).ConfigureAwait(false)).Status, "put new password");
                    Check.Equal("rotated", h.Settings.Listeners.Http.Single(l => l.Id == "tls-later").Ssl.PfxCertificatePassword, "password replaced");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7 Listener API, telemetry, history listener (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string suiteId, string caseId, string name, Action<SwitchboardSettings>? configure, Func<ProxyHarness, Task> body, bool waitForHealthy = true)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, async ct =>
            {
                ProxyHarness h = new ProxyHarness(V6IntKit.Names(1), enableManagement: true, configure: st =>
                {
                    foreach (OriginServer o in st.Origins)
                    {
                        o.HealthyThreshold = 1;
                        o.MaxFailures = 0;
                    }
                    configure?.Invoke(st);
                }, waitForHealthy: waitForHealthy);
                try
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    await body(h).ConfigureAwait(false);
                }
                finally
                {
                    h.Dispose();
                }
            });
        }

        // Seven listeners: default (from the harness), http-b, http-c, and four TCP listeners.
        private static void ManyListeners(SwitchboardSettings st)
        {
            st.Listeners.Http.Add(new HttpListenerSettings("http-b", "127.0.0.1", TestPorts.Next()));
            st.Listeners.Http.Add(new HttpListenerSettings("http-c", "127.0.0.1", TestPorts.Next()));
            foreach (string id in new[] { "tcp-a", "tcp-b", "tcp-c", "tcp-d" })
                st.Listeners.Tcp.Add(new TcpListenerSettings { Id = id, IpAddress = "127.0.0.1", Port = TestPorts.Next() });
        }

        private static List<string> AllIds()
        {
            List<string> ids = new List<string> { "default", "http-b", "http-c", "tcp-a", "tcp-b", "tcp-c", "tcp-d" };
            ids.Sort(StringComparer.Ordinal);
            return ids;
        }

        private static string ListenerUrl(ProxyHarness h, string id, string path)
        {
            HttpListenerSettings listener = h.Settings.Listeners.Http.Single(l => l.Id == id);
            return "http://127.0.0.1:" + listener.Port + path;
        }

        private static void Collect(string instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags, ConcurrentBag<string> into)
        {
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "listener") into.Add(instrument + "|" + tag.Value);
            }
        }

        private static List<KeyValuePair<string, string?>> CaptureListenerTags(string endpoint, Action record)
        {
            List<KeyValuePair<string, string?>> seen = new List<KeyValuePair<string, string?>>();
            object gate = new object();
            using (MeterListener listener = new MeterListener())
            {
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.SourceName) l.EnableMeasurementEvents(instrument);
                };
                MeasurementCallback<long> onLong = (instrument, value, tags, state) => Keep(instrument.Name, tags, endpoint, seen, gate);
                MeasurementCallback<double> onDouble = (instrument, value, tags, state) => Keep(instrument.Name, tags, endpoint, seen, gate);
                listener.SetMeasurementEventCallback(onLong);
                listener.SetMeasurementEventCallback(onDouble);
                listener.Start();
                record();
            }
            return seen;
        }

        private static void Keep(string instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags, string endpoint, List<KeyValuePair<string, string?>> seen, object gate)
        {
            string? ep = null;
            string? listener = null;
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "endpoint") ep = tag.Value as string;
                if (tag.Key == "listener") listener = tag.Value as string;
            }
            if (ep != endpoint) return;
            lock (gate) seen.Add(new KeyValuePair<string, string?>(instrument, listener));
        }

        private static RequestHistoryCaptureService HistoryService(ProxyHarness h)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            RequestHistoryCaptureService? svc = field?.GetValue(h.Daemon) as RequestHistoryCaptureService;
            if (svc == null) throw new InvalidOperationException("Request history service not running.");
            return svc;
        }

        private static string Normalize(string body)
        {
            JsonObject obj = JsonNode.Parse(body)!.AsObject();
            obj.Remove("TotalMs");
            return obj.ToJsonString();
        }

        private static async Task<JsonObject> GetSettingsAsync(ProxyHarness h)
        {
            Resp get = await SendRaw(h, "GET", Base + "/settings", null).ConfigureAwait(false);
            Check.Equal(200, get.Status, "get settings: " + get.Body);
            return JsonNode.Parse(get.Body)!.AsObject();
        }

        // PUT a settings tree that must be rejected; returns the listener issues from the error Context.
        private static async Task<List<JsonNode>> RejectedAsync(ProxyHarness h, JsonObject root)
        {
            Resp put = await SendRaw(h, "PUT", Base + "/settings", root.ToJsonString()).ConfigureAwait(false);
            Check.Equal(400, put.Status, "rejected: " + put.Body);
            JsonNode body = JsonNode.Parse(put.Body)!;
            Check.Contains(body["Description"]!.GetValue<string>(), "Invalid settings: ", "description");
            JsonArray? context = body["Context"] as JsonArray;
            Check.True(context != null, "issues in Context: " + put.Body);
            return context!.Where(n => n != null).Select(n => n!).ToList();
        }

        private static void CheckIssue(List<JsonNode> issues, string code, string field)
        {
            bool found = issues.Any(i => i["code"]?.GetValue<string>() == code && i["field"]?.GetValue<string>() == field);
            Check.True(found, code + " at " + field + " in " + String.Join(" | ", issues.Select(i => i.ToJsonString())));
        }

        private static Task<Resp> Mgmt(ProxyHarness h, string method, string path, object? body)
        {
            string? payload = body == null ? null : JsonSerializer.Serialize(body, body.GetType());
            return SendRaw(h, method, Base + path, payload);
        }

        private static async Task<Resp> SendRaw(ProxyHarness h, string method, string path, string? body, bool withToken = true)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl(path)))
            {
                if (withToken) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + h.Settings.Management.AdminToken);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return new Resp
                    {
                        Status = (int)resp.StatusCode,
                        Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false)
                    };
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Resp
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";
        }

        #endregion
    }
}
