#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7.1 E9 integration: inbound PROXY protocol v2 over real sockets. Valid IPv4, IPv6, and LOCAL headers; headers
    /// split across writes; truncated, oversized, malformed, slow, and spoofed headers; untrusted peers; V2Optional with
    /// and without a header; the IP filter on the resolved address; the reader on a real socket; the management API; and
    /// the two-hop chain (Switchboard to Switchboard to a recording origin that parses the PROXY header), which keeps the
    /// client's address and port.
    /// </summary>
    public static partial class V71ProxyProtocolSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string IntSuiteId = "V71Int_ProxyProtocol";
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

        private static readonly IPEndPoint _ClaimedV4 = new IPEndPoint(IPAddress.Parse("198.51.100.7"), 51234);
        private static readonly IPEndPoint _BalancerV4 = new IPEndPoint(IPAddress.Parse("203.0.113.1"), 7000);
        private static readonly IPEndPoint _ClaimedV6 = new IPEndPoint(IPAddress.Parse("2001:db8::7"), 4433);
        private static readonly IPEndPoint _BalancerV6 = new IPEndPoint(IPAddress.Parse("2001:db8::1"), 7000);

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Int("AcceptedIpv4", "A trusted IPv4 header is consumed: the origin sees the client in its own PROXY header, and the session records client and peer", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        byte[] header = ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, "edge");
                        await SendAllAsync(c, header.Concat(new byte[] { 1, 2, 3 }).ToArray(), ct);
                        await ExpectEchoAsync(c, new byte[] { 1, 2, 3 }, ct);
                        c.Shutdown(SocketShutdown.Send);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed");
                    }

                    ProxyProtocolV2Header outbound = await OutboundHeaderAsync(h.Origins[0]);
                    Check.Equal(_ClaimedV4.ToString(), outbound.Source!.ToString(), "origin sees the claimed client");
                    Check.Equal(_BalancerV4.ToString(), outbound.Destination!.ToString(), "and the original destination");

                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ClientFin, r.CloseReason, "reason");
                    Check.Equal("198.51.100.7", r.ClientAddress, "client address");
                    Check.Equal(51234, r.ClientPort, "client port");
                    Check.Equal("127.0.0.1", r.PeerAddress, "peer");
                    Check.True(r.ProxyProtocolReceived, "received");
                    Check.True(r.ProxyProtocol, "sent on");
                    Check.Equal(3L, r.BytesFromClient, "the inbound header is not counted as client bytes");
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.1"), configureOrigin: Recording, proxyToOrigin: true),

                Int("AcceptedIpv6", "A trusted IPv6 header is consumed and its source sent on in an IPv6 header", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(c, ProxyProtocolV2.Build(_ClaimedV6, _BalancerV6, null).Concat(new byte[] { 9 }).ToArray(), ct);
                        await ExpectEchoAsync(c, new byte[] { 9 }, ct);
                    }
                    ProxyProtocolV2Header outbound = await OutboundHeaderAsync(h.Origins[0]);
                    Check.Equal("2001:db8::7", outbound.Source!.Address.ToString(), "IPv6 client");
                    Check.Equal(4433, outbound.Source.Port, "IPv6 client port");
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal("2001:db8::7", r.ClientAddress, "client address");
                    Check.Equal(4433, r.ClientPort, "client port");
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.0/8"), configureOrigin: Recording, proxyToOrigin: true),

                Int("SplitAcrossWrites", "A header that arrives a few bytes at a time within the timeout is accepted, and nothing after it is lost", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        byte[] all = ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, "edge").Concat(Encoding.ASCII.GetBytes("hello")).ToArray();
                        for (int i = 0; i < all.Length; i += 5)
                        {
                            await SendAllAsync(c, all.Skip(i).Take(5).ToArray(), ct);
                            await Task.Delay(20, ct);
                        }
                        await ExpectEchoAsync(c, Encoding.ASCII.GetBytes("hello"), ct);
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal("198.51.100.7", r.ClientAddress, "client address");
                    Check.Equal(5L, r.BytesFromClient, "data bytes only");
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.1")),

                Int("Local", "A LOCAL header (a balancer's health probe) is accepted with the peer as the client", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        byte[] local = new byte[16];
                        Array.Copy(ProxyProtocolV2.Signature.ToArray(), local, 12);
                        local[12] = 0x20;
                        await SendAllAsync(c, local.Concat(new byte[] { 7 }).ToArray(), ct);
                        await ExpectEchoAsync(c, new byte[] { 7 }, ct);
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal("127.0.0.1", r.ClientAddress, "peer is the client");
                    Check.Equal("127.0.0.1", r.PeerAddress, "peer recorded");
                    Check.True(r.ProxyProtocolReceived, "a header was read");
                    Check.Equal(TcpProxyHarness.OriginId(0), r.OriginIdentifier, "relayed to the origin");
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.1")),

                Int("Missing", "With V2, data that does not start with the signature is closed before any origin is dialed", async (h, ct) =>
                {
                    await RejectedAsync(h, Encoding.ASCII.GetBytes("PING\r\n"), false, ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ProxyProtocolRejected, r.CloseReason, "reason");
                    Check.Equal(TcpOutcomeEnum.Rejected, r.Outcome, "outcome");
                    Check.False(r.ProxyProtocolReceived, "not received");
                    Check.True(r.PeerAddress == null && r.ClientAddress == "127.0.0.1", "addresses");
                    await NoOriginDialedAsync(h);
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.1")),

                Int("Malformed", "A header with version 1 in the binary form is closed", async (h, ct) =>
                {
                    byte[] header = ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, null);
                    header[12] = 0x11;
                    await RejectedAsync(h, header, false, ct);
                    Check.Equal(TcpCloseReasonEnum.ProxyProtocolRejected, (await SingleAsync(h)).CloseReason, "reason");
                    await NoOriginDialedAsync(h);
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.1")),

                Int("Oversized", "A header whose length makes it larger than 64 KiB is closed from its fixed part", async (h, ct) =>
                {
                    byte[] fixedPart = ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, null).Take(16).ToArray();
                    fixedPart[14] = 0xFF;
                    fixedPart[15] = 0xFF;
                    await RejectedAsync(h, fixedPart, false, ct);
                    Check.Equal(TcpCloseReasonEnum.ProxyProtocolRejected, (await SingleAsync(h)).CloseReason, "reason");
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.1")),

                Int("Truncated", "A peer that ends its stream halfway through the header is closed", async (h, ct) =>
                {
                    byte[] half = ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, null).Take(20).ToArray();
                    await RejectedAsync(h, half, true, ct);
                    Check.Equal(TcpCloseReasonEnum.ProxyProtocolRejected, (await SingleAsync(h)).CloseReason, "reason");
                    await NoOriginDialedAsync(h);
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.1")),

                Int("Slow", "A header not complete within ProxyHeaderTimeoutMs is closed; nothing is sent to the origin", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(c, ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, null).Take(14).ToArray(), ct);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(15)), "closed after the timeout");
                    }
                    Check.Equal(TcpCloseReasonEnum.ProxyProtocolRejected, (await SingleAsync(h)).CloseReason, "reason");
                    await NoOriginDialedAsync(h);
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.1", 300)),

                Int("UntrustedRequired", "With V2, a valid header from a peer outside TrustedProxies is closed", async (h, ct) =>
                {
                    await RejectedAsync(h, ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, null), false, ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ProxyProtocolRejected, r.CloseReason, "reason");
                    Check.Equal("127.0.0.1", r.ClientAddress, "the claim was not honored");
                    await NoOriginDialedAsync(h);
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2, "192.0.2.1")),

                Int("SpoofedOptional", "With V2Optional, a header from an untrusted peer is never honored: it is relayed as data and the origin sees the peer", async (h, ct) =>
                {
                    byte[] spoof = ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, null);
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(c, spoof, ct);
                        await ExpectEchoAsync(c, spoof, ct);
                    }
                    ProxyProtocolV2Header outbound = await OutboundHeaderAsync(h.Origins[0]);
                    Check.Equal("127.0.0.1", outbound.Source!.Address.ToString(), "origin sees the real peer");
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal("127.0.0.1", r.ClientAddress, "client is the peer");
                    Check.False(r.ProxyProtocolReceived, "not received");
                    Check.True(r.PeerAddress == null, "no peer recorded");
                    Check.Equal((long)spoof.Length, r.BytesFromClient, "spoofed header relayed as data");
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2Optional, "192.0.2.1"), configureOrigin: Recording, proxyToOrigin: true),

                Int("OptionalWithHeader", "With V2Optional, a trusted header is honored", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(c, ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, null).Concat(new byte[] { 5 }).ToArray(), ct);
                        await ExpectEchoAsync(c, new byte[] { 5 }, ct);
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal("198.51.100.7", r.ClientAddress, "claimed client");
                    Check.True(r.ProxyProtocolReceived, "received");
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2Optional, "127.0.0.1")),

                Int("OptionalWithoutHeader", "With V2Optional, a trusted connection without a header is relayed whole, its first bytes included", async (h, ct) =>
                {
                    byte[] data = Encoding.ASCII.GetBytes("\r\n\r\nGET / HTTP/1.0\r\n\r\n");
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(c, data, ct);
                        await ExpectEchoAsync(c, data, ct);
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal("127.0.0.1", r.ClientAddress, "client is the peer");
                    Check.False(r.ProxyProtocolReceived, "no header");
                    Check.Equal((long)data.Length, r.BytesFromClient, "every byte relayed and counted");
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2Optional, "127.0.0.1")),

                Int("OptionalSilentClient", "With V2Optional, a client that waits for the server is relayed once ProxyHeaderTimeoutMs passes", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        // Send nothing for well past the header timeout, as a client of a server-first protocol would.
                        await Task.Delay(1000, ct);
                        await SendAllAsync(c, new byte[] { 4, 2 }, ct);
                        await ExpectEchoAsync(c, new byte[] { 4, 2 }, ct);
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.False(r.ProxyProtocolReceived, "no header");
                    Check.True(r.ConnectLatencyMs.HasValue && r.ConnectLatencyMs.Value >= 250, "waited for the timeout: " + r.ConnectLatencyMs);
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2Optional, "127.0.0.1", 300)),

                Int("IpFilterUsesClient", "The endpoint IP filter judges the address the header named, not the balancer's", async (h, ct) =>
                {
                    using (Socket allowed = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(allowed, ProxyProtocolV2.Build(new IPEndPoint(IPAddress.Parse("192.0.2.50"), 1111), _BalancerV4, null).Concat(new byte[] { 1 }).ToArray(), ct);
                        await ExpectEchoAsync(allowed, new byte[] { 1 }, ct);
                    }
                    await RejectedAsync(h, ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, null), false, ct);
                    List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, 2);
                    TcpSessionRecord denied = rows.Single(r => r.CloseReason == TcpCloseReasonEnum.RejectedFilter);
                    Check.Equal("198.51.100.7", denied.ClientAddress, "denied client recorded");
                    Check.Equal(0, denied.ConnectAttempts, "the denied client never reached the origin");
                    Check.Equal(1, rows.Single(r => r.CloseReason != TcpCloseReasonEnum.RejectedFilter).ConnectAttempts, "the allowed client did");
                }, configure: s =>
                {
                    Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.1")(s);
                    s.TcpEndpoints[0].IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "198.51.100.0/24" } };
                }),

                Int("NoneRelaysHeaderBytes", "A listener with AcceptProxyProtocol None relays a PROXY header as ordinary data (7.0 behavior)", async (h, ct) =>
                {
                    byte[] header = ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, null);
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(c, header, ct);
                        await ExpectEchoAsync(c, header, ct);
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal("127.0.0.1", r.ClientAddress, "peer");
                    Check.False(r.ProxyProtocolReceived, "not read");
                    Check.True(r.PeerAddress == null, "no peer");
                }),

                Int("ReaderOnRealSocket", "ProxyProtocolV2.ReadAsync reads exactly the header and leaves the next bytes on the socket", async (h, ct) =>
                {
                    using (TcpListener server = new TcpListener(IPAddress.Loopback, 0))
                    {
                        server.Start();
                        int port = ((IPEndPoint)server.LocalEndpoint).Port;
                        using (Socket client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                        {
                            await client.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), ct);
                            using (Socket accepted = await server.AcceptSocketAsync(ct))
                            {
                                await SendAllAsync(client, ProxyProtocolV2.Build(_ClaimedV4, _BalancerV4, "x").Concat(new byte[] { 0xAB, 0xCD }).ToArray(), ct);
                                ProxyProtocolV2ReadResult read = await ProxyProtocolV2.ReadAsync(accepted, false, 5000, ct);
                                Check.Equal(ProxyProtocolInboundResultEnum.Accepted, read.Result, "accepted");
                                Check.Equal(_ClaimedV4.ToString(), read.Header!.Source!.ToString(), "source");
                                byte[] rest = new byte[2];
                                Check.Equal(2, await TcpTestOrigin.ReadAtMostAsync(accepted, rest, 2, ct), "next bytes left");
                                Check.True(rest[0] == 0xAB && rest[1] == 0xCD, "next bytes intact");

                                await SendAllAsync(client, new byte[] { 0x0D, 0x0A, 0x47 }, ct);
                                ProxyProtocolV2ReadResult absent = await ProxyProtocolV2.ReadAsync(accepted, true, 5000, ct);
                                Check.Equal(ProxyProtocolInboundResultEnum.Absent, absent.Result, "absent");
                                Check.Equal("0D0A47", Convert.ToHexString(absent.Prefix), "prefix kept");
                            }
                        }
                        server.Stop();
                    }
                }, origins: 0),

                Int("ManagementApi", "Listener API reports AcceptProxyProtocol; PUT /settings rejects missing or invalid TrustedProxies at their fields and stores valid ones for the next start", async (h, ct) =>
                {
                    Resp listener = await Api(h, "GET", "/listeners/" + TcpProxyHarness.ListenerId, null);
                    Check.Equal(200, listener.Status, "listener: " + listener.Body);
                    Check.Equal("V2Optional", JsonNode.Parse(listener.Body)!["AcceptProxyProtocol"]!.GetValue<string>(), "mode reported");

                    JsonObject missing = await GetSettingsAsync(h);
                    missing["Listeners"]!["Tcp"]![0]!["AcceptProxyProtocol"] = "V2";
                    missing["Listeners"]!["Tcp"]![0]!["TrustedProxies"] = new JsonArray();
                    Resp bad = await Api(h, "PUT", "/settings", missing.ToJsonString());
                    Check.Equal(400, bad.Status, "missing trusted proxies: " + bad.Body);
                    Check.Contains(bad.Body, "ProxyProtocolTrustedProxiesRequired", "required code");
                    Check.Contains(bad.Body, "Listeners.Tcp[0].TrustedProxies", "required field");

                    JsonObject invalid = await GetSettingsAsync(h);
                    invalid["Listeners"]!["Tcp"]![0]!["TrustedProxies"] = new JsonArray("10.0.0.0/8", "nope");
                    bad = await Api(h, "PUT", "/settings", invalid.ToJsonString());
                    Check.Equal(400, bad.Status, "invalid entry: " + bad.Body);
                    Check.Contains(bad.Body, "ProxyProtocolTrustedProxyInvalid", "invalid code");
                    Check.Contains(bad.Body, "Listeners.Tcp[0].TrustedProxies[1]", "invalid field");

                    JsonObject valid = await GetSettingsAsync(h);
                    valid["Listeners"]!["Tcp"]![0]!["AcceptProxyProtocol"] = "V2";
                    valid["Listeners"]!["Tcp"]![0]!["TrustedProxies"] = new JsonArray("10.0.0.0/8");
                    valid["Listeners"]!["Tcp"]![0]!["ProxyHeaderTimeoutMs"] = 1500;
                    Resp ok = await Api(h, "PUT", "/settings", valid.ToJsonString());
                    Check.Equal(200, ok.Status, "valid: " + ok.Body);
                    TcpListenerSettings stored = h.Settings.Listeners.Tcp.Single();
                    Check.Equal(TcpAcceptProxyProtocolEnum.V2, stored.AcceptProxyProtocol, "stored mode");
                    Check.Equal("10.0.0.0/8", stored.TrustedProxies.Single(), "stored list");
                    Check.Equal(1500, stored.ProxyHeaderTimeoutMs, "stored timeout");
                    JsonObject after = await GetSettingsAsync(h);
                    Check.Equal("V2", after["Listeners"]!["Tcp"]![0]!["AcceptProxyProtocol"]!.GetValue<string>(), "GET returns the mode");

                    // Restart required: the running listener keeps the settings it started with (trusted 127.0.0.1, optional).
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendAllAsync(c, new byte[] { 3 }, ct);
                        await ExpectEchoAsync(c, new byte[] { 3 }, ct);
                    }
                }, configure: Accept(TcpAcceptProxyProtocolEnum.V2Optional, "127.0.0.1", 300)),

                new TestCaseDescriptor(
                    suiteId: IntSuiteId,
                    caseId: "TwoHopChain",
                    displayName: "Switchboard to Switchboard to a recording origin: the origin's PROXY header carries the test client's real address and port",
                    executeAsync: async ct =>
                    {
                        using (TcpProxyHarness inner = new TcpProxyHarness(1, true, s =>
                        {
                            Accept(TcpAcceptProxyProtocolEnum.V2, "127.0.0.1")(s);
                            s.TcpEndpoints[0].ProxyProtocol = TcpProxyProtocolEnum.V2;
                        }, Recording))
                        {
                            inner.Start();
                            using (TcpProxyHarness edge = new TcpProxyHarness(0, true, s =>
                            {
                                s.Origins.Add(new OriginServer
                                {
                                    Identifier = "inner-tier",
                                    Name = "inner-tier",
                                    Hostname = "127.0.0.1",
                                    Port = inner.TcpPort,
                                    Type = OriginTypeEnum.Tcp,
                                    HealthCheckIntervalMs = 1000,
                                    HealthyThreshold = 1,
                                    UnhealthyThreshold = 1,
                                    MaxParallelRequests = 5000
                                });
                                s.TcpEndpoints[0].OriginServers = new List<string> { "inner-tier" };
                                s.TcpEndpoints[0].ProxyProtocol = TcpProxyProtocolEnum.V2;
                            }))
                            {
                                edge.Start();
                                IPEndPoint client;
                                using (Socket c = await edge.ConnectAsync(ct))
                                {
                                    client = (IPEndPoint)c.LocalEndPoint!;
                                    await SendAllAsync(c, Encoding.ASCII.GetBytes("two hops"), ct);
                                    await ExpectEchoAsync(c, Encoding.ASCII.GetBytes("two hops"), ct);
                                    c.Shutdown(SocketShutdown.Send);
                                    Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed");
                                }

                                ProxyProtocolV2Header seen = await OutboundHeaderAsync(inner.Origins[0]);
                                Check.Equal("127.0.0.1", seen.Source!.Address.ToString(), "client address at the origin");
                                Check.Equal(client.Port, seen.Source.Port, "client port at the origin (" + client.Port + ")");

                                // The edge's TCP health checks connect to the inner listener and send no header, so the inner
                                // tier also records them as rejected; the relayed session is the one that names the client.
                                List<TcpSessionRecord> innerRows = await WaitForSessionsAsync(inner, 1);
                                TcpSessionRecord? innerSession = null;
                                await WaitFor(() =>
                                {
                                    innerRows = WaitForSessionsAsync(inner, 1).GetAwaiter().GetResult();
                                    innerSession = innerRows.FirstOrDefault(r => r.CloseReason != TcpCloseReasonEnum.ProxyProtocolRejected);
                                    return innerSession != null;
                                }, "the inner tier's relayed session");
                                Check.True(innerRows.Where(r => r != innerSession).All(r => r.CloseReason == TcpCloseReasonEnum.ProxyProtocolRejected && r.BytesFromClient == 0), "the rest are health probes");
                                Check.Equal(client.Port, innerSession!.ClientPort, "inner tier records the client port");
                                Check.True(innerSession.ProxyProtocolReceived, "inner tier read the edge's header");
                                Check.Equal("127.0.0.1", innerSession.PeerAddress, "inner tier records the edge as peer");
                                TcpSessionRecord edgeSession = await SingleAsync(edge);
                                Check.Equal(client.Port, edgeSession.ClientPort, "edge records the same client");
                                Check.False(edgeSession.ProxyProtocolReceived, "edge read no header");
                            }
                        }
                    })
            };

            return new TestSuiteDescriptor(suiteId: IntSuiteId, displayName: "v7.1 E9 inbound PROXY protocol v2 (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Int(
            string caseId,
            string displayName,
            Func<TcpProxyHarness, CancellationToken, Task> body,
            int origins = 1,
            Action<SwitchboardSettings>? configure = null,
            Action<TcpTestOrigin>? configureOrigin = null,
            bool proxyToOrigin = false)
        {
            Action<SwitchboardSettings> all = s =>
            {
                configure?.Invoke(s);
                if (proxyToOrigin) s.TcpEndpoints[0].ProxyProtocol = TcpProxyProtocolEnum.V2;
            };
            return new TestCaseDescriptor(
                suiteId: IntSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    using (TcpProxyHarness h = new TcpProxyHarness(origins, true, all, configureOrigin))
                    {
                        h.Start();
                        await body(h, ct).ConfigureAwait(false);
                    }
                });
        }

        private static Action<SwitchboardSettings> Accept(TcpAcceptProxyProtocolEnum mode, string trusted, int timeoutMs = 3000)
        {
            return s =>
            {
                TcpListenerSettings l = s.Listeners.Tcp[0];
                l.AcceptProxyProtocol = mode;
                l.TrustedProxies = new List<string> { trusted };
                l.ProxyHeaderTimeoutMs = timeoutMs;
            };
        }

        private static void Recording(TcpTestOrigin origin)
        {
            origin.Handler = origin.CaptureProxyHeaderThenEchoAsync;
        }

        // The PROXY header the origin captured on its first relayed connection, parsed. Health check connections send
        // nothing, so their empty captures are skipped.
        private static async Task<ProxyProtocolV2Header> OutboundHeaderAsync(TcpTestOrigin origin)
        {
            byte[]? captured = null;
            await WaitFor(() =>
            {
                captured = origin.CapturedHeaders.FirstOrDefault(b => b.Length > 0);
                return captured != null;
            }, "the origin to capture a header").ConfigureAwait(false);
            ProxyProtocolV2ParseResultEnum result = ProxyProtocolV2.TryParse(captured, out ProxyProtocolV2Header? header);
            if (result != ProxyProtocolV2ParseResultEnum.Complete || header == null)
                throw new InvalidOperationException("the origin did not receive a PROXY v2 header: " + result + " " + Convert.ToHexString(captured!));
            return header;
        }

        // The single session was closed before any origin was dialed (health check connections to the origin do not
        // count).
        private static async Task NoOriginDialedAsync(TcpProxyHarness h)
        {
            TcpSessionRecord r = await SingleAsync(h).ConfigureAwait(false);
            Check.Equal(0, r.ConnectAttempts, "no origin dialed");
            Check.True(r.OriginIdentifier == null && r.OriginConnectedUtc == null, "no origin reached");
        }

        // Connect, send, optionally end the stream, and expect the proxy to close the connection.
        private static async Task RejectedAsync(TcpProxyHarness h, byte[] data, bool endStream, CancellationToken token)
        {
            using (Socket c = await h.ConnectAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await SendAllAsync(c, data, token).ConfigureAwait(false);
                    if (endStream) c.Shutdown(SocketShutdown.Send);
                }
                catch (SocketException)
                {
                    // Already closed by the proxy.
                }
                if (!await IsClosedAsync(c, TimeSpan.FromSeconds(15)).ConfigureAwait(false))
                    throw new InvalidOperationException("the proxy did not close the connection");
            }
        }

        private static async Task<TcpSessionRecord> SingleAsync(TcpProxyHarness h)
        {
            List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, 1).ConfigureAwait(false);
            if (rows.Count != 1) throw new InvalidOperationException("expected one session, found " + rows.Count);
            return rows[0];
        }

        private static async Task<List<TcpSessionRecord>> WaitForSessionsAsync(TcpProxyHarness h, int count)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (true)
            {
                await h.Daemon.TcpProxy.Sessions!.FlushAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                EnumerationResult<TcpSessionRecord> page = await h.Daemon.Client.TcpSessions.EnumerateAsync(new TcpSessionEnumerationQuery { MaxResults = 1000 }).ConfigureAwait(false);
                if (page.Objects.Count >= count) return page.Objects;
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for " + count + " sessions, found " + page.Objects.Count);
                await Task.Delay(50).ConfigureAwait(false);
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

        private static async Task SendAllAsync(Socket s, byte[] data, CancellationToken token)
        {
            int sent = 0;
            while (sent < data.Length) sent += await s.SendAsync(new ArraySegment<byte>(data, sent, data.Length - sent), SocketFlags.None, token).ConfigureAwait(false);
        }

        private static async Task ExpectEchoAsync(Socket s, byte[] expected, CancellationToken token)
        {
            byte[] back = new byte[expected.Length];
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                int got = await TcpTestOrigin.ReadAtMostAsync(s, back, back.Length, cts.Token).ConfigureAwait(false);
                if (got != expected.Length) throw new InvalidOperationException("connection closed after " + got + " of " + expected.Length + " bytes");
            }
            if (!back.SequenceEqual(expected)) throw new InvalidOperationException("echo differs: " + Convert.ToHexString(back) + " instead of " + Convert.ToHexString(expected));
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
                catch (ObjectDisposedException)
                {
                    return true;
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
        }

        private static async Task<JsonObject> GetSettingsAsync(TcpProxyHarness h)
        {
            Resp get = await Api(h, "GET", "/settings", null).ConfigureAwait(false);
            if (get.Status != 200) throw new InvalidOperationException("GET /settings: " + get.Status + " " + get.Body);
            return JsonNode.Parse(get.Body)!.AsObject();
        }

        private static async Task<Resp> Api(TcpProxyHarness h, string method, string path, string? body)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl(path)))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AdminToken);
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
                {
                    return new Resp { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false) };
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
