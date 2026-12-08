namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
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
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7 TCP proxy integration suite: real sockets on loopback through <see cref="TcpProxyHarness"/>.
    /// </summary>
    public static partial class V7TcpSuites
    {
        #region Private-Members

        private const string IntegrationSuiteId = "V7Int_Tcp";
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

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        #endregion

        #region Public-Members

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
        /// Build the integration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                #region Relay

                Int("EchoSmall", "Bytes are relayed both ways and the origin connection is counted", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, Encoding.ASCII.GetBytes("PING\r\n"), ct);
                        OriginServer o = h.Settings.Origins[0];
                        Check.Equal(1L, o.TcpConnections, "origin TCP connection count");
                        Check.Equal(1, h.Daemon.TcpProxy.CountForEndpoint(TcpProxyHarness.EndpointId), "endpoint count");
                    }
                    await WaitFor(() => h.Settings.Origins[0].TcpConnections == 0 && h.Daemon.TcpProxy.OpenConnections == 0, "connection released");
                }, 1),

                Int("OneGiBBothWays", "1 GiB in each direction arrives byte-exact", async (h, ct) =>
                {
                    const long total = 1L << 30;
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        Task send = Task.Run(async () =>
                        {
                            byte[] buffer = new byte[256 * 1024];
                            long sent = 0;
                            while (sent < total)
                            {
                                int n = (int)Math.Min(buffer.Length, total - sent);
                                Pattern(buffer, sent, n);
                                int offset = 0;
                                while (offset < n) offset += await c.SendAsync(new ArraySegment<byte>(buffer, offset, n - offset), SocketFlags.None, ct);
                                sent += n;
                            }
                            c.Shutdown(SocketShutdown.Send);
                        }, ct);

                        byte[] rx = new byte[256 * 1024];
                        long received = 0;
                        while (true)
                        {
                            int n = await c.ReceiveAsync(rx, SocketFlags.None, ct);
                            if (n == 0) break;
                            for (int i = 0; i < n; i++)
                            {
                                if (rx[i] != PatternByte(received + i)) throw new InvalidOperationException("byte " + (received + i) + " differs");
                            }
                            received += n;
                        }
                        await send;
                        Check.Equal(total, received, "echoed bytes");
                    }
                }, 1),

                Int("HalfCloseFromClient", "After the client ends its stream, the origin's reply still arrives", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        byte[] payload = Encoding.ASCII.GetBytes(new string('x', 200000));
                        await SendAllAsync(c, payload, ct);
                        c.Shutdown(SocketShutdown.Send);
                        byte[] back = await ReadToEndAsync(c, ct);
                        Check.Equal(payload.Length, back.Length, "full echo after client FIN");
                    }
                }, 1),

                Int("HalfCloseFromOrigin", "After the origin ends its stream, the client can still send to it", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        byte[] greeting = new byte[5];
                        Check.Equal(5, await TcpTestOrigin.ReadAtMostAsync(c, greeting, 5, ct), "greeting");
                        byte[] more = new byte[1];
                        Check.Equal(0, await c.ReceiveAsync(more, SocketFlags.None, ct), "end of the origin's stream");
                        await SendAllAsync(c, new byte[123456], ct);
                        c.Shutdown(SocketShutdown.Send);
                        await WaitFor(() => Volatile.Read(ref _HalfCloseReceived) == 123456, "origin received everything after its FIN");
                    }
                }, 1, configureOrigin: o => o.Handler = GreetThenCountAsync),

                Int("FailoverWhenRefused", "A refused connect fails over to the next origin", async (h, ct) =>
                {
                    for (int i = 0; i < 4; i++)
                    {
                        using (Socket c = await h.ConnectAsync(ct))
                        {
                            await RoundTripAsync(c, new byte[] { 1, 2, 3 }, ct);
                        }
                    }
                }, 1, configure: s =>
                {
                    // "dead" refuses connections but follows tcp-o1's health, so it stays selectable.
                    s.Origins[0].MaxFailures = 0;
                    s.Origins.Add(new OriginServer { Identifier = "dead", Hostname = "127.0.0.1", Port = TestPorts.Next(), Type = OriginTypeEnum.Tcp, HealthFrom = TcpProxyHarness.OriginId(0) });
                    s.TcpEndpoints[0].OriginServers = new List<string> { "dead", TcpProxyHarness.OriginId(0) };
                    s.TcpEndpoints[0].ConnectTimeoutMs = 2000;
                }),

                Int("RoundRobinSpread", "RoundRobin takes turns across origins for new connections (found by the benchmark suite)", async (h, ct) =>
                {
                    List<Socket> held = new List<Socket>();
                    try
                    {
                        for (int i = 0; i < 10; i++)
                        {
                            Socket c = await h.ConnectAsync(ct);
                            held.Add(c);
                            await RoundTripAsync(c, new byte[] { 5 }, ct);
                        }
                        Check.Equal(5L, h.Settings.Origins[0].TcpConnections, "origin 1");
                        Check.Equal(5L, h.Settings.Origins[1].TcpConnections, "origin 2");
                    }
                    finally
                    {
                        foreach (Socket c in held) c.Dispose();
                    }
                }, 2, configure: s => s.TcpEndpoints[0].LoadBalancing = LoadBalancingMode.RoundRobin),

                Int("LeastConnectionsSpread", "LeastConnections spreads held connections evenly", async (h, ct) =>
                {
                    List<Socket> held = new List<Socket>();
                    try
                    {
                        for (int i = 0; i < 20; i++)
                        {
                            Socket c = await h.ConnectAsync(ct);
                            held.Add(c);
                            await RoundTripAsync(c, new byte[] { 7 }, ct);
                        }
                        Check.Equal(10L, h.Settings.Origins[0].TcpConnections, "origin 1");
                        Check.Equal(10L, h.Settings.Origins[1].TcpConnections, "origin 2");
                    }
                    finally
                    {
                        foreach (Socket c in held) c.Dispose();
                    }
                }, 2, configure: s => s.TcpEndpoints[0].LoadBalancing = LoadBalancingMode.LeastConnections),

                Int("IdleTimeout", "A connection with no bytes for IdleTimeoutMs is closed; traffic keeps it open", async (h, ct) =>
                {
                    using (Socket active = await h.ConnectAsync(ct))
                    using (Socket idle = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(idle, new byte[] { 1 }, ct);
                        for (int i = 0; i < 8; i++)
                        {
                            await RoundTripAsync(active, new byte[] { 2 }, ct);
                            await Task.Delay(250, ct);
                        }
                        Check.True(await IsClosedAsync(idle, TimeSpan.FromSeconds(10)), "idle connection closed");
                        await RoundTripAsync(active, new byte[] { 3 }, ct);
                    }
                }, 1, configure: s => s.TcpEndpoints[0].IdleTimeoutMs = 1000),

                Int("LifetimeLimit", "A connection is closed at MaxConnectionLifetimeMs even while busy", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        DateTime start = DateTime.UtcNow;
                        bool closed = false;
                        while (DateTime.UtcNow - start < TimeSpan.FromSeconds(15))
                        {
                            try { await RoundTripAsync(c, new byte[] { 9 }, ct); }
                            catch (Exception) { closed = true; break; }
                            await Task.Delay(100, ct);
                        }
                        Check.True(closed, "closed by the lifetime limit");
                        Check.True(DateTime.UtcNow - start >= TimeSpan.FromMilliseconds(900), "not before the limit");
                    }
                }, 1, configure: s => s.TcpEndpoints[0].MaxConnectionLifetimeMs = 1500),

                Int("ThousandConcurrent", "1,000 concurrent connections are relayed", async (h, ct) =>
                {
                    List<Socket> sockets = new List<Socket>();
                    try
                    {
                        for (int batch = 0; batch < 10; batch++)
                        {
                            Task<Socket>[] connects = Enumerable.Range(0, 100).Select(_ => h.ConnectAsync(ct)).ToArray();
                            sockets.AddRange(await Task.WhenAll(connects));
                        }
                        await Task.WhenAll(sockets.Select((s, i) => RoundTripAsync(s, Encoding.ASCII.GetBytes("conn-" + i + new string('.', 1000)), ct)));
                        Check.Equal(1000, h.Daemon.TcpProxy.OpenConnections, "all open at once");
                        Check.Equal(1000L, h.Settings.Origins.Sum(o => o.TcpConnections), "origin counts");
                    }
                    finally
                    {
                        foreach (Socket s in sockets) s.Dispose();
                    }
                    await WaitFor(() => h.Daemon.TcpProxy.OpenConnections == 0, "all released");
                }, 2, configure: s => s.Listeners.Tcp[0].Backlog = 4096),

                Int("MaxConnections", "Connections over the listener's MaxConnections are closed at once and counted", async (h, ct) =>
                {
                    using (Socket a = await h.ConnectAsync(ct))
                    using (Socket b = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(a, new byte[] { 1 }, ct);
                        await RoundTripAsync(b, new byte[] { 1 }, ct);
                        using (Socket c = await h.ConnectAsync(ct))
                        {
                            Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(5)), "third closed");
                        }
                        Check.Equal(1L, h.Daemon.TcpListeners[0].RejectedConnections, "rejected count");
                    }
                    await WaitFor(() => h.Daemon.TcpListeners[0].OpenConnections == 0, "slots released");
                    using (Socket d = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(d, new byte[] { 2 }, ct);
                    }
                }, 1, configure: s => s.Listeners.Tcp[0].MaxConnections = 2),

                Int("IpFilterDeny", "An IP filter that rejects the client closes the connection before any origin is chosen", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(5)), "closed");
                    }
                    Check.Equal(0L, h.Settings.Origins[0].TcpConnections, "no origin connection");
                }, 1, configure: s => s.TcpEndpoints[0].IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "127.0.0.0/8" } }),

                Int("IpFilterAllow", "An IP filter that lists the client lets it through", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 4 }, ct);
                    }
                }, 1, configure: s => s.TcpEndpoints[0].IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Allow, Cidrs = new List<string> { "127.0.0.1/32" } }),

                Int("ConnectionsCountedOnce", "switchboard_tcp_connections_total counts each accepted connection once (the sum over outcomes is the connections accepted); closes are counted only by the duration histogram", async (h, ct) =>
                {
                    Dictionary<string, long> outcomes = new Dictionary<string, long>(StringComparer.Ordinal);
                    Dictionary<string, long> closes = new Dictionary<string, long>(StringComparer.Ordinal);
                    object gate = new object();
                    using (MeterListener listener = new MeterListener())
                    {
                        listener.InstrumentPublished = (instrument, l) =>
                        {
                            if (instrument.Meter.Name == SwitchboardTelemetry.SourceName
                                && (instrument.Name == "switchboard_tcp_connections_total" || instrument.Name == "switchboard_tcp_connection_duration_seconds"))
                                l.EnableMeasurementEvents(instrument);
                        };
                        listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => CountByTag(gate, outcomes, tags, "outcome", value));
                        listener.SetMeasurementEventCallback<double>((instrument, value, tags, state) => CountByTag(gate, closes, tags, "reason", 1));
                        listener.Start();

                        // Relayed, closed cleanly by the client.
                        using (Socket c = await h.ConnectAsync(ct))
                        {
                            await RoundTripAsync(c, new byte[] { 1 }, ct);
                            c.Shutdown(SocketShutdown.Send);
                            await ReadToEndAsync(c, ct);
                        }
                        await WaitFor(() => h.Daemon.TcpListeners[0].OpenConnections == 0, "first closed");

                        // Relayed, reset by the client.
                        using (Socket c = await h.ConnectAsync(ct))
                        {
                            await RoundTripAsync(c, new byte[] { 2 }, ct);
                            c.LingerState = new LingerOption(true, 0);
                            c.Close();
                        }
                        await WaitFor(() => h.Daemon.TcpListeners[0].OpenConnections == 0, "second closed");

                        // Relayed and held, so the next one is over MaxConnections.
                        using (Socket held = await h.ConnectAsync(ct))
                        {
                            await RoundTripAsync(held, new byte[] { 3 }, ct);
                            using (Socket over = await h.ConnectAsync(ct))
                            {
                                Check.True(await IsClosedAsync(over, TimeSpan.FromSeconds(5)), "over the limit closed");
                            }
                            held.Shutdown(SocketShutdown.Send);
                            await ReadToEndAsync(held, ct);
                        }
                        await WaitFor(() => h.Daemon.TcpListeners[0].OpenConnections == 0, "third closed");

                        // The origin is gone: no origin.
                        h.Origins[0].Dispose();
                        using (Socket c = await h.ConnectAsync(ct))
                        {
                            Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "no origin closed");
                        }

                        await WaitFor(() => { lock (gate) return outcomes.Values.Sum() >= 5 && closes.Values.Sum() >= 3; }, "measurements");
                        await Task.Delay(200);
                    }

                    lock (gate)
                    {
                        Check.Equal(5L, outcomes.Values.Sum(), "sum over outcomes equals the five connections accepted");
                        Check.Equal(3L, outcomes.GetValueOrDefault("relayed"), "relayed");
                        Check.Equal(1L, outcomes.GetValueOrDefault("rejected_limit"), "rejected_limit");
                        Check.Equal(1L, outcomes.GetValueOrDefault("no_origin"), "no_origin");
                        Check.Equal(3L, closes.Values.Sum(), "one close per relayed connection on the duration histogram");
                        Check.Equal(1L, closes.GetValueOrDefault("client_rst"), "client reset close");
                        foreach (string closeOnly in new[] { "clean", "reset_or_timeout", "drained" })
                            Check.False(outcomes.ContainsKey(closeOnly), "no close outcome " + closeOnly);
                    }
                }, 1, configure: s => s.Listeners.Tcp[0].MaxConnections = 1),

                Int("RespLikeLongIdleSubscriber", "A subscriber that waits quietly for a long time still gets the pushed message", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(c, Encoding.ASCII.GetBytes("*2\r\n$9\r\nSUBSCRIBE\r\n$4\r\nnews\r\n"), ct);
                        byte[] ack = new byte[Encoding.ASCII.GetByteCount(SubscribeAck)];
                        await TcpTestOrigin.ReadAtMostAsync(c, ack, ack.Length, ct);
                        Check.Equal(SubscribeAck, Encoding.ASCII.GetString(ack), "subscribe acknowledged");
                        byte[] message = new byte[Encoding.ASCII.GetByteCount(PushedMessage)];
                        Check.Equal(message.Length, await TcpTestOrigin.ReadAtMostAsync(c, message, message.Length, ct), "pushed after the quiet period");
                        Check.Equal(PushedMessage, Encoding.ASCII.GetString(message), "message");
                    }
                }, 1, configureOrigin: o => o.Handler = SubscriberOriginAsync),

                #endregion

                #region PROXY-protocol

                Int("ProxyV2Ipv4", "PROXY v2 sends the client and listener addresses and the listener TLV before the first byte (IPv4)", async (h, ct) =>
                {
                    await ProxyHeaderCaseAsync(h, AddressFamily.InterNetwork, ct);
                }, 1, configure: s => s.TcpEndpoints[0].ProxyProtocol = TcpProxyProtocolEnum.V2, captureHeaders: true),

                Int("ProxyV2Ipv6", "PROXY v2 sends the client and listener addresses and the listener TLV before the first byte (IPv6)", async (h, ct) =>
                {
                    await ProxyHeaderCaseAsync(h, AddressFamily.InterNetworkV6, ct);
                }, 1, configure: s =>
                {
                    s.TcpEndpoints[0].ProxyProtocol = TcpProxyProtocolEnum.V2;
                    s.Listeners.Tcp[0].IpAddress = "::1";
                }, captureHeaders: true),

                Int("ProxyV2AndHistoryCounters", "A PROXY v2 header counts ProxyV2HeaderBytes by listener, TCP endpoint, and origin; a sampled-out session counts HistorySampledOut", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, Encoding.ASCII.GetBytes("after the header"), ct);
                    }
                    byte[] header = h.Origins[0].CapturedHeaders.Last();

                    // The session is submitted when the proxy sees the close; wait for its counter.
                    Switchboard.Core.Analytics.AnalyticsRollupSet set = h.Daemon.AnalyticsFlush.SnapshotUnflushed();
                    for (int i = 0; i < 100 && TcpCounter(set, Switchboard.Core.Analytics.AnalyticsCounterNames.HistorySampledOut) == 0; i++)
                    {
                        await Task.Delay(50, ct);
                        set = h.Daemon.AnalyticsFlush.SnapshotUnflushed();
                    }
                    Check.Equal((long)header.Length, TcpCounter(set, Switchboard.Core.Analytics.AnalyticsCounterNames.ProxyV2HeaderBytes), "header bytes");
                    Check.True(set.Counters.Keys.Where(k => k.Name == Switchboard.Core.Analytics.AnalyticsCounterNames.ProxyV2HeaderBytes).All(k => k.Origin == TcpProxyHarness.OriginId(0)), "origin dimension");
                    Check.Equal(1L, TcpCounter(set, Switchboard.Core.Analytics.AnalyticsCounterNames.HistorySampledOut), "sampled out");
                    Check.Equal(0L, TcpCounter(set, Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryWritten), "nothing written");

                }, 1, configure: s =>
                {
                    s.TcpEndpoints[0].ProxyProtocol = TcpProxyProtocolEnum.V2;
                    s.TcpEndpoints[0].History = new HistoryPolicy { Enabled = true, SampleRate = 0.0, AlwaysRecordErrors = false };
                }, captureHeaders: true),

                Int("ProxyNoneSendsNothing", "With ProxyProtocol None the origin's first bytes are the client's", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, Encoding.ASCII.GetBytes("0123456789abcdefXYZ"), ct);
                    }
                    byte[] first = h.Origins[0].CapturedHeaders.Last();
                    Check.Equal("0123456789abcdef", Encoding.ASCII.GetString(first), "client bytes first");
                }, 1, captureHeaders: true),

                #endregion

                #region Lifecycle-and-Drain

                Int("BindFailureNamesListener", "A TCP listener that cannot bind stops startup with a ListenerConfigurationException naming it", async (h, ct) =>
                {
                    using (Socket blocker = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                    {
                        int port = TestPorts.Next();
                        blocker.Bind(new IPEndPoint(IPAddress.Loopback, port));
                        blocker.Listen(1);
                        using (TcpProxyHarness bad = new TcpProxyHarness(0, configure: s => s.Listeners.Tcp[0].Port = port))
                        {
                            ListenerConfigurationException? caught = null;
                            try { bad.Start(); } catch (ListenerConfigurationException e) { caught = e; }
                            Check.True(caught != null, "throws");
                            Check.Equal(TcpProxyHarness.ListenerId, caught!.ListenerId, "names the listener");
                        }
                    }
                    await Task.CompletedTask;
                }, 0, start: false),

                Int("DaemonStopDrains", "Stopping the daemon closes open connections within the shutdown timeout", async (h, ct) =>
                {
                    Socket c = await h.ConnectAsync(ct);
                    await RoundTripAsync(c, new byte[] { 1 }, ct);
                    DateTime start = DateTime.UtcNow;
                    h.Daemon.Dispose();
                    Check.True(DateTime.UtcNow - start < TimeSpan.FromSeconds(8), "stop is bounded");
                    Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(5)), "connection closed");
                    c.Dispose();
                }, 1),

                Int("ListenerApiReportsTcpHost", "The listener API reports the TCP listener as bound, with its endpoint and open connections", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        Resp listeners = await Api(h, "GET", "/listeners", null);
                        Check.Equal(200, listeners.Status, "listeners: " + listeners.Body);
                        JsonElement tcp = FindById(JsonDocument.Parse(listeners.Body).RootElement, TcpProxyHarness.ListenerId)
                            ?? throw new InvalidOperationException("tcp1 not listed: " + listeners.Body);
                        Check.True(tcp.GetProperty("Bound").GetBoolean(), "bound");
                        Check.Equal(1, tcp.GetProperty("EndpointCount").GetInt32(), "endpoint count");
                        Check.Equal(1L, tcp.GetProperty("InFlight").GetInt64(), "open connections");
                    }
                    Check.True(h.Daemon.Drainables.FindListenerHost(TcpProxyHarness.ListenerId) != null, "registered as a drainable");
                }, 1, enableManagement: true),

                Int("OriginDrainSkipsAndCloses", "A draining origin takes no new connections and its open ones close after DrainTimeoutMs", async (h, ct) =>
                {
                    OriginServer o1 = h.Settings.Origins[0];
                    OriginServer o2 = h.Settings.Origins[1];
                    using (Socket first = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(first, new byte[] { 1 }, ct);
                        OriginServer used = o1.TcpConnections == 1 ? o1 : o2;
                        OriginServer other = ReferenceEquals(used, o1) ? o2 : o1;
                        Resp drain = await Api(h, "POST", "/origins/" + used.Identifier + "/drain", null);
                        Check.Equal(200, drain.Status, "drain: " + drain.Body);
                        for (int i = 0; i < 3; i++)
                        {
                            using (Socket c = await h.ConnectAsync(ct))
                            {
                                await RoundTripAsync(c, new byte[] { 2 }, ct);
                                Check.Equal(1L, other.TcpConnections, "new connection on the other origin");
                            }
                            await WaitFor(() => other.TcpConnections == 0, "released");
                        }
                        Check.True(await IsClosedAsync(first, TimeSpan.FromSeconds(10)), "open connection closed after the drain timeout");
                    }
                }, 2, enableManagement: true),

                Int("DrainClosesWithFin", "A connection closed by an origin drain ends with a FIN: the client reads end of stream, not a reset", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        Resp drain = await Api(h, "POST", "/origins/" + TcpProxyHarness.OriginId(0) + "/drain", null);
                        Check.Equal(200, drain.Status, "drain: " + drain.Body);
                        Check.Equal("eof", await ReadCloseAsync(c, TimeSpan.FromSeconds(10)), "close seen by the client");
                    }
                    await WaitFor(() => h.Daemon.TcpProxy.OpenConnections == 0, "connection released");
                }, 1, enableManagement: true),

                Int("ListenerStopClosesWithFin", "A connection closed because its listener stopped ends with a FIN", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        h.Daemon.Drainables.FindListenerHost(TcpProxyHarness.ListenerId)!.StopAccepting();
                        Check.Equal("eof", await ReadCloseAsync(c, TimeSpan.FromSeconds(10)), "close seen by the client");
                    }
                    await WaitFor(() => h.Daemon.TcpProxy.OpenConnections == 0, "connection released");
                }, 1),

                Int("DrainWaitForPeerIsBounded", "After a drain's FIN, a client that keeps its end open is released within the graceful close bound", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        h.Daemon.Drainables.FindListenerHost(TcpProxyHarness.ListenerId)!.StopAccepting();
                        Check.Equal("eof", await ReadCloseAsync(c, TimeSpan.FromSeconds(10)), "close seen by the client");
                        DateTime eof = DateTime.UtcNow;

                        // The client neither reads nor closes; the proxy gives up after GracefulCloseTimeoutMs.
                        await WaitFor(() => h.Daemon.TcpProxy.OpenConnections == 0, "connection released while the client keeps its end open");
                        Check.True(DateTime.UtcNow - eof < TimeSpan.FromMilliseconds(TcpProxyService.GracefulCloseTimeoutMs + 5000), "released within the bound");
                    }
                }, 1),

                #endregion

                #region Management-API

                Int("ApiCrudAndReload", "The API creates, reads, updates, and deletes TCP endpoints, and the reload applies them", async (h, ct) =>
                {
                    string body = Body("api-ep", TcpProxyHarness.ListenerId, TcpProxyHarness.OriginId(0));
                    Resp created = await Api(h, "POST", "/tcp-endpoints", body);
                    Check.Equal(201, created.Status, "created: " + created.Body);
                    Resp dup = await Api(h, "POST", "/tcp-endpoints", body);
                    Check.Equal(409, dup.Status, "duplicate");
                    Check.Contains(dup.Body, TcpEndpointValidator.CodeExists, "duplicate code");

                    await WaitFor(() => h.Daemon.TcpProxy.FindEndpoint(TcpProxyHarness.ListenerId) != null, "reload applies the new endpoint");
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 5 }, ct);
                        Check.Equal(1L, h.Settings.Origins[0].TcpConnections, "first origin");
                    }

                    Guid guid = TcpEndpointConfig.FromEndpoint(new TcpEndpoint { Identifier = "api-ep" }).GUID;
                    Resp byGuid = await Api(h, "GET", "/tcp-endpoints/" + guid, null);
                    Check.Equal(200, byGuid.Status, "get by guid");
                    Resp byId = await Api(h, "GET", "/tcp-endpoints/api-ep", null);
                    Check.Equal("tcp1", JsonSerializer.Deserialize<TcpEndpointConfig>(byId.Body, _Json)!.Listener, "get by identifier");

                    Resp updated = await Api(h, "PUT", "/tcp-endpoints/api-ep", Body("ignored", TcpProxyHarness.ListenerId, TcpProxyHarness.OriginId(1)));
                    Check.Equal(200, updated.Status, "updated: " + updated.Body);
                    Check.Equal("api-ep", JsonSerializer.Deserialize<TcpEndpointConfig>(updated.Body, _Json)!.Identifier, "identifier kept");
                    await WaitFor(() => h.Daemon.TcpProxy.FindEndpoint(TcpProxyHarness.ListenerId)?.OriginServers.Contains(TcpProxyHarness.OriginId(1)) == true, "reload applies the change");
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 6 }, ct);
                        Check.Equal(1L, h.Settings.Origins[1].TcpConnections, "second origin after the update");
                    }

                    // The harness origins come from the settings file, so deleting one is refused before the in-use
                    // check (L3.7); OriginInUseByTcpEndpoint on a database origin is covered by V7Int_EnumerationCaps.
                    Resp inUse = await Api(h, "DELETE", "/origins/" + DeterministicGuid.FromString(TcpProxyHarness.OriginId(1)), null);
                    Check.Equal(409, inUse.Status, "settings-file origin");
                    Check.Contains(inUse.Body, "SettingsFileOrigin", "settings-file origin code");

                    Resp deleted = await Api(h, "DELETE", "/tcp-endpoints/api-ep", null);
                    Check.Equal(204, deleted.Status, "deleted");
                    Check.Equal(404, (await Api(h, "GET", "/tcp-endpoints/api-ep", null)).Status, "gone");
                }, 2, enableManagement: true, configure: s => s.TcpEndpoints.Clear()),

                Int("ApiValidationCodes", "The API rejects invalid TCP endpoints with their codes", async (h, ct) =>
                {
                    Resp missing = await Api(h, "POST", "/tcp-endpoints", Body("a", "nope", TcpProxyHarness.OriginId(0)));
                    Check.Equal(400, missing.Status, "missing listener");
                    Check.Contains(missing.Body, TcpEndpointValidator.CodeListenerNotFound, "code");
                    Resp http = await Api(h, "POST", "/tcp-endpoints", Body("a", "web", TcpProxyHarness.OriginId(0)));
                    Check.Contains(http.Body, TcpEndpointValidator.CodeListenerNotTcp, "http listener");
                    Resp notTcp = await Api(h, "POST", "/tcp-endpoints", Body("a", TcpProxyHarness.ListenerId, "web-origin"));
                    Check.Contains(notTcp.Body, OriginValidator.TcpEndpointRequiresTcpOriginCode, "http origin");
                    Resp mode = await Api(h, "POST", "/tcp-endpoints", Body("a", TcpProxyHarness.ListenerId, TcpProxyHarness.OriginId(0)).Replace("\"RoundRobin\"", "\"Weighted\""));
                    Check.Contains(mode.Body, TcpEndpointValidator.CodeLoadBalancingUnsupported, "mode");
                    Check.Equal(201, (await Api(h, "POST", "/tcp-endpoints", Body("first", TcpProxyHarness.ListenerId, TcpProxyHarness.OriginId(0)))).Status, "valid endpoint");
                    Resp taken = await Api(h, "POST", "/tcp-endpoints", Body("second", TcpProxyHarness.ListenerId, TcpProxyHarness.OriginId(0)));
                    Check.Equal(409, taken.Status, "listener in use");
                    Check.Contains(taken.Body, TcpEndpointValidator.CodeListenerInUse, "in use code");

                    Resp validate = await Api(h, "POST", "/config/validate", "{\"TcpEndpoints\":[" + Body("v", "elsewhere", "missing-origin") + "]}");
                    Check.Contains(validate.Body, TcpEndpointValidator.CodeOriginNotFound, "validate reports a missing origin");
                    Check.Contains(validate.Body, TcpEndpointValidator.CodeListenerNotFound, "validate reports the listener");
                }, 1, enableManagement: true, configure: s =>
                {
                    s.TcpEndpoints.Clear();
                    s.Listeners.Http.Add(new HttpListenerSettings("web", "127.0.0.1", TestPorts.Next()));
                    s.Origins.Add(new OriginServer { Identifier = "web-origin", Hostname = "127.0.0.1", Port = TestPorts.Next() });
                }),

                Int("ApiEnumerationParity", "GET and POST enumerate agree; paging by skip and token; status route", async (h, ct) =>
                {
                    // Three more endpoints on listeners tcp2 to tcp4, next to the settings-file endpoint on tcp1.
                    for (int i = 2; i <= 4; i++)
                    {
                        Resp r = await Api(h, "POST", "/tcp-endpoints", Body("p" + i, "tcp" + i, TcpProxyHarness.OriginId(0)));
                        Check.Equal(201, r.Status, "created: " + r.Body);
                    }
                    Resp get = await Api(h, "GET", "/tcp-endpoints?maxResults=2&ordering=NameAscending", null);
                    Resp post = await Api(h, "POST", "/tcp-endpoints/enumerate", "{\"MaxResults\":2,\"Ordering\":\"NameAscending\"}");
                    EnumerationResult<TcpEndpointConfig> g = JsonSerializer.Deserialize<EnumerationResult<TcpEndpointConfig>>(get.Body, _Json)!;
                    EnumerationResult<TcpEndpointConfig> p = JsonSerializer.Deserialize<EnumerationResult<TcpEndpointConfig>>(post.Body, _Json)!;
                    Check.Equal(String.Join(",", g.Objects.Select(o => o.Identifier)), String.Join(",", p.Objects.Select(o => o.Identifier)), "parity");
                    Check.Equal(4L, g.TotalRecords, "settings-file endpoint plus three");
                    Check.Equal(2, g.Objects.Count, "page size");

                    Resp page2 = await Api(h, "GET", "/tcp-endpoints?maxResults=1&continuationToken=" + Uri.EscapeDataString(JsonSerializer.Deserialize<EnumerationResult<TcpEndpointConfig>>((await Api(h, "GET", "/tcp-endpoints?maxResults=1", null)).Body, _Json)!.ContinuationToken!), null);
                    Check.Equal(200, page2.Status, "token page");
                    Resp skip = await Api(h, "GET", "/tcp-endpoints?maxResults=1&skip=1", null);
                    Check.Equal(JsonSerializer.Deserialize<EnumerationResult<TcpEndpointConfig>>(page2.Body, _Json)!.Objects.Single().Identifier,
                        JsonSerializer.Deserialize<EnumerationResult<TcpEndpointConfig>>(skip.Body, _Json)!.Objects.Single().Identifier, "skip and token agree");

                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(c, new byte[] { 1 }, ct);
                        Resp status = await Api(h, "GET", "/tcp-endpoints/status?search=" + TcpProxyHarness.EndpointId, null);
                        EnumerationResult<TcpEndpointStatus> s = JsonSerializer.Deserialize<EnumerationResult<TcpEndpointStatus>>(status.Body, _Json)!;
                        TcpEndpointStatus mine = s.Objects.Single(o => o.Identifier == TcpProxyHarness.EndpointId);
                        Check.Equal(1, mine.ActiveConnections, "active connections");
                        Check.True(mine.ListenerActive, "listener active");
                        Resp health = await Api(h, "GET", "/origins/health", null);
                        EnumerationResult<OriginServerHealthStatus> hs = JsonSerializer.Deserialize<EnumerationResult<OriginServerHealthStatus>>(health.Body, _Json)!;
                        Check.Equal(1L, hs.Objects.Single(o => o.Identifier == TcpProxyHarness.OriginId(0)).TcpConnections, "origin health count");
                    }

                    Resp noAuth = await Send("GET", h.ManagementUrl("/tcp-endpoints"), null, null);
                    Check.Equal(401, noAuth.Status, "authentication required");
                }, 1, enableManagement: true, configure: s =>
                {
                    for (int i = 2; i <= 4; i++) s.Listeners.Tcp.Add(new TcpListenerSettings { Id = "tcp" + i, IpAddress = "127.0.0.1", Port = TestPorts.Next() });
                }),

                Int("ApiDeleteDrains", "Deleting a TCP endpoint stops new connections and drains open ones", async (h, ct) =>
                {
                    Resp created = await Api(h, "POST", "/tcp-endpoints", Body("drain-ep", TcpProxyHarness.ListenerId, TcpProxyHarness.OriginId(0)).Replace("\"DrainTimeoutMs\":1000", "\"DrainTimeoutMs\":1500"));
                    Check.Equal(201, created.Status, "created: " + created.Body);
                    await WaitFor(() => h.Daemon.TcpProxy.FindEndpoint(TcpProxyHarness.ListenerId) != null, "reload applies the endpoint");
                    using (Socket open = await h.ConnectAsync(ct))
                    {
                        await RoundTripAsync(open, new byte[] { 1 }, ct);
                        Check.Equal(204, (await Api(h, "DELETE", "/tcp-endpoints/drain-ep", null)).Status, "deleted");
                        await WaitFor(() => h.Daemon.TcpProxy.FindEndpoint(TcpProxyHarness.ListenerId) == null, "reload removes the endpoint");
                        using (Socket late = await h.ConnectAsync(ct))
                        {
                            Check.True(await IsClosedAsync(late, TimeSpan.FromSeconds(5)), "new connection refused");
                        }
                        Check.True(await IsClosedAsync(open, TimeSpan.FromSeconds(10)), "open connection drained");
                    }
                    await WaitFor(() => h.Daemon.TcpProxy.OpenConnections == 0, "nothing open");
                }, 1, enableManagement: true, configure: s => s.TcpEndpoints.Clear()),

                #endregion
            };

            return new TestSuiteDescriptor(suiteId: IntegrationSuiteId, displayName: "v7 integration: TCP proxy", cases: cases);
        }

        #endregion

        #region Private-Methods

        private const string SubscribeAck = "*3\r\n$9\r\nsubscribe\r\n$4\r\nnews\r\n:1\r\n";
        private const string PushedMessage = "*3\r\n$7\r\nmessage\r\n$4\r\nnews\r\n$5\r\nhello\r\n";
        private static int _HalfCloseReceived = 0;

        private static async Task SubscriberOriginAsync(Socket s, CancellationToken token)
        {
            byte[] buffer = new byte[256];
            await s.ReceiveAsync(buffer, SocketFlags.None, token);
            await SendAllAsync(s, Encoding.ASCII.GetBytes(SubscribeAck), token);
            await Task.Delay(TimeSpan.FromSeconds(4), token);
            await SendAllAsync(s, Encoding.ASCII.GetBytes(PushedMessage), token);
            await s.ReceiveAsync(buffer, SocketFlags.None, token);
        }

        private static async Task GreetThenCountAsync(Socket s, CancellationToken token)
        {
            await SendAllAsync(s, Encoding.ASCII.GetBytes("HELLO"), token);
            s.Shutdown(SocketShutdown.Send);
            byte[] buffer = new byte[65536];
            int total = 0;
            while (true)
            {
                int n = await s.ReceiveAsync(buffer, SocketFlags.None, token);
                if (n == 0) break;
                total += n;
            }
            if (total > 0) Volatile.Write(ref _HalfCloseReceived, total);
        }

        private static long TcpCounter(Switchboard.Core.Analytics.AnalyticsRollupSet set, string name)
        {
            return set.Counters
                .Where(kvp => kvp.Key.Name == name && kvp.Key.Listener == TcpProxyHarness.ListenerId && kvp.Key.TcpEndpoint == TcpProxyHarness.EndpointId && kvp.Key.Endpoint == null)
                .Sum(kvp => kvp.Value);
        }

        private static async Task ProxyHeaderCaseAsync(TcpProxyHarness h, AddressFamily family, CancellationToken ct)
        {
            IPAddress loopback = family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
            using (Socket c = new Socket(family, SocketType.Stream, ProtocolType.Tcp))
            {
                await c.ConnectAsync(new IPEndPoint(loopback, h.TcpPort), ct);
                await RoundTripAsync(c, Encoding.ASCII.GetBytes("after the header"), ct);
                IPEndPoint client = (IPEndPoint)c.LocalEndPoint!;

                byte[] header = h.Origins[0].CapturedHeaders.Last();
                byte[] addr = loopback.GetAddressBytes();
                List<byte> expected = new List<byte> { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A, 0x21 };
                expected.Add(family == AddressFamily.InterNetworkV6 ? (byte)0x21 : (byte)0x11);
                int length = addr.Length * 2 + 4 + 3 + TcpProxyHarness.ListenerId.Length;
                expected.Add((byte)(length >> 8));
                expected.Add((byte)(length & 0xFF));
                expected.AddRange(addr);
                expected.AddRange(addr);
                expected.Add((byte)(client.Port >> 8));
                expected.Add((byte)(client.Port & 0xFF));
                expected.Add((byte)(h.TcpPort >> 8));
                expected.Add((byte)(h.TcpPort & 0xFF));
                expected.Add(0xE0);
                expected.Add(0x00);
                expected.Add((byte)TcpProxyHarness.ListenerId.Length);
                expected.AddRange(Encoding.ASCII.GetBytes(TcpProxyHarness.ListenerId));
                Check.Equal(BitConverter.ToString(expected.ToArray()), BitConverter.ToString(header), "header byte-exact");
            }
        }

        private static JsonElement? FindById(JsonElement element, string id)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (element.TryGetProperty("Id", out JsonElement value) && value.ValueKind == JsonValueKind.String && value.GetString() == id) return element;
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    JsonElement? found = FindById(property.Value, id);
                    if (found != null) return found;
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray())
                {
                    JsonElement? found = FindById(item, id);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static string Body(string id, string listener, string origin)
        {
            return "{\"Identifier\":\"" + id + "\",\"Name\":\"" + id + "\",\"Listener\":\"" + listener + "\",\"OriginServers\":[\"" + origin
                + "\"],\"LoadBalancing\":\"RoundRobin\",\"ConnectTimeoutMs\":2000,\"DrainTimeoutMs\":1000}";
        }

        private static byte PatternByte(long index)
        {
            return (byte)((index * 31 + (index >> 13)) & 0xFF);
        }

        private static void Pattern(byte[] buffer, long start, int count)
        {
            for (int i = 0; i < count; i++) buffer[i] = PatternByte(start + i);
        }

        private static async Task SendAllAsync(Socket s, byte[] data, CancellationToken token)
        {
            int sent = 0;
            while (sent < data.Length) sent += await s.SendAsync(new ArraySegment<byte>(data, sent, data.Length - sent), SocketFlags.None, token);
        }

        private static async Task RoundTripAsync(Socket s, byte[] data, CancellationToken token)
        {
            await SendAllAsync(s, data, token);
            byte[] back = new byte[data.Length];
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                int got = await TcpTestOrigin.ReadAtMostAsync(s, back, back.Length, cts.Token);
                if (got != data.Length) throw new InvalidOperationException("connection closed after " + got + " of " + data.Length + " bytes");
            }
            if (!back.SequenceEqual(data)) throw new InvalidOperationException("echo differs");
        }

        private static async Task<byte[]> ReadToEndAsync(Socket s, CancellationToken token)
        {
            List<byte> all = new List<byte>();
            byte[] buffer = new byte[65536];
            while (true)
            {
                int n = await s.ReceiveAsync(buffer, SocketFlags.None, token);
                if (n == 0) break;
                all.AddRange(buffer.Take(n));
            }
            return all.ToArray();
        }

        // How the peer closed: "eof" (end of stream), "reset" (a socket error), or "open" (nothing within the timeout).
        private static async Task<string> ReadCloseAsync(Socket s, TimeSpan timeout)
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(timeout))
            {
                byte[] buffer = new byte[4096];
                try
                {
                    while (true)
                    {
                        int n = await s.ReceiveAsync(buffer, SocketFlags.None, cts.Token);
                        if (n == 0) return "eof";
                    }
                }
                catch (SocketException e)
                {
                    return "reset (" + e.SocketErrorCode + ")";
                }
                catch (OperationCanceledException)
                {
                    return "open";
                }
            }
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
                        int n = await s.ReceiveAsync(buffer, SocketFlags.None, cts.Token);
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

        // Counts measurements on the harness listener by one tag's value.
        private static void CountByTag(object gate, Dictionary<string, long> counts, ReadOnlySpan<KeyValuePair<string, object?>> tags, string key, long value)
        {
            string? listener = null;
            string? tagValue = null;
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "listener") listener = tag.Value as string;
                else if (tag.Key == key) tagValue = tag.Value as string;
            }
            if (listener != TcpProxyHarness.ListenerId || tagValue == null) return;
            lock (gate)
            {
                counts.TryGetValue(tagValue, out long current);
                counts[tagValue] = current + value;
            }
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        private static Task<Resp> Api(TcpProxyHarness h, string method, string path, string? body)
        {
            return Send(method, h.ManagementUrl(path), body, AdminToken);
        }

        private static async Task<Resp> Send(string method, string url, string? body, string? token)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), url))
            {
                if (token != null) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return new Resp { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false) };
                }
            }
        }

        private static TestCaseDescriptor Int(
            string caseId,
            string displayName,
            Func<TcpProxyHarness, CancellationToken, Task> body,
            int origins,
            bool enableManagement = false,
            Action<SwitchboardSettings>? configure = null,
            Action<TcpTestOrigin>? configureOrigin = null,
            bool captureHeaders = false,
            bool start = true)
        {
            return new TestCaseDescriptor(
                suiteId: IntegrationSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    Action<TcpTestOrigin>? originSetup = configureOrigin;
                    if (captureHeaders) originSetup = o => o.Handler = o.CaptureProxyHeaderThenEchoAsync;
                    using (TcpProxyHarness h = new TcpProxyHarness(origins, enableManagement, configure, originSetup))
                    {
                        if (start) h.Start();
                        await body(h, ct).ConfigureAwait(false);
                    }
                });
        }

        #endregion

        #region Private-Classes

        private sealed class Resp
        {
            public int Status { get; set; } = 0;
            public string Body { get; set; } = "";
        }

        #endregion
    }
}
