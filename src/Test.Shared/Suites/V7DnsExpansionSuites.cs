namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics.Metrics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Tcp;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 item D1: origins expanded from DNS (<c>Connection.ExpandAddresses</c>). The unit suite drives
    /// <see cref="OriginAddressExpansionService"/> with a test resolver: scale up, scale down (drain, then removal
    /// once idle), address change, failures, <c>HealthFrom</c> pairing by address, selection over instances, and
    /// telemetry names. The integration suite proxies to two instances of one hostname on 127.0.0.1 and ::1.
    /// </summary>
    public static class V7DnsExpansionSuites
    {
        #region Private-Members

        private const string UnitSuiteId = "V7Unit_DnsExpansion";
        private const string IntegrationSuiteId = "V7Int_DnsExpansion";
        private const string AdminToken = "sbadmin";
        private const string Base = "/_sb/v1.0";
        private const string TestHost = "nodes.switchboard-test.invalid";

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
                Case("ScaleUp", "Each address becomes an instance named origin@address that keeps the hostname and starts unhealthy", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    TestResolver dns = new TestResolver("10.0.0.1");
                    using (OriginAddressExpansionService svc = Service(s, dns))
                    {
                        await svc.RefreshAsync();
                        Check.Equal("web@10.0.0.1", Ids(web), "one instance");
                        OriginServer first = web.Instances[0];
                        Check.True(ReferenceEquals(web, first.Parent), "parent");
                        Check.Equal(TestHost, first.Hostname, "hostname kept for Host and TLS");
                        Check.Equal("10.0.0.1", first.Address!.ToString(), "address");
                        Check.Equal(web.Port, first.Port, "port");
                        Check.False(first.Healthy, "unhealthy until its own checks pass");

                        dns.Set("10.0.0.3", "10.0.0.1", "10.0.0.2", "10.0.0.2");
                        await svc.RefreshAsync();
                        Check.Equal("web@10.0.0.1,web@10.0.0.2,web@10.0.0.3", Ids(web), "three instances, sorted, deduplicated");
                        Check.True(ReferenceEquals(first, web.Instances[0]), "existing instance kept with its state");
                    }
                }),

                Case("ScaleDownDrains", "An address that leaves DNS drains, stays while requests are in flight, then is removed", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    TestResolver dns = new TestResolver("10.0.0.1", "10.0.0.2");
                    List<string> removed = new List<string>();
                    using (OriginAddressExpansionService svc = Service(s, dns))
                    {
                        svc.InstanceRemoved = id => removed.Add(id);
                        await svc.RefreshAsync();
                        OriginServer gone = web.Instances.Single(i => i.Identifier == "web@10.0.0.2");
                        Interlocked.Increment(ref gone.ActiveRequests);

                        dns.Set("10.0.0.1");
                        await svc.RefreshAsync();
                        Check.Equal("web@10.0.0.1,web@10.0.0.2", Ids(web), "kept while busy");
                        Check.True(gone.IsDraining && gone.Draining && gone.DrainStartedUtc.HasValue, "draining");
                        OriginDrainStatus st = OriginDrainStatus.FromOrigin(web, s.Origins);
                        Check.True(st.Instances!.Single(i => i.Identifier == gone.Identifier).AddressRemoved, "status shows the removed address");
                        Check.Equal(1L, st.InFlightRequests, "parent counts its instances");

                        await svc.PassAsync();
                        Check.Equal(2, web.Instances.Count, "still busy");
                        Interlocked.Decrement(ref gone.ActiveRequests);
                        await svc.PassAsync();
                        Check.Equal("web@10.0.0.1", Ids(web), "removed once idle");
                        Check.Equal("web@10.0.0.2", String.Join(",", removed), "removal reported (connection pool released)");
                    }
                }),

                Case("AddressChange", "A replaced address drains while the new one joins; an address that comes back is restored", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    TestResolver dns = new TestResolver("10.0.0.1");
                    using (OriginAddressExpansionService svc = Service(s, dns))
                    {
                        await svc.RefreshAsync();
                        OriginServer old = web.Instances[0];
                        Interlocked.Increment(ref old.PendingRequests);
                        dns.Set("10.0.0.9");
                        await svc.RefreshAsync();
                        Check.Equal("web@10.0.0.1,web@10.0.0.9", Ids(web), "old and new");
                        Check.True(old.IsDraining, "old draining");
                        Check.False(web.Instances[1].IsDraining, "new takes requests");

                        dns.Set("10.0.0.1", "10.0.0.9");
                        await svc.RefreshAsync();
                        Check.False(old.IsDraining, "restored");
                        Interlocked.Decrement(ref old.PendingRequests);
                        await svc.PassAsync();
                        Check.Equal(2, web.Instances.Count, "a restored instance is not removed");
                    }
                }),

                Case("RefreshInterval", "An origin is re-resolved every DnsRefreshSeconds; with 0 it is resolved once, and again only when its hostname changes", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    web.Connection.DnsRefreshSeconds = 1;
                    OriginServer api = Expanded("api", OriginTypeEnum.Http);
                    s.Origins.Add(api);
                    TestResolver dns = new TestResolver();
                    dns.Map("web", TestHost, "10.0.0.1");
                    dns.Map("api", "api.test", "10.0.1.1");
                    using (OriginAddressExpansionService svc = Service(s, dns))
                    {
                        await svc.PassAsync();
                        Check.Equal(1, dns.Calls(TestHost), "web resolved on the first pass");
                        Check.Equal(1, dns.Calls("api.test"), "api resolved on the first pass");

                        dns.Map("web", TestHost, "10.0.0.1", "10.0.0.2");
                        dns.Map("api", "api.test", "10.0.1.1", "10.0.1.2");
                        await svc.PassAsync();
                        Check.Equal(1, dns.Calls(TestHost), "web not due yet");
                        Check.Equal("web@10.0.0.1", Ids(web), "no change before the refresh is due");

                        await Task.Delay(1200);
                        await svc.PassAsync();
                        Check.Equal(2, dns.Calls(TestHost), "web due after DnsRefreshSeconds");
                        Check.Equal("web@10.0.0.1,web@10.0.0.2", Ids(web), "scaled up on the refresh, with no configuration change");
                        Check.Equal(1, dns.Calls("api.test"), "DnsRefreshSeconds 0 resolves once");
                        Check.Equal("api@10.0.1.1", Ids(api), "api unchanged");

                        OriginServer before = api.Instances[0];
                        Interlocked.Increment(ref before.ActiveRequests);
                        dns.Map("api", "api2.test", "10.0.2.1");
                        api.Hostname = "api2.test";
                        await svc.PassAsync();
                        Check.Equal(1, dns.Calls("api2.test"), "a hostname change resolves at once");
                        Check.Equal("api@10.0.1.1,api@10.0.2.1", Ids(api), "new hostname's instance joins, old one stays while it drains");
                        Check.True(before.IsDraining, "the old hostname's instance drains");
                        Interlocked.Decrement(ref before.ActiveRequests);
                        await svc.PassAsync();
                        Check.Equal("api@10.0.2.1", Ids(api), "the idle old instance is removed");
                    }
                }),

                Case("NewAddressSlowStart", "A new address takes no requests until its checks pass, then ramps up over SlowStartMs while established instances keep full weight", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    web.SlowStartMs = 60000;
                    TestResolver dns = new TestResolver("10.0.0.1");
                    using (OriginAddressExpansionService svc = Service(s, dns))
                    {
                        await svc.RefreshAsync();
                        DateTime now = DateTime.UtcNow;
                        OriginServer established = web.Instances[0];
                        lock (established.Lock)
                        {
                            established.Healthy = true;
                            established.LastHealthyUtc = now.AddMinutes(-10);
                        }

                        dns.Set("10.0.0.1", "10.0.0.2");
                        await svc.RefreshAsync();
                        OriginServer joined = web.Instances.Single(i => i.Identifier == "web@10.0.0.2");
                        Check.Equal(60000, joined.SlowStartMs, "slow start copied from the origin");
                        Check.False(joined.Healthy, "a new address starts unhealthy");
                        Check.True(joined.LastHealthyUtc == null, "and has never been healthy");

                        ApiEndpoint ep = new ApiEndpoint { Identifier = "ep", OriginServers = new List<string> { "web" }, LoadBalancing = LoadBalancingMode.Weighted };
                        Random rng = new Random(11);
                        Check.Equal(0, CountPicks(ep, s.Origins, joined.Identifier, rng, now, 500), "no requests before its first passing checks");

                        // The health checker marks the instance healthy at "now"; the ramp starts there.
                        lock (joined.Lock)
                        {
                            joined.Healthy = true;
                            joined.LastHealthyUtc = now;
                        }
                        int early = CountPicks(ep, s.Origins, joined.Identifier, rng, now.AddSeconds(3), 1000);
                        int middle = CountPicks(ep, s.Origins, joined.Identifier, rng, now.AddSeconds(30), 1000);
                        int done = CountPicks(ep, s.Origins, joined.Identifier, rng, now.AddSeconds(61), 1000);
                        Check.True(early > 0 && early < 150, "about 9% at the slow start floor: " + early);
                        Check.True(middle > 230 && middle < 430, "about 33% halfway: " + middle);
                        Check.True(done > 420 && done < 580, "about 50% once ramped: " + done);
                    }
                }),

                Case("TcpInstancesPairedByAddress", "A Tcp origin expanded from DNS offers TCP endpoints its instances, each following the HTTP instance at its address and counting its own connections", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer rest);
                    OriginServer resp = Expanded("resp", OriginTypeEnum.Tcp);
                    resp.HealthFrom = "web";
                    s.Origins.Add(resp);
                    OriginStateResolver.Resolve(s.Origins);
                    using (OriginAddressExpansionService svc = Service(s, new TestResolver("10.0.0.1", "10.0.0.2")))
                    {
                        await svc.RefreshAsync();
                        OriginServer rest1 = rest.Instances.Single(i => i.Address!.ToString() == "10.0.0.1");
                        OriginServer rest2 = rest.Instances.Single(i => i.Address!.ToString() == "10.0.0.2");
                        TcpEndpoint ep = new TcpEndpoint { Identifier = "resp-ep", Listener = "tcp1", OriginServers = new List<string> { "resp" } };

                        lock (rest1.Lock) rest1.Healthy = true;
                        Check.Equal("resp@10.0.0.1", String.Join(",", TcpOriginSelector.Candidates(ep, s.Origins, DateTime.UtcNow).Select(o => o.Identifier)), "only the instance whose REST partner is healthy");

                        lock (rest2.Lock) rest2.Healthy = true;
                        OriginServer resp1 = resp.Instances.Single(i => i.Identifier == "resp@10.0.0.1");
                        resp1.TcpConnectionOpened();
                        resp1.TcpConnectionOpened();
                        ep.LoadBalancing = LoadBalancingMode.LeastConnections;
                        List<OriginServer> order = TcpOriginSelector.Candidates(ep, s.Origins, DateTime.UtcNow);
                        Check.Equal("resp@10.0.0.2,resp@10.0.0.1", String.Join(",", order.Select(o => o.Identifier)), "connections are counted per instance");
                        Check.Equal(0L, resp.TcpConnections, "the parent holds no connections itself");
                        Check.Equal(2L, OriginServerHealthStatus.FromOrigin(resp).TcpConnections, "the health API sums its instances");

                        rest1.ApplyDrain(true, null);
                        Check.Equal("resp@10.0.0.2", String.Join(",", TcpOriginSelector.Candidates(ep, s.Origins, DateTime.UtcNow).Select(o => o.Identifier)), "draining a REST instance drains the RESP instance on the same node");
                    }
                }),

                Case("InstanceDrainListsPairedFollowers", "The drain status of an instance lists the follower instances paired with it by address and counts their connections", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer rest);
                    OriginServer resp = Expanded("resp", OriginTypeEnum.Tcp);
                    resp.HealthFrom = "web";
                    s.Origins.Add(resp);
                    OriginServer plain = new OriginServer { Identifier = "plain", Hostname = TestHost, Port = 9, HealthFrom = "web" };
                    s.Origins.Add(plain);
                    OriginStateResolver.Resolve(s.Origins);
                    using (OriginAddressExpansionService svc = Service(s, new TestResolver("10.0.0.1", "10.0.0.2")))
                    {
                        await svc.RefreshAsync();
                        OriginServer rest1 = rest.Instances.Single(i => i.Address!.ToString() == "10.0.0.1");
                        OriginServer resp1 = resp.Instances.Single(i => i.Address!.ToString() == "10.0.0.1");
                        resp1.TcpConnectionOpened();
                        rest1.ApplyDrain(true, DateTime.UtcNow);

                        OriginDrainStatus st = OriginDrainStatus.FromOrigin(rest1, s.Origins);
                        Check.Equal("resp@10.0.0.1", String.Join(",", st.Followers), "the paired instance, not the other address and not origin-level followers");
                        Check.Equal(1, st.FollowerCount, "follower count");
                        Check.Equal(1L, st.TcpConnections, "its connections are counted");
                        Check.False(st.Idle, "not idle while the follower holds a connection");

                        OriginDrainStatus parent = OriginDrainStatus.FromOrigin(rest, s.Origins);
                        Check.Equal("plain,resp", String.Join(",", parent.Followers), "the origin still lists origin-level followers only");
                    }
                }),

                Case("HealthSummarizesInstances", "The health of an expanded origin summarizes its instances, not the parent's own stale state", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    // The parent's own state from before expansion: one passing check at creation.
                    DateTime created = DateTime.UtcNow.AddHours(-1);
                    lock (web.Lock)
                    {
                        web.Healthy = true;
                        web.HealthCheckSuccess = 1;
                        web.FirstCheckUtc = created;
                        web.LastCheckUtc = created;
                        web.LastError = "stale";
                        web.CheckHistory.Add(new HealthCheckRecord(created, true));
                    }

                    TestResolver dns = new TestResolver("10.0.0.1", "10.0.0.2", "10.0.0.3");
                    using (OriginAddressExpansionService svc = Service(s, dns))
                    {
                        await svc.RefreshAsync();
                        OriginServerHealthStatus none = OriginServerHealthStatus.FromOrigin(web);
                        Check.False(none.IsHealthy, "no instance checked yet: not healthy, whatever the parent's own state");
                        Check.Equal(0, none.HealthyInstanceCount, "no healthy instance");
                        Check.Equal(3, none.InstanceCount, "three instances");
                        Check.True(none.ConsecutiveSuccesses == null && none.ConsecutiveFailures == null, "no counters for the parent");
                        Check.True(none.LastError == null, "the parent's stale error is not reported");
                        Check.Equal(0, none.History.Count, "no instance history yet");
                        Check.True(none.FirstCheckUtc == null && none.LastCheckUtc == null, "no check times yet");

                        DateTime now = DateTime.UtcNow;
                        OriginServer a = web.Instances[0];
                        OriginServer b = web.Instances[1];
                        lock (a.Lock)
                        {
                            a.Healthy = true;
                            a.FirstCheckUtc = now.AddSeconds(-30);
                            a.LastCheckUtc = now.AddSeconds(-2);
                            a.CheckHistory.Add(new HealthCheckRecord(now.AddSeconds(-30), true));
                            a.CheckHistory.Add(new HealthCheckRecord(now.AddSeconds(-2), true));
                        }
                        lock (b.Lock)
                        {
                            b.Healthy = false;
                            b.FirstCheckUtc = now.AddSeconds(-20);
                            b.LastCheckUtc = now.AddSeconds(-1);
                            b.LastError = "connection refused";
                            b.CheckHistory.Add(new HealthCheckRecord(now.AddSeconds(-1), false));
                        }

                        OriginServerHealthStatus st = OriginServerHealthStatus.FromOrigin(web);
                        Check.True(st.IsHealthy, "healthy while any instance is");
                        Check.Equal(1, st.HealthyInstanceCount, "one healthy instance");
                        Check.Equal(3, st.InstanceCount, "of three");
                        Check.True(st.FirstCheckUtc == now.AddSeconds(-30), "first check is the earliest over the instances");
                        Check.True(st.LastCheckUtc == now.AddSeconds(-1), "last check is the latest over the instances");
                        Check.Equal(3, st.History.Count, "instance histories merged");
                        Check.True(st.History[0].TimestampUtc <= st.History[1].TimestampUtc && st.History[1].TimestampUtc <= st.History[2].TimestampUtc, "merged in time order");
                        Check.False(st.History.Any(r => r.TimestampUtc == created), "the parent's own check is not in the history");
                        Check.True(st.ConsecutiveSuccesses == null && st.ConsecutiveFailures == null && st.LastError == null, "parent counters and error omitted");
                        Check.True(st.Instances!.All(i => i.ConsecutiveSuccesses.HasValue && i.ConsecutiveFailures.HasValue), "instances keep their counters");
                        Check.Equal("connection refused", st.Instances!.Single(i => i.Identifier == b.Identifier).LastError, "instances keep their errors");

                        // An instance whose address left DNS drains, counted in the total but never as healthy.
                        dns.Set("10.0.0.2", "10.0.0.3");
                        Interlocked.Increment(ref a.ActiveRequests);
                        await svc.RefreshAsync();
                        OriginServerHealthStatus gone = OriginServerHealthStatus.FromOrigin(web);
                        Check.Equal(3, gone.InstanceCount, "the draining instance is still listed");
                        Check.Equal(0, gone.HealthyInstanceCount, "a removed address is not counted healthy");
                        Check.False(gone.IsHealthy, "no healthy instance in DNS");
                        Interlocked.Decrement(ref a.ActiveRequests);
                    }
                }),

                Case("FailuresKeepInstances", "A failed or empty resolution keeps the current instances", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    TestResolver dns = new TestResolver("10.0.0.1", "10.0.0.2");
                    using (OriginAddressExpansionService svc = Service(s, dns))
                    {
                        await svc.RefreshAsync();
                        dns.Fail = true;
                        await svc.RefreshAsync();
                        Check.Equal(2, web.Instances.Count, "kept on failure");
                        dns.Fail = false;
                        dns.Set();
                        await svc.RefreshAsync();
                        Check.Equal(2, web.Instances.Count, "kept on an empty answer");
                        Check.False(web.Instances.Any(i => i.IsDraining), "nothing drained");
                    }
                }),

                Case("ExpansionOff", "Turning expansion off removes the instances and the origin is used as configured", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    using (OriginAddressExpansionService svc = Service(s, new TestResolver("10.0.0.1")))
                    {
                        await svc.RefreshAsync();
                        Check.Equal(1, web.Instances.Count, "expanded");
                        web.Connection.ExpandAddresses = false;
                        await svc.PassAsync();
                        Check.Equal(0, web.Instances.Count, "no instances");
                    }
                }),

                Case("SettingsFollowParent", "Instances copy the origin's settings on each pass and its labels for telemetry", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    using (OriginAddressExpansionService svc = Service(s, new TestResolver("10.0.0.1")))
                    {
                        await svc.RefreshAsync();
                        web.MaxParallelRequests = 77;
                        web.Labels = new Dictionary<string, string> { { "node_pool", "blue" } };
                        await svc.PassAsync();
                        Check.Equal(77, web.Instances[0].MaxParallelRequests, "setting copied");
                        Check.Equal("blue", web.Instances[0].Labels["node_pool"], "labels copied");
                        Check.True(web.Instances[0].HealthFrom == null, "instances carry no HealthFrom text");
                    }
                }),

                Case("HealthFromPairsByAddress", "Between expanded origins, each instance follows the source instance at the same address", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer rest);
                    OriginServer resp = Expanded("resp", OriginTypeEnum.Tcp);
                    resp.HealthFrom = "web";
                    OriginServer plain = new OriginServer { Identifier = "plain", Hostname = "127.0.0.1", Port = 9, HealthFrom = "web" };
                    OriginServer single = new OriginServer { Identifier = "single", Hostname = "127.0.0.1", Port = 10 };
                    OriginServer followsSingle = Expanded("follows-single", OriginTypeEnum.Tcp);
                    followsSingle.HealthFrom = "single";
                    s.Origins.AddRange(new[] { resp, plain, single, followsSingle });
                    OriginStateResolver.Resolve(s.Origins);

                    TestResolver dns = new TestResolver();
                    dns.Map("web", TestHost, "10.0.0.1", "10.0.0.2");
                    dns.Map("resp", "resp.test", "10.0.0.2", "10.0.0.1", "10.0.0.3");
                    dns.Map("follows-single", "follows-single.test", "10.0.0.7");
                    using (OriginAddressExpansionService svc = Service(s, dns))
                    {
                        await svc.RefreshAsync();
                        OriginServer rest1 = rest.Instances.Single(i => i.Address!.ToString() == "10.0.0.1");
                        OriginServer rest2 = rest.Instances.Single(i => i.Address!.ToString() == "10.0.0.2");
                        Check.True(ReferenceEquals(rest1, resp.Instances.Single(i => i.Address!.ToString() == "10.0.0.1").StateOwner), "paired .1");
                        Check.True(ReferenceEquals(rest2, resp.Instances.Single(i => i.Address!.ToString() == "10.0.0.2").StateOwner), "paired .2");
                        OriginServer lone = resp.Instances.Single(i => i.Address!.ToString() == "10.0.0.3");
                        Check.True(ReferenceEquals(lone, lone.StateOwner), "no partner: own state");
                        Check.True(ReferenceEquals(single, followsSingle.Instances[0].StateOwner), "unexpanded source: every instance follows it");
                        Check.True(ReferenceEquals(rest, plain.StateOwner), "unexpanded follower follows the expanded origin's summary");

                        lock (rest1.Lock) rest1.Healthy = true;
                        await svc.PassAsync();
                        Check.True(rest.Healthy, "the origin is healthy while an instance is");

                        rest1.ApplyDrain(true, null);
                        Check.True(resp.Instances.Single(i => i.Address!.ToString() == "10.0.0.1").IsDraining, "follower instance drains with its partner");
                        Check.False(resp.Instances.Single(i => i.Address!.ToString() == "10.0.0.2").IsDraining, "other node unaffected");
                        rest1.ApplyDrain(false, null);
                        rest.ApplyDrain(true, null);
                        Check.True(resp.Instances.All(i => i.Address!.ToString() == "10.0.0.3" || i.IsDraining), "draining the source origin drains the paired follower instances");
                        Check.True(rest.Instances.All(i => i.IsDraining), "and its own instances");
                    }
                }),

                Case("SelectionOverInstances", "Endpoints balance over instances with the binding's weight; draining and sticky keys work per instance", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    using (OriginAddressExpansionService svc = Service(s, new TestResolver("10.0.0.1", "10.0.0.2", "10.0.0.3")))
                    {
                        await svc.RefreshAsync();
                        foreach (OriginServer i in web.Instances) lock (i.Lock) i.Healthy = true;
                        ApiEndpoint ep = new ApiEndpoint { Identifier = "ep", OriginServers = new List<string> { "web" }, LoadBalancing = LoadBalancingMode.RoundRobin };
                        Random rng = new Random(3);
                        HashSet<string> seen = new HashSet<string>();
                        for (int n = 0; n < 9; n++)
                            seen.Add(OriginSelector.SelectOrigin(ep, s.Origins, Facts("10.9.0." + n), null, null, rng, DateTime.UtcNow).Origin!.Identifier);
                        Check.Equal("web@10.0.0.1,web@10.0.0.2,web@10.0.0.3", String.Join(",", seen.OrderBy(x => x, StringComparer.Ordinal)), "all instances used");

                        web.Instances[1].ApplyDrain(true, null);
                        for (int n = 0; n < 9; n++)
                            Check.True(OriginSelector.SelectOrigin(ep, s.Origins, Facts("10.9.1." + n), null, null, rng, DateTime.UtcNow).Origin!.Identifier != "web@10.0.0.2", "draining instance skipped");

                        HashSet<string> exclude = new HashSet<string> { "web@10.0.0.1" };
                        Check.Equal("web@10.0.0.3", OriginSelector.SelectOrigin(ep, s.Origins, Facts("10.9.2.1"), null, exclude, rng, DateTime.UtcNow).Origin!.Identifier, "retry excludes the tried instance");

                        ep.StickySessionEnabled = true;
                        string first = OriginSelector.SelectOrigin(ep, s.Origins, Facts("203.0.113.5"), null, null, rng, DateTime.UtcNow).Origin!.Identifier;
                        for (int n = 0; n < 5; n++)
                            Check.Equal(first, OriginSelector.SelectOrigin(ep, s.Origins, Facts("203.0.113.5"), null, null, rng, DateTime.UtcNow).Origin!.Identifier, "sticky over instances");

                        ep.PinningRules = new List<PinningRule> { new PinningRule { KeySource = RequestKeySourceEnum.Header, KeyName = "x-p", Values = new List<string> { "1" }, Origin = "web", Fallback = PinningFallbackEnum.Reject } };
                        RequestFacts pinned = Facts("203.0.113.6");
                        pinned.Headers.Add("x-p", "1");
                        OriginSelection p = OriginSelector.SelectOrigin(ep, s.Origins, pinned, null, null, rng, DateTime.UtcNow);
                        Check.True(p.Reason == SelectionReasonEnum.Pinned && p.Origin!.Parent == web, "a pinning rule naming the origin matches its instances");
                        web.ApplyDrain(true, null);
                        Check.True(OriginSelector.SelectOrigin(ep, s.Origins, pinned, null, null, rng, DateTime.UtcNow).Rejected, "draining the origin drains every instance");
                    }
                }),

                Case("TelemetryUsesInstanceNames", "Origin gauges report each instance under origin@address with the origin's labels", async () =>
                {
                    SwitchboardSettings s = Settings(out OriginServer web);
                    web.Identifier = "web-" + Guid.NewGuid().ToString("N");
                    web.Labels = new Dictionary<string, string> { { "node_pool", "blue" } };
                    using (OriginAddressExpansionService svc = Service(s, new TestResolver("10.0.0.1", "10.0.0.2")))
                    {
                        await svc.RefreshAsync();
                        lock (web.Instances[0].Lock) web.Instances[0].Healthy = true;
                        try
                        {
                            SwitchboardTelemetry.SetSettings(s);
                            List<Dictionary<string, string>> up = Gauge("switchboard_origin_up");
                            Check.True(up.Any(t => t["origin"] == web.Identifier + "@10.0.0.1" && t["value"] == "1" && t.GetValueOrDefault("node_pool") == "blue"), "instance .1 up with labels");
                            Check.True(up.Any(t => t["origin"] == web.Identifier + "@10.0.0.2" && t["value"] == "0"), "instance .2 down");
                            Check.False(up.Any(t => t["origin"] == web.Identifier), "the expanded origin is replaced by its instances");
                            List<Dictionary<string, string>> instances = Gauge("switchboard_origin_instances");
                            Check.True(instances.Any(t => t["origin"] == web.Identifier && t["value"] == "2"), "instance count");
                        }
                        finally
                        {
                            SwitchboardTelemetry.ClearSettings();
                        }
                    }
                }),

                Case("Validation", "ExpandAddresses cannot be combined with Http3; MaxAddresses is clamped and caps instances", async () =>
                {
                    OriginServer o = new OriginServer { Identifier = "h3", Hostname = "h", Ssl = true };
                    o.Connection.ExpandAddresses = true;
                    o.Connection.Protocol = OriginProtocolEnum.Http3;
                    Check.Contains(String.Join(" ", PolicyValidator.ValidateOrigin(o, true)), "ExpandAddresses", "http3 rejected");
                    o.Connection.MaxAddresses = 0;
                    Check.Equal(1, o.Connection.MaxAddresses, "min");
                    o.Connection.MaxAddresses = 5000;
                    Check.Equal(1024, o.Connection.MaxAddresses, "max");

                    SwitchboardSettings s = Settings(out OriginServer web);
                    web.Connection.MaxAddresses = 2;
                    using (OriginAddressExpansionService svc = Service(s, new TestResolver("10.0.0.3", "10.0.0.1", "10.0.0.2")))
                    {
                        await svc.RefreshAsync();
                        Check.Equal("web@10.0.0.1,web@10.0.0.2", Ids(web), "lowest addresses kept");
                    }
                }),

                Case("ConnectsToInstanceAddress", "An instance's pooled client connects to its address while sending the hostname as Host", async () =>
                {
                    using (AddressServer server = AddressServer.TryStart(IPAddress.Loopback, TestPorts.Next(), "v4")!)
                    using (OriginHttpClientCache cache = new OriginHttpClientCache())
                    {
                        OriginServer parent = new OriginServer { Identifier = "pin", Hostname = TestHost, Port = server.Port };
                        OriginServer instance = OriginAddressExpansionService.CreateInstance(parent, IPAddress.Loopback);
                        HttpClient client = cache.Get(instance, 2000);
                        string body = await client.GetStringAsync(instance.UrlPrefix + "/hello");
                        Check.Equal("v4|" + TestHost + ":" + server.Port, body, "reached the address with the hostname as Host");
                        cache.Remove(instance.Identifier);
                        Check.Equal(0, cache.Count, "removed");
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: UnitSuiteId, displayName: "v7 unit: origins expanded from DNS", cases: cases);
        }

        /// <summary>
        /// Build the integration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor IntegrationSuite()
        {
            int port = TestPorts.Next();
            string? skip = AddressServer.Ipv6SkipReason(port);
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(
                    suiteId: IntegrationSuiteId,
                    caseId: "ProxyToInstances",
                    displayName: "One hostname with two addresses is served by two instances, each checked and reached at its own address",
                    executeAsync: ct => ProxyToInstancesAsync(port, ct),
                    tags: null,
                    skipReason: skip)
            };

            return new TestSuiteDescriptor(suiteId: IntegrationSuiteId, displayName: "v7 integration: origins expanded from DNS", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static async Task ProxyToInstancesAsync(int port, CancellationToken ct)
        {
            using (AddressServer v4 = AddressServer.TryStart(IPAddress.Loopback, port, "v4")!)
            using (AddressServer v6 = AddressServer.TryStart(IPAddress.IPv6Loopback, port, "v6")!)
            {
                ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true, waitForHealthy: false, configure: s =>
                {
                    OriginServer nodes = new OriginServer
                    {
                        Identifier = "nodes",
                        Hostname = TestHost,
                        Port = port,
                        HealthCheckIntervalMs = 1000,
                        HealthyThreshold = 1,
                        UnhealthyThreshold = 1
                    };
                    nodes.Connection.ExpandAddresses = true;
                    nodes.Connection.DnsRefreshSeconds = 0;
                    s.Origins.Add(nodes);
                    s.Endpoints[0].OriginServers = new List<string> { "nodes" };
                });
                try
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    await WaitFor(() => h.Settings.Origins[0].Healthy, "Server 1 healthy").ConfigureAwait(false);
                    TestResolver dns = new TestResolver("127.0.0.1", "::1");
                    h.Daemon!.OriginExpansion.Resolver = dns;
                    await h.Daemon.OriginExpansion.RefreshAsync(ct).ConfigureAwait(false);
                    OriginServer nodes = h.Settings.Origins.Single(o => o.Identifier == "nodes");
                    Check.Equal("nodes@127.0.0.1,nodes@::1", Ids(nodes), "two instances");
                    await WaitFor(() => nodes.Instances.All(i => i.Healthy), "both instances healthy").ConfigureAwait(false);
                    Check.True(v4.Requests > 0 && v6.Requests > 0, "each address health-checked");

                    HashSet<string> servedBy = new HashSet<string>();
                    for (int i = 0; i < 10; i++)
                    {
                        Resp r = await Send(h, "GET", "/api/users", null).ConfigureAwait(false);
                        Check.Equal(200, r.Status, "request " + i + ": " + r.Body);
                        servedBy.Add(r.Header("x-sb-origin-id") + "=" + r.Body);
                    }
                    Check.True(servedBy.Contains("nodes@127.0.0.1=v4|" + TestHost + ":" + port), "v4 instance with Host = hostname: " + String.Join(" ", servedBy));
                    Check.True(servedBy.Contains("nodes@::1=v6|" + TestHost + ":" + port), "v6 instance with Host = hostname");

                    Resp health = await Mgmt(h, "GET", "/origins/" + new OriginServerConfig("nodes").GUID + "/health").ConfigureAwait(false);
                    OriginServerHealthStatus st = JsonSerializer.Deserialize<OriginServerHealthStatus>(health.Body, _Json)!;
                    Check.Equal(2, st.Instances?.Count ?? 0, "health API lists the instances");
                    Check.True(st.IsHealthy && st.Instances!.All(i => i.IsHealthy && i.Parent == "nodes"), "instances healthy under their origin: " + health.Body);
                    Check.Equal(2, st.HealthyInstanceCount, "both instances counted healthy");
                    Check.True(st.LastCheckUtc.HasValue && st.LastCheckUtc == st.Instances!.Max(i => i.LastCheckUtc), "last check is the latest instance check");
                    JsonObject root = JsonNode.Parse(health.Body)!.AsObject();
                    Check.False(root.ContainsKey("ConsecutiveSuccesses") || root.ContainsKey("ConsecutiveFailures"), "parent counters omitted: " + health.Body);
                    Check.True(st.History.Count > 0, "parent history merges the instance checks");

                    Resp byName = await Mgmt(h, "GET", "/origins/nodes/health").ConfigureAwait(false);
                    Check.Equal(200, byName.Status, "expanded origin health by identifier");
                    Check.Contains(byName.Body, "HealthyInstanceCount", "summary by identifier");

                    Resp instanceHealth = await Mgmt(h, "GET", "/origins/" + new OriginServerConfig("nodes@::1").GUID + "/health").ConfigureAwait(false);
                    Check.Equal(200, instanceHealth.Status, "instance by GUID");

                    Resp drain = await Mgmt(h, "POST", "/origins/" + Uri.EscapeDataString("nodes@::1") + "/drain").ConfigureAwait(false);
                    Check.Equal(200, drain.Status, "drain one instance: " + drain.Body);
                    for (int i = 0; i < 6; i++)
                        Check.Equal("nodes@127.0.0.1", (await Send(h, "GET", "/api/users", null).ConfigureAwait(false)).Header("x-sb-origin-id"), "drained instance skipped");
                    await Mgmt(h, "POST", "/origins/" + Uri.EscapeDataString("nodes@::1") + "/undrain").ConfigureAwait(false);

                    // Scale down: ::1 leaves DNS, drains, and is removed once idle.
                    dns.Set("127.0.0.1");
                    await h.Daemon.OriginExpansion.RefreshAsync(ct).ConfigureAwait(false);
                    await WaitFor(() => nodes.Instances.Count == 1, "removed instance gone").ConfigureAwait(false);
                    for (int i = 0; i < 4; i++)
                        Check.Equal("nodes@127.0.0.1", (await Send(h, "GET", "/api/users", null).ConfigureAwait(false)).Header("x-sb-origin-id"), "after scale down");
                }
                finally
                {
                    h.Dispose();
                }
            }
        }

        private static SwitchboardSettings Settings(out OriginServer web)
        {
            SwitchboardSettings s = new SwitchboardSettings();
            web = Expanded("web", OriginTypeEnum.Http);
            web.Hostname = TestHost;
            s.Origins.Add(web);
            return s;
        }

        private static OriginServer Expanded(string id, OriginTypeEnum type)
        {
            OriginServer o = new OriginServer { Identifier = id, Hostname = id + ".test", Port = 8000, Type = type };
            o.Connection.ExpandAddresses = true;
            o.Connection.DnsRefreshSeconds = 0;
            return o;
        }

        private static OriginAddressExpansionService Service(SwitchboardSettings settings, TestResolver resolver)
        {
            return new OriginAddressExpansionService(settings, _Logging) { Resolver = resolver };
        }

        private static string Ids(OriginServer origin)
        {
            return String.Join(",", origin.Instances.Select(i => i.Identifier));
        }

        private static RequestFacts Facts(string clientIp)
        {
            return new RequestFacts { ClientIp = clientIp, PeerIp = clientIp, Headers = new NameValueCollection(StringComparer.OrdinalIgnoreCase) };
        }

        private static List<Dictionary<string, string>> Gauge(string name)
        {
            List<Dictionary<string, string>> rows = new List<Dictionary<string, string>>();
            object gate = new object();
            using (MeterListener listener = new MeterListener())
            {
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == SwitchboardTelemetry.SourceName && instrument.Name == name) l.EnableMeasurementEvents(instrument);
                };
                listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
                {
                    Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.Ordinal) { { "value", measurement.ToString() } };
                    foreach (KeyValuePair<string, object?> tag in tags) row[tag.Key] = tag.Value?.ToString() ?? "";
                    lock (gate) rows.Add(row);
                });
                listener.Start();
                listener.RecordObservableInstruments();
            }
            return rows;
        }

        private static int CountPicks(ApiEndpoint endpoint, List<OriginServer> origins, string identifier, Random rng, DateTime nowUtc, int picks)
        {
            int count = 0;
            for (int n = 0; n < picks; n++)
            {
                OriginSelection selection = OriginSelector.SelectOrigin(endpoint, origins, Facts("10.8." + (n / 250) + "." + (n % 250)), null, null, rng, nowUtc);
                if (selection.Origin != null && selection.Origin.Identifier == identifier) count++;
            }
            return count;
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: UnitSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: ct => body());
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

        private static Task<Resp> Mgmt(ProxyHarness h, string method, string path)
        {
            return Send(h, method, Base + path, null, "Authorization", "Bearer " + AdminToken);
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

        // A resolver whose answers the test sets. Map gives per-hostname answers; Set gives the answer for any name.
        private sealed class TestResolver : IOriginAddressResolver
        {
            private readonly ConcurrentDictionary<string, List<IPAddress>> _ByHost = new ConcurrentDictionary<string, List<IPAddress>>(StringComparer.OrdinalIgnoreCase);
            private readonly ConcurrentDictionary<string, int> _Calls = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            private volatile List<IPAddress> _Default;

            public TestResolver(params string[] addresses)
            {
                _Default = addresses.Select(IPAddress.Parse).ToList();
            }

            public bool Fail { get; set; }

            public void Set(params string[] addresses)
            {
                _Default = addresses.Select(IPAddress.Parse).ToList();
            }

            public void Map(string unused, string hostname, params string[] addresses)
            {
                _ByHost[hostname] = addresses.Select(IPAddress.Parse).ToList();
            }

            public int Calls(string hostname)
            {
                return _Calls.TryGetValue(hostname, out int calls) ? calls : 0;
            }

            public Task<IReadOnlyList<IPAddress>> ResolveAsync(string hostname, CancellationToken token)
            {
                _Calls.AddOrUpdate(hostname, 1, (key, calls) => calls + 1);
                if (Fail) throw new SocketException((int)SocketError.HostNotFound);
                List<IPAddress> answer = _ByHost.TryGetValue(hostname, out List<IPAddress>? mapped) ? mapped : _Default;
                return Task.FromResult<IReadOnlyList<IPAddress>>(answer.ToList());
            }
        }

        // A minimal HTTP/1.1 server on one address: every request gets 200 with body "{name}|{Host header}", then the
        // connection closes.
        private sealed class AddressServer : IDisposable
        {
            private readonly TcpListener _Listener;
            private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
            private int _Requests;

            private AddressServer(TcpListener listener, int port, string name)
            {
                _Listener = listener;
                Port = port;
                Name = name;
                _ = Task.Run(AcceptLoopAsync);
            }

            public int Port { get; }

            public string Name { get; }

            public int Requests => Volatile.Read(ref _Requests);

            public static AddressServer? TryStart(IPAddress address, int port, string name)
            {
                try
                {
                    TcpListener listener = new TcpListener(address, port);
                    if (address.AddressFamily == AddressFamily.InterNetworkV6) listener.Server.DualMode = false;
                    listener.Start();
                    return new AddressServer(listener, port, name);
                }
                catch (SocketException)
                {
                    return null;
                }
            }

            public static string? Ipv6SkipReason(int port)
            {
                if (!Socket.OSSupportsIPv6) return "IPv6 is not available, so a second loopback address (::1) cannot be bound";
                using (AddressServer? probe = TryStart(IPAddress.IPv6Loopback, port + 1, "probe"))
                {
                    return probe == null ? "::1 cannot be bound on this machine" : null;
                }
            }

            public void Dispose()
            {
                try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
                try { _Listener.Stop(); } catch (SocketException) { }
                _Cts.Dispose();
            }

            private async Task AcceptLoopAsync()
            {
                while (!_Cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await _Listener.AcceptTcpClientAsync(_Cts.Token).ConfigureAwait(false); }
                    catch (Exception) { return; }
                    _ = Task.Run(() => HandleAsync(client));
                }
            }

            private async Task HandleAsync(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        NetworkStream stream = client.GetStream();
                        StringBuilder head = new StringBuilder();
                        byte[] buffer = new byte[4096];
                        while (!head.ToString().Contains("\r\n\r\n"))
                        {
                            int read = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                            if (read <= 0) return;
                            head.Append(Encoding.ASCII.GetString(buffer, 0, read));
                        }

                        Interlocked.Increment(ref _Requests);
                        string host = "";
                        foreach (string line in head.ToString().Split("\r\n"))
                            if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) host = line.Substring(5).Trim();
                        byte[] body = Encoding.UTF8.GetBytes(Name + "|" + host);
                        byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(response, 0, response.Length).ConfigureAwait(false);
                        await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
                        await stream.FlushAsync().ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                    }
                    catch (SocketException)
                    {
                    }
                }
            }
        }

        #endregion
    }
}
