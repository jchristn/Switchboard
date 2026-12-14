namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Dns;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.0 item 10: DNS SRV discovery (<c>Connection.Srv</c>). The unit suite covers the DNS message codec on hand-built
    /// and encoded messages (name compression, pointer loops, truncation), resolver entries, validation, persistence, and
    /// the expansion service with a fake <see cref="IOriginSrvResolver"/>: instances per target and port, SRV priority as
    /// sub-tiers, SRV weight as a weight scale, refresh from the record TTL, failures, and the instance lifecycle. The
    /// integration suite runs the real DNS client against <see cref="TestDnsServer"/> on a loopback port (UDP, and TCP
    /// after a truncated answer) and proxies to the discovered instances.
    /// </summary>
    public static class V74SrvDiscoverySuites
    {
        #region Private-Members

        private const string UnitSuiteId = "V74Unit_SrvDiscovery";
        private const string IntegrationSuiteId = "V74Int_SrvDiscovery";
        private const string SrvName = "_http._tcp.svc.test";

        private static readonly LoggingModule _Logging = CreateQuietLogging();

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
                Case("QueryWireFormat", "BuildQuery writes the header with RD, one question, and the labels of the name", () =>
                {
                    byte[] q = DnsMessageCodec.BuildQuery(0xBEEF, "_http._tcp.svc.test", DnsRecordTypeEnum.SRV);
                    byte[] expected = Concat(
                        new byte[] { 0xBE, 0xEF, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 },
                        Name("_http", "_tcp", "svc", "test"),
                        new byte[] { 0x00, 0x21, 0x00, 0x01 });
                    Check.Equal(Convert.ToHexString(expected), Convert.ToHexString(q), "wire bytes");
                    DnsResponse parsed = DnsMessageCodec.Parse(q);
                    Check.Equal("_http._tcp.svc.test", parsed.QuestionName, "question");
                    Check.Equal((ushort)33, parsed.QuestionType, "SRV");
                    Check.False(parsed.IsResponse, "a query");
                    Check.Throws<DnsFormatException>(() => DnsMessageCodec.BuildQuery(1, new string('a', 64) + ".test", DnsRecordTypeEnum.A), "label over 63");
                }),

                Case("HandBuiltCompressedAnswer", "A hand-built SRV answer with compression pointers parses: question, SRV records, and additional A and AAAA", () =>
                {
                    // Header: id 0x1234, QR RD RA, 1 question, 2 answers, 0 authority, 2 additional.
                    List<byte> m = new List<byte> { 0x12, 0x34, 0x81, 0x80, 0x00, 0x01, 0x00, 0x02, 0x00, 0x00, 0x00, 0x02 };
                    m.AddRange(Name("_http", "_tcp", "svc", "test")); // offset 12; "svc" starts at 12 + 6 + 5 = 23
                    m.AddRange(new byte[] { 0x00, 0x21, 0x00, 0x01 });
                    // Answer 1: owner -> pointer to 12; SRV 10 60 8080 a.svc.test (a + pointer to "svc" at 23).
                    int answer1 = m.Count;
                    m.AddRange(new byte[] { 0xC0, 0x0C, 0x00, 0x21, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C });
                    byte[] rdata1 = Concat(new byte[] { 0x00, 0x0A, 0x00, 0x3C, 0x1F, 0x90, 0x01, (byte)'a', 0xC0, 0x17 });
                    m.AddRange(new byte[] { 0x00, (byte)rdata1.Length });
                    m.AddRange(rdata1);
                    int targetA = answer1 + 10 + 2 + 6; // where "a" + pointer begins
                    // Answer 2: SRV 20 0 9090 b.svc.test, TTL 30.
                    m.AddRange(new byte[] { 0xC0, 0x0C, 0x00, 0x21, 0x00, 0x01, 0x00, 0x00, 0x00, 0x1E });
                    byte[] rdata2 = new byte[] { 0x00, 0x14, 0x00, 0x00, 0x23, 0x82, 0x01, (byte)'b', 0xC0, 0x17 };
                    m.AddRange(new byte[] { 0x00, (byte)rdata2.Length });
                    m.AddRange(rdata2);
                    // Additional: a.svc.test (pointer to the target name inside answer 1) A 10.0.0.1, and AAAA fd00::1.
                    m.AddRange(new byte[] { 0xC0, (byte)targetA, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x05, 0x00, 0x04, 10, 0, 0, 1 });
                    m.AddRange(new byte[] { 0xC0, (byte)targetA, 0x00, 0x1C, 0x00, 0x01, 0x00, 0x00, 0x00, 0x05, 0x00, 0x10 });
                    m.AddRange(IPAddress.Parse("fd00::1").GetAddressBytes());

                    DnsResponse r = DnsMessageCodec.Parse(m.ToArray());
                    Check.Equal((ushort)0x1234, r.Id, "id");
                    Check.True(r.IsResponse && !r.Truncated && r.ResponseCode == 0, "flags");
                    Check.Equal(SrvName, r.QuestionName, "question");
                    Check.Equal(2, r.Answers.Count, "answers");
                    Check.Equal(SrvName, r.Answers[0].Name, "owner through a pointer");
                    Check.Equal("10/60/8080/a.svc.test/60", Srv(r.Answers[0]), "first SRV");
                    Check.Equal("20/0/9090/b.svc.test/30", Srv(r.Answers[1]), "second SRV");
                    Check.Equal(2, r.Additionals.Count, "additional");
                    Check.Equal("a.svc.test", r.Additionals[0].Name, "pointer into rdata");
                    Check.Equal("10.0.0.1", r.Additionals[0].Address!.ToString(), "A");
                    Check.Equal("fd00::1", r.Additionals[1].Address!.ToString(), "AAAA");
                }),

                Case("EncodeRoundTrip", "EncodeResponse and Parse agree, with and without compression; compression makes the message smaller", () =>
                {
                    DnsResponse response = new DnsResponse { Id = 7, IsResponse = true, QuestionName = SrvName, QuestionType = 33 };
                    for (int i = 0; i < 4; i++)
                    {
                        string target = "node" + i + ".svc.test";
                        response.Answers.Add(new DnsResourceRecord { Name = SrvName, Type = 33, Ttl = 60, Priority = (ushort)i, Weight = 5, Port = (ushort)(8000 + i), Target = target });
                        response.Additionals.Add(new DnsResourceRecord { Name = target, Type = 1, Ttl = 60, Address = IPAddress.Parse("10.0.0." + (i + 1)) });
                    }
                    byte[] plain = DnsMessageCodec.EncodeResponse(response, false);
                    byte[] packed = DnsMessageCodec.EncodeResponse(response, true);
                    Check.True(packed.Length < plain.Length - 60, "compressed " + packed.Length + " < plain " + plain.Length);
                    foreach (byte[] bytes in new[] { plain, packed })
                    {
                        DnsResponse r = DnsMessageCodec.Parse(bytes);
                        Check.Equal(4, r.Answers.Count, "answers");
                        Check.Equal("3/5/8003/node3.svc.test/60", Srv(r.Answers[3]), "SRV");
                        Check.Equal("10.0.0.4", r.Additionals[3].Address!.ToString(), "address");
                    }
                }),

                Case("MalformedMessages", "Pointer loops, forward pointers past the end, reserved label types, and cut messages are DnsFormatException; a cut message with TC keeps what parsed", () =>
                {
                    byte[] header = new byte[] { 0, 1, 0x81, 0x80, 0, 1, 0, 0, 0, 0, 0, 0 };
                    Check.Throws<DnsFormatException>(() => DnsMessageCodec.Parse(Concat(header, new byte[] { 0xC0, 0x0C, 0, 1, 0, 1 })), "pointer to itself");
                    Check.Throws<DnsFormatException>(() => DnsMessageCodec.Parse(Concat(header, new byte[] { 0xC0, 0x0E, 0xC0, 0x0C, 0, 1, 0, 1 })), "pointer loop");
                    Check.Throws<DnsFormatException>(() => DnsMessageCodec.Parse(Concat(header, new byte[] { 0xC0, 0xFF, 0, 1, 0, 1 })), "pointer past the end");
                    Check.Throws<DnsFormatException>(() => DnsMessageCodec.Parse(Concat(header, new byte[] { 0x40, 0x00, 0, 1, 0, 1 })), "reserved label type");
                    Check.Throws<DnsFormatException>(() => DnsMessageCodec.Parse(Concat(header, new byte[] { 0x05, (byte)'a' })), "cut label");
                    Check.Throws<DnsFormatException>(() => DnsMessageCodec.Parse(new byte[5]), "short header");

                    DnsResponse response = new DnsResponse { Id = 9, IsResponse = true, QuestionName = SrvName, QuestionType = 33 };
                    response.Answers.Add(new DnsResourceRecord { Name = SrvName, Type = 33, Ttl = 5, Priority = 1, Weight = 1, Port = 80, Target = "a.svc.test" });
                    response.Answers.Add(new DnsResourceRecord { Name = SrvName, Type = 33, Ttl = 5, Priority = 1, Weight = 1, Port = 81, Target = "b.svc.test" });
                    byte[] full = DnsMessageCodec.EncodeResponse(response, true);
                    byte[] cut = full.Take(full.Length - 4).ToArray();
                    Check.Throws<DnsFormatException>(() => DnsMessageCodec.Parse(cut), "cut without TC");
                    cut[2] |= 0x02;
                    DnsResponse partial = DnsMessageCodec.Parse(cut);
                    Check.True(partial.Truncated, "TC");
                    Check.Equal(1, partial.Answers.Count, "the complete record");
                }),

                Case("ResolverEntries", "Resolver entries: IPv4, IPv6, address:port, [v6]:port; names, port 0, and junk are refused; Resolve falls back to the system's servers", () =>
                {
                    Check.Equal("10.0.0.53:53", Entry("10.0.0.53"), "v4");
                    Check.Equal("10.0.0.53:5353", Entry("10.0.0.53:5353"), "v4 port");
                    Check.Equal("[fd00::53]:53", Entry("fd00::53"), "bare v6");
                    Check.Equal("[fd00::53]:53", Entry("[fd00::53]"), "bracketed v6");
                    Check.Equal("[fd00::53]:5300", Entry("[fd00::53]:5300"), "v6 port");
                    foreach (string bad in new[] { "", " ", "dns.example.com", "10.0.0.1:0", "10.0.0.1:70000", "[fd00::1", "10.0.0.1:x" })
                        Check.False(DnsServerDiscovery.TryParseServer(bad, out _), "refused: '" + bad + "'");
                    Check.Equal("127.0.0.1:5300", String.Join(",", DnsServerDiscovery.Resolve(new[] { "127.0.0.1:5300" }).Select(e => e.ToString())), "configured wins");
                    Check.True(DnsServerDiscovery.Resolve(null).All(e => e.Port == 53), "system servers on port 53");
                }),

                Case("SettingsAndValidation", "Srv settings clamp and trim; validation needs a valid name, refuses ExpandAddresses, Http3, inverted refresh bounds, and bad resolvers", () =>
                {
                    OriginSrvSettings s = new OriginSrvSettings { Name = " _http._tcp.svc.test. ", MinRefreshSeconds = 0, MaxRefreshSeconds = 999999, TimeoutMs = 1 };
                    Check.Equal(SrvName, s.Name, "trimmed, trailing dot removed");
                    Check.Equal(1, s.MinRefreshSeconds, "min clamp");
                    Check.Equal(86400, s.MaxRefreshSeconds, "max clamp");
                    Check.Equal(100, s.TimeoutMs, "timeout clamp");
                    OriginSrvSettings d = new OriginSrvSettings();
                    Check.True(d.Name == null && d.Resolvers.Count == 0 && d.MinRefreshSeconds == 5 && d.MaxRefreshSeconds == 300 && d.TimeoutMs == 2000, "defaults");
                    Check.True(new OriginConnectionSettings().Srv == null, "off by default");

                    Check.Equal(0, OriginErrors(o => o.Connection.Srv = new OriginSrvSettings { Name = SrvName, Resolvers = new List<string> { "127.0.0.1:5300" } }).Count, "valid");
                    Check.True(OriginErrors(o => o.Connection.Srv = new OriginSrvSettings()).Any(e => e.Contains("requires Name")), "name");
                    Check.True(OriginErrors(o => o.Connection.Srv = new OriginSrvSettings { Name = "bad name.test" }).Any(e => e.Contains("not a valid DNS name")), "dns name");
                    Check.True(OriginErrors(o => { o.Connection.Srv = new OriginSrvSettings { Name = SrvName }; o.Connection.ExpandAddresses = true; }).Any(e => e.Contains("ExpandAddresses")), "expand");
                    Check.True(OriginErrors(o => { o.Connection.Srv = new OriginSrvSettings { Name = SrvName }; o.Connection.Protocol = OriginProtocolEnum.Http3; o.Ssl = true; }).Any(e => e.Contains("Http3")), "http3");
                    Check.True(OriginErrors(o => o.Connection.Srv = new OriginSrvSettings { Name = SrvName, MinRefreshSeconds = 60, MaxRefreshSeconds = 30 }).Any(e => e.Contains("MaxRefreshSeconds")), "bounds");
                    Check.True(OriginErrors(o => o.Connection.Srv = new OriginSrvSettings { Name = SrvName, Resolvers = new List<string> { "dns.google" } }).Any(e => e.Contains("resolver")), "resolver");
                    Check.True(OriginErrors(o => o.Connection.Srv = new OriginSrvSettings { Name = SrvName, Resolvers = Enumerable.Range(1, 9).Select(i => "10.0.0." + i).ToList() }).Count > 0, "too many resolvers");
                }),

                Case("Persistence", "Connection.Srv survives the origin policies_json round trip and is absent from 7.3 rows", () =>
                {
                    OriginServer o = SrvOrigin("api");
                    o.Connection.Srv!.Resolvers.Add("127.0.0.1:5300");
                    string json = OriginPolicySet.ToJson(o);
                    Check.Contains(json, "\"Srv\":{\"Name\":\"" + SrvName + "\"", "stored");
                    OriginServer back = new OriginServer();
                    OriginPolicySet.ApplyJson(json, back);
                    Check.Equal(SrvName, back.Connection.Srv!.Name, "name");
                    Check.Equal("127.0.0.1:5300", back.Connection.Srv.Resolvers.Single(), "resolver");
                    Check.False(ReferenceEquals(o.Connection.Srv, back.Connection.Srv), "copy");
                    Check.False(OriginPolicySet.ToJson(new OriginServer()).Contains("\"Srv\""), "unset is not written");
                    Check.True(PolicySchemaBuilder.PolicyTypes.Contains(typeof(OriginSrvSettings)), "OpenAPI schema");
                }),

                AsyncCase("InstancesFromRecords", "One instance per target address and port, named origin@address:port, with the SRV port, target, priority, and weight; Host stays the origin's hostname", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer api);
                    FakeSrv srv = new FakeSrv();
                    srv.Set(30, Rec("a.svc.test", 8081, 10, 60, "10.0.0.1"), Rec("b.svc.test", 8082, 10, 20, "10.0.0.2", "10.0.0.3"), Rec("c.svc.test", 9000, 20, 0, "10.0.0.4"));
                    using (OriginAddressExpansionService svc = Service(s, srv))
                    {
                        await svc.RefreshAsync();
                        Check.Equal("api@10.0.0.1:8081,api@10.0.0.2:8082,api@10.0.0.3:8082,api@10.0.0.4:9000", Ids(api), "instances");
                        OriginServer a = api.Instances[0];
                        Check.Equal(8081, a.Port, "SRV port");
                        Check.Equal("api.svc.test", a.Hostname, "hostname kept for Host and TLS");
                        Check.Equal("a.svc.test", a.SrvTarget, "target");
                        Check.Equal(10, a.SrvPriority!.Value, "priority");
                        Check.Equal(60, a.SrvWeight!.Value, "weight");
                        Check.Equal(0, a.SrvPriorityRank, "rank 0");
                        Check.Equal(1, api.Instances[3].SrvPriorityRank, "second priority is rank 1");
                        Check.True(ReferenceEquals(api, a.Parent), "parent");
                        Check.False(a.Healthy, "unhealthy until its own checks pass");

                        // Weight 60 vs 20 split over two addresses: shares 60, 10, 10 of 80, three members.
                        Check.Equal("2.25", api.Instances[0].SrvWeightScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), "a scale");
                        Check.Equal("0.38", api.Instances[1].SrvWeightScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), "b scale");
                        Check.Equal(1.0, api.Instances[3].SrvWeightScale, "alone in its priority");

                        OriginServerHealthStatus status = OriginServerHealthStatus.FromOrigin(api);
                        OriginServerHealthStatus first = status.Instances!.Single(i => i.Identifier == "api@10.0.0.1:8081");
                        Check.Equal("a.svc.test", first.SrvTarget, "status target");
                        Check.Equal(10, first.SrvPriority!.Value, "status priority");
                        Check.Equal(60, first.SrvWeight!.Value, "status weight");
                        Check.True(OriginServerHealthStatus.FromOrigin(new OriginServer { Identifier = "plain" }).SrvTarget == null, "plain origins have no SRV fields");
                    }
                }),

                AsyncCase("TargetsWithoutAddresses", "A target without additional addresses is resolved with the address resolver; one that does not resolve is skipped", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer api);
                    FakeSrv srv = new FakeSrv();
                    srv.Set(30, Rec("a.svc.test", 8081, 10, 1), Rec("gone.svc.test", 8082, 10, 1));
                    FakeAddresses dns = new FakeAddresses();
                    dns.Map("a.svc.test", "10.0.0.7");
                    using (OriginAddressExpansionService svc = Service(s, srv))
                    {
                        svc.Resolver = dns;
                        await svc.RefreshAsync();
                        Check.Equal("api@10.0.0.7:8081", Ids(api), "resolved target only");
                    }
                }),

                AsyncCase("RefreshFromTtl", "The next lookup follows the record TTL, clamped to MinRefreshSeconds and MaxRefreshSeconds; a failure retries", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer api);
                    api.Connection.Srv!.MinRefreshSeconds = 10;
                    api.Connection.Srv.MaxRefreshSeconds = 600;
                    FakeSrv srv = new FakeSrv();
                    using (OriginAddressExpansionService svc = Service(s, srv))
                    {
                        srv.Set(120, Rec("a.svc.test", 80, 0, 0, "10.0.0.1"));
                        await svc.RefreshAsync();
                        CheckDue(svc, api, 120, "TTL");
                        srv.Set(2, Rec("a.svc.test", 80, 0, 0, "10.0.0.1"));
                        await svc.RefreshAsync();
                        CheckDue(svc, api, 10, "TTL under the minimum");
                        srv.Set(86400, Rec("a.svc.test", 80, 0, 0, "10.0.0.1"));
                        await svc.RefreshAsync();
                        CheckDue(svc, api, 600, "TTL over the maximum");
                        srv.Set(null, Rec("a.svc.test", 80, 0, 0, "10.0.0.1"));
                        await svc.RefreshAsync();
                        CheckDue(svc, api, 600, "no TTL: the maximum");

                        int before = srv.Calls;
                        await svc.PassAsync();
                        Check.Equal(before, srv.Calls, "not due: no lookup");

                        svc.RetrySeconds = 30;
                        srv.Fail = true;
                        await svc.RefreshAsync();
                        CheckDue(svc, api, 30, "failure retries after RetrySeconds within the bounds");
                    }
                }),

                AsyncCase("FailureKeepsInstances", "A failed lookup, an empty answer, and targets that do not resolve keep the current instances", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer api);
                    FakeSrv srv = new FakeSrv();
                    srv.Set(30, Rec("a.svc.test", 80, 0, 0, "10.0.0.1"));
                    using (OriginAddressExpansionService svc = Service(s, srv))
                    {
                        await svc.RefreshAsync();
                        srv.Fail = true;
                        await svc.RefreshAsync();
                        Check.Equal("api@10.0.0.1:80", Ids(api), "failure");
                        Check.False(api.Instances[0].IsDraining, "not drained");
                        srv.Fail = false;
                        srv.Set(30);
                        await svc.RefreshAsync();
                        Check.Equal("api@10.0.0.1:80", Ids(api), "empty answer");
                        Check.False(api.Instances[0].IsDraining, "still not drained");
                    }
                }),

                AsyncCase("Lifecycle", "A record that leaves drains its instance until idle and then removes it; a changed port is a new instance; a changed Name drains every old instance; removing Srv removes all", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer api);
                    FakeSrv srv = new FakeSrv();
                    srv.Set(30, Rec("a.svc.test", 80, 0, 0, "10.0.0.1"), Rec("b.svc.test", 80, 0, 0, "10.0.0.2"));
                    List<string> removed = new List<string>();
                    using (OriginAddressExpansionService svc = Service(s, srv))
                    {
                        svc.InstanceRemoved = id => removed.Add(id);
                        await svc.RefreshAsync();
                        OriginServer b = api.Instances.Single(i => i.SrvTarget == "b.svc.test");
                        Interlocked.Increment(ref b.ActiveRequests);
                        srv.Set(30, Rec("a.svc.test", 80, 0, 0, "10.0.0.1"));
                        await svc.RefreshAsync();
                        Check.True(b.IsDraining, "draining");
                        Check.Equal(2, api.Instances.Count, "kept while busy");
                        Interlocked.Decrement(ref b.ActiveRequests);
                        await svc.PassAsync();
                        Check.Equal("api@10.0.0.1:80", Ids(api), "removed once idle");
                        Check.Equal("api@10.0.0.2:80", String.Join(",", removed), "removal reported");

                        srv.Set(30, Rec("a.svc.test", 81, 0, 0, "10.0.0.1"));
                        await svc.RefreshAsync();
                        await svc.PassAsync();
                        Check.Equal("api@10.0.0.1:81", Ids(api), "port change: new instance, old one drained and removed");

                        srv.Set(30, Rec("a.svc.test", 82, 5, 7, "10.0.0.1"), Rec("z.svc.test", 81, 0, 0, "10.0.0.1"));
                        await svc.RefreshAsync();
                        OriginServer kept = api.Instances.Single(i => i.Port == 81);
                        Check.Equal("z.svc.test", kept.SrvTarget, "existing instance takes the new record's values");

                        api.Connection.Srv!.Name = "_http._tcp.other.test";
                        srv.Set(30, Rec("x.other.test", 80, 0, 0, "10.0.9.1"));
                        await svc.RefreshAsync();
                        Check.True(api.Instances.Where(i => i.Address!.ToString() == "10.0.0.1").All(i => i.IsDraining), "a changed Name drains every old instance");
                        Check.True(api.Instances.Single(i => i.Address!.ToString() == "10.0.9.1").IsDraining == false, "new instance takes requests");

                        api.Connection.Srv = null;
                        await svc.PassAsync();
                        Check.Equal(0, api.Instances.Count, "SRV off: instances removed");
                    }
                }),

                AsyncCase("PriorityAndWeightInSelection", "HTTP selection uses only the lowest SRV priority with an available instance and splits it by SRV weight; the binding priority still comes first", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer api);
                    FakeSrv srv = new FakeSrv();
                    srv.Set(30, Rec("a.svc.test", 80, 10, 75, "10.0.0.1"), Rec("b.svc.test", 80, 10, 25, "10.0.0.2"), Rec("c.svc.test", 80, 20, 0, "10.0.0.3"));
                    using (OriginAddressExpansionService svc = Service(s, srv))
                    {
                        await svc.RefreshAsync();
                        foreach (OriginServer i in api.Instances) i.Healthy = true;
                        OriginServer backup = new OriginServer { Identifier = "backup", Hostname = "127.0.0.1", Port = 9 };
                        backup.Healthy = true;
                        List<OriginServer> origins = new List<OriginServer> { api, backup };
                        ApiEndpoint ep = new ApiEndpoint
                        {
                            Identifier = "ep",
                            LoadBalancing = LoadBalancingMode.Weighted,
                            OriginBindings = new List<OriginBinding> { new OriginBinding("api"), new OriginBinding("backup") { Priority = 1 } }
                        };
                        Random rng = new Random(11);
                        Dictionary<string, int> counts = new Dictionary<string, int>();
                        for (int n = 0; n < 4000; n++)
                        {
                            string id = Select(ep, origins, rng);
                            counts[id] = counts.TryGetValue(id, out int c) ? c + 1 : 1;
                        }
                        Check.False(counts.ContainsKey("api@10.0.0.3:80") || counts.ContainsKey("backup"), "only priority 10: " + String.Join(",", counts.Keys));
                        int a = counts["api@10.0.0.1:80"];
                        Check.True(a > 2700 && a < 3300, "weight 75 of 100: " + a);

                        api.Instances[0].Healthy = false;
                        api.Instances[1].Healthy = false;
                        Check.Equal("api@10.0.0.3:80", Select(ep, origins, rng), "next SRV priority");
                        api.Instances[2].Healthy = false;
                        Check.Equal("backup", Select(ep, origins, rng), "then the next binding priority");

                        foreach (OriginServer i in api.Instances) i.Healthy = true;
                        ep.LoadBalancing = LoadBalancingMode.RoundRobin;
                        HashSet<string> rr = new HashSet<string>(Enumerable.Range(0, 6).Select(_ => Select(ep, origins, rng)));
                        Check.Equal("api@10.0.0.1:80,api@10.0.0.2:80", String.Join(",", rr.OrderBy(x => x)), "round robin in the active SRV priority, ignoring weight");
                    }
                }),

                AsyncCase("TcpFailoverOrder", "TCP candidates list the lowest SRV priority first, then the next, as the failover order", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer api);
                    api.Type = OriginTypeEnum.Tcp;
                    FakeSrv srv = new FakeSrv();
                    srv.Set(30, Rec("c.svc.test", 6379, 20, 0, "10.0.0.3"), Rec("a.svc.test", 6379, 10, 0, "10.0.0.1"), Rec("b.svc.test", 6379, 10, 0, "10.0.0.2"));
                    using (OriginAddressExpansionService svc = Service(s, srv))
                    {
                        await svc.RefreshAsync();
                        foreach (OriginServer i in api.Instances) i.Healthy = true;
                        TcpEndpoint ep = new TcpEndpoint { Identifier = "t", Listener = "tcp1", OriginServers = new List<string> { "api" } };
                        for (int n = 0; n < 4; n++)
                        {
                            List<OriginServer> c = TcpOriginSelector.Candidates(ep, s.Origins, DateTime.UtcNow);
                            Check.Equal(3, c.Count, "every instance");
                            Check.Equal("api@10.0.0.3:6379", c[2].Identifier, "priority 20 last");
                        }
                        ep.LoadBalancing = LoadBalancingMode.FirstAvailable;
                        Check.Equal("api@10.0.0.1:6379,api@10.0.0.2:6379,api@10.0.0.3:6379", String.Join(",", TcpOriginSelector.Candidates(ep, s.Origins, DateTime.UtcNow).Select(o => o.Identifier)), "first available");
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v7.4 unit: DNS SRV discovery", cases: cases);
        }

        /// <summary>
        /// Build the integration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                IntCase("DnsClientUdpAndTcp", "The DNS client gets SRV answers over UDP, asks again over TCP after a truncated answer, and moves to the next server when one is silent or fails", async ct =>
                {
                    using (TestDnsServer dns = new TestDnsServer())
                    using (TestDnsServer silent = new TestDnsServer { Silent = true })
                    {
                        dns.SetSrv(SrvName, "10 60 8080 a.svc.test", "20 0 9090 b.svc.test");
                        dns.SetAddresses("a.svc.test", "10.0.0.1", "fd00::1");
                        DnsClient client = new DnsClient(new[] { dns.EndPoint }) { TimeoutMs = 2000 };
                        DnsResponse r = await client.QueryAsync(SrvName, DnsRecordTypeEnum.SRV, ct).ConfigureAwait(false);
                        Check.Equal(2, r.Answers.Count, "answers");
                        Check.Equal(2, r.Additionals.Count, "additional");
                        Check.Equal(1, dns.UdpQueries, "UDP");

                        dns.TruncateUdp = true;
                        r = await client.QueryAsync(SrvName, DnsRecordTypeEnum.SRV, ct).ConfigureAwait(false);
                        Check.Equal(2, r.Answers.Count, "answers over TCP");
                        Check.Equal(1, dns.TcpQueries, "TCP after TC");
                        dns.TruncateUdp = false;

                        DnsResponse nx = await client.QueryAsync("missing.test", DnsRecordTypeEnum.SRV, ct).ConfigureAwait(false);
                        Check.Equal(3, nx.ResponseCode, "NXDOMAIN is an answer");

                        DnsClient failover = new DnsClient(new[] { silent.EndPoint, dns.EndPoint }) { TimeoutMs = 300 };
                        r = await failover.QueryAsync(SrvName, DnsRecordTypeEnum.SRV, ct).ConfigureAwait(false);
                        Check.Equal(2, r.Answers.Count, "second server answered");

                        dns.ServerFailure = true;
                        await Check.ThrowsAsync<DnsQueryException>(() => new DnsClient(new[] { dns.EndPoint }) { TimeoutMs = 300 }.QueryAsync(SrvName, DnsRecordTypeEnum.SRV, ct), "SERVFAIL from every server");
                    }
                }),

                IntCase("ResolverWithoutAdditional", "DnsOriginSrvResolver asks for A and AAAA records when the answer has no additional section, and uses the lowest TTL", async ct =>
                {
                    using (TestDnsServer dns = new TestDnsServer { IncludeAdditional = false, Ttl = 42 })
                    {
                        dns.SetSrv(SrvName, "10 1 8080 a.svc.test", "10 1 8081 b.svc.test", "10 1 8082 .");
                        dns.SetAddresses("a.svc.test", "10.0.0.1", "fd00::1");
                        SrvLookupResult result = await new DnsOriginSrvResolver().ResolveAsync(new OriginSrvSettings { Name = SrvName, Resolvers = new List<string> { dns.ResolverEntry } }, ct).ConfigureAwait(false);
                        Check.Equal(2, result.Records.Count, "the '.' target is not a service");
                        SrvTargetRecord a = result.Records.Single(x => x.Target == "a.svc.test");
                        Check.Equal("10.0.0.1,fd00::1", String.Join(",", a.Addresses.Select(x => x.ToString()).OrderBy(x => x)), "A and AAAA");
                        Check.Equal(0, result.Records.Single(x => x.Target == "b.svc.test").Addresses.Count, "b has no addresses (left to the address resolver)");
                        Check.Equal(42, result.TtlSeconds!.Value, "TTL");
                    }
                }),

                IntCase("ProxyToDiscoveredInstances", "An origin with Connection.Srv proxies to the SRV targets' ports after their health checks pass, balances over them, and fails over to the next SRV priority", async ct =>
                {
                    using (TestDnsServer dns = new TestDnsServer())
                    using (ProxyHarness h = new ProxyHarness(new List<string> { "Server 1", "Server 2", "Server 3" }, waitForHealthy: false, configure: s =>
                    {
                        int p1 = s.Origins[0].Port, p2 = s.Origins[1].Port, p3 = s.Origins[2].Port;
                        dns.SetSrv(SrvName, "10 50 " + p1 + " one.svc.test", "10 50 " + p2 + " two.svc.test", "20 0 " + p3 + " three.svc.test");
                        dns.SetAddresses("one.svc.test", "127.0.0.1");
                        dns.SetAddresses("two.svc.test", "127.0.0.1");
                        dns.SetAddresses("three.svc.test", "127.0.0.1");
                        OriginServer srv = new OriginServer
                        {
                            Identifier = "svc",
                            Name = "svc",
                            Hostname = "127.0.0.1",
                            Port = 1,
                            HealthCheckIntervalMs = 500,
                            UnhealthyThreshold = 1,
                            HealthyThreshold = 1
                        };
                        srv.Connection.Srv = new OriginSrvSettings { Name = SrvName, Resolvers = new List<string> { dns.ResolverEntry }, MinRefreshSeconds = 1 };
                        s.Origins.Add(srv);
                        s.Endpoints[0].OriginServers = new List<string> { "svc" };
                    }))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        int p1 = h.Settings.Origins[0].Port, p2 = h.Settings.Origins[1].Port, p3 = h.Settings.Origins[2].Port;
                        OriginServer svc = h.Settings.Origins.Single(o => o.Identifier == "svc");
                        await WaitFor(() => svc.Instances.Count == 3 && svc.Instances.All(i => i.Healthy), "three healthy instances").ConfigureAwait(false);
                        Check.True(dns.UdpQueries > 0, "the daemon asked the configured resolver");

                        HashSet<string> seen = new HashSet<string>();
                        for (int i = 0; i < 6; i++)
                        {
                            Resp r = await Get(h, "/api/users").ConfigureAwait(false);
                            Check.Equal(200, r.Status, "status");
                            seen.Add(r.OriginId ?? "");
                        }
                        Check.Equal("svc@127.0.0.1:" + p1 + ",svc@127.0.0.1:" + p2, String.Join(",", seen.OrderBy(x => x == "svc@127.0.0.1:" + p1 ? 0 : 1)), "priority 10 targets");

                        h.Origins[0].HealthStatusCode = 500;
                        h.Origins[1].HealthStatusCode = 500;
                        await WaitFor(() => !svc.Instances.Single(i => i.Port == p1).Healthy && !svc.Instances.Single(i => i.Port == p2).Healthy, "priority 10 down").ConfigureAwait(false);
                        Check.Equal("svc@127.0.0.1:" + p3, (await Get(h, "/api/users").ConfigureAwait(false)).OriginId, "priority 20 takes over");

                        h.Origins[0].HealthStatusCode = 200;
                        h.Origins[1].HealthStatusCode = 200;
                        await WaitFor(() => svc.Instances.Where(i => i.Port != p3).All(i => i.Healthy), "priority 10 back").ConfigureAwait(false);
                        Check.True((await Get(h, "/api/users").ConfigureAwait(false)).OriginId != "svc@127.0.0.1:" + p3, "back on priority 10");

                        // A target leaves the SRV answer: its instance drains and goes away.
                        dns.SetSrv(SrvName, "10 50 " + p1 + " one.svc.test", "20 0 " + p3 + " three.svc.test");
                        await h.Daemon!.OriginExpansion!.RefreshAsync(ct).ConfigureAwait(false);
                        await WaitFor(() => svc.Instances.All(i => i.Port != p2), "two.svc.test removed").ConfigureAwait(false);
                        for (int i = 0; i < 4; i++)
                            Check.Equal("svc@127.0.0.1:" + p1, (await Get(h, "/api/users").ConfigureAwait(false)).OriginId, "only one priority 10 target");
                    }
                }),

                IntCase("TruncatedAnswerOverTcp", "A daemon whose resolver truncates UDP answers discovers the instances over TCP", async ct =>
                {
                    using (TestDnsServer dns = new TestDnsServer { TruncateUdp = true })
                    using (ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, waitForHealthy: false, configure: s =>
                    {
                        dns.SetSrv(SrvName, "0 0 " + s.Origins[0].Port + " one.svc.test");
                        dns.SetAddresses("one.svc.test", "127.0.0.1");
                        OriginServer srv = new OriginServer { Identifier = "svc", Hostname = "127.0.0.1", Port = 1, HealthCheckIntervalMs = 500, HealthyThreshold = 1 };
                        srv.Connection.Srv = new OriginSrvSettings { Name = SrvName, Resolvers = new List<string> { dns.ResolverEntry } };
                        s.Origins.Add(srv);
                        s.Endpoints[0].OriginServers = new List<string> { "svc" };
                    }))
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        OriginServer svc = h.Settings.Origins.Single(o => o.Identifier == "svc");
                        await WaitFor(() => svc.Instances.Count == 1 && svc.Instances[0].Healthy, "instance healthy").ConfigureAwait(false);
                        Check.True(dns.TcpQueries > 0, "TCP used");
                        Check.Equal(200, (await Get(h, "/api/users").ConfigureAwait(false)).Status, "proxied");
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: IntegrationSuiteId, displayName: "v7.4 integration: DNS SRV discovery", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(UnitSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor AsyncCase(string caseId, string displayName, Func<Task> body)
        {
            return PolicyTestKit.AsyncCase(UnitSuiteId, caseId, displayName, body);
        }

        private static TestCaseDescriptor IntCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId: IntegrationSuiteId, caseId: caseId, displayName: displayName, executeAsync: body);
        }

        private static LoggingModule CreateQuietLogging()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Alert;
            return logging;
        }

        private static byte[] Name(params string[] labels)
        {
            List<byte> bytes = new List<byte>();
            foreach (string label in labels)
            {
                bytes.Add((byte)label.Length);
                bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
            }
            bytes.Add(0);
            return bytes.ToArray();
        }

        private static byte[] Concat(params byte[][] parts)
        {
            return parts.SelectMany(p => p).ToArray();
        }

        private static string Srv(DnsResourceRecord r)
        {
            return r.Priority + "/" + r.Weight + "/" + r.Port + "/" + r.Target + "/" + r.Ttl;
        }

        private static string Entry(string text)
        {
            Check.True(DnsServerDiscovery.TryParseServer(text, out IPEndPoint? ep), "parses: " + text);
            return ep!.ToString();
        }

        private static List<string> OriginErrors(Action<OriginServer> configure)
        {
            OriginServer o = new OriginServer { Identifier = "o", Hostname = "api.svc.test", Port = 443 };
            configure(o);
            return PolicyValidator.ValidateOrigin(o, o.Ssl);
        }

        private static OriginServer SrvOrigin(string id)
        {
            OriginServer o = new OriginServer { Identifier = id, Hostname = id + ".svc.test", Port = 1 };
            o.Connection.Srv = new OriginSrvSettings { Name = SrvName };
            return o;
        }

        private static SwitchboardSettings Settings(out OriginServer api)
        {
            SwitchboardSettings s = new SwitchboardSettings();
            api = SrvOrigin("api");
            s.Origins.Add(api);
            return s;
        }

        private static OriginAddressExpansionService Service(SwitchboardSettings settings, FakeSrv srv)
        {
            return new OriginAddressExpansionService(settings, _Logging) { SrvResolver = srv };
        }

        private static SrvTargetRecord Rec(string target, int port, int priority, int weight, params string[] addresses)
        {
            return new SrvTargetRecord { Target = target, Port = port, Priority = priority, Weight = weight, Addresses = addresses.Select(IPAddress.Parse).ToList() };
        }

        private static string Ids(OriginServer origin)
        {
            return String.Join(",", origin.Instances.Select(i => i.Identifier));
        }

        private static void CheckDue(OriginAddressExpansionService svc, OriginServer origin, int seconds, string label)
        {
            DateTime? due = svc.NextRefreshUtc(origin);
            Check.True(due.HasValue, label + ": scheduled");
            double inSeconds = (due!.Value - DateTime.UtcNow).TotalSeconds;
            Check.True(inSeconds > seconds - 5 && inSeconds <= seconds + 1, label + ": due in " + inSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s, expected " + seconds);
        }

        private static string Select(ApiEndpoint ep, List<OriginServer> origins, Random rng)
        {
            lock (ep)
            {
                RequestFacts facts = PolicyTestKit.Facts();
                OriginSelection selection = OriginSelector.SelectOrigin(ep, origins, facts, null, null, rng, DateTime.UtcNow);
                return selection.Origin?.Identifier ?? "(none)";
            }
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        private static async Task<Resp> Get(ProxyHarness h, string path)
        {
            using (HttpResponseMessage resp = await _Http.GetAsync(h.Url(path)).ConfigureAwait(false))
            {
                Resp r = new Resp { Status = (int)resp.StatusCode };
                if (resp.Headers.TryGetValues("x-sb-origin-id", out IEnumerable<string>? values)) r.OriginId = values.FirstOrDefault();
                return r;
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Resp
        {
            public int Status { get; set; }

            public string? OriginId { get; set; }
        }

        private sealed class FakeSrv : IOriginSrvResolver
        {
            private volatile SrvLookupResult _Result = new SrvLookupResult();
            private int _Calls;

            public bool Fail { get; set; }

            public int Calls => Volatile.Read(ref _Calls);

            public void Set(int? ttl, params SrvTargetRecord[] records)
            {
                _Result = new SrvLookupResult { TtlSeconds = ttl, Records = records.ToList() };
            }

            public Task<SrvLookupResult> ResolveAsync(OriginSrvSettings settings, CancellationToken token)
            {
                Interlocked.Increment(ref _Calls);
                if (Fail) throw new DnsQueryException("test failure");
                SrvLookupResult current = _Result;
                return Task.FromResult(new SrvLookupResult
                {
                    TtlSeconds = current.TtlSeconds,
                    Records = current.Records.Select(r => new SrvTargetRecord { Target = r.Target, Port = r.Port, Priority = r.Priority, Weight = r.Weight, Addresses = r.Addresses.ToList() }).ToList()
                });
            }
        }

        private sealed class FakeAddresses : IOriginAddressResolver
        {
            private readonly ConcurrentDictionary<string, List<IPAddress>> _ByHost = new ConcurrentDictionary<string, List<IPAddress>>(StringComparer.OrdinalIgnoreCase);

            public void Map(string hostname, params string[] addresses)
            {
                _ByHost[hostname] = addresses.Select(IPAddress.Parse).ToList();
            }

            public Task<IReadOnlyList<IPAddress>> ResolveAsync(string hostname, CancellationToken token)
            {
                if (_ByHost.TryGetValue(hostname, out List<IPAddress>? addresses)) return Task.FromResult<IReadOnlyList<IPAddress>>(addresses.ToList());
                throw new SocketException((int)SocketError.HostNotFound);
            }
        }

        #endregion
    }
}
