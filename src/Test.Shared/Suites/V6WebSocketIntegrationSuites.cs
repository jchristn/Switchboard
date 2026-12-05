namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v6 integration suites for WebSocket proxying (<c>GatewayService.ProxyWebSocketAsync</c> and
    /// <see cref="UpgradeTunnel"/>). Each case boots a real daemon in front of raw-TCP
    /// <see cref="V6WebSocketOriginHost"/> echo origins and drives real WebSocket traffic with
    /// <see cref="ClientWebSocket"/> and raw TCP clients.
    /// </summary>
    public static class V6WebSocketIntegrationSuites
    {
        #region Public-Members

        /// <summary>
        /// All WebSocket integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    DataPlane(),
                    Handshake(),
                    Failures(),
                    Policies(),
                    Coexistence()
                };
            }
        }

        #endregion

        #region Private-Members

        private const string WsKey = "dGhlIHNhbXBsZSBub25jZQ==";
        private static readonly TimeSpan _IoTimeout = TimeSpan.FromSeconds(15);

        #endregion

        #region Suites

        private static TestSuiteDescriptor DataPlane()
        {
            const string S = "V6Int_WebSocket_DataPlane";
            return new TestSuiteDescriptor(S, "V6 WebSocket: data plane (echo, sizes, concurrency, close)", new List<TestCaseDescriptor>
            {
                Rig(S, "TextEcho", "A text message is echoed through the tunnel", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await SendTextAsync(ws, "hello switchboard", ct).ConfigureAwait(false);
                        WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Text, m.Type, "message type");
                        Check.Equal("hello switchboard", m.Text, "echoed text");
                        Check.Equal(1, rig.Ws[0].UpgradeCount, "origin saw one upgrade");
                    }
                }),

                Rig(S, "UnicodeTextEcho", "Multi-byte UTF-8 text survives the tunnel unchanged", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        string text = "héllo wörld 你好 🚀";
                        await SendTextAsync(ws, text, ct).ConfigureAwait(false);
                        WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                        Check.Equal(text, m.Text, "echoed unicode text");
                    }
                }),

                Rig(S, "BinaryEcho", "A binary message with every byte value is echoed unchanged", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        byte[] data = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
                        await ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                        WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Binary, m.Type, "message type");
                        Check.True(m.Data.SequenceEqual(data), "binary payload identical");
                    }
                }),

                Rig(S, "FrameLengthBoundaries", "Payloads at the 7/16/64-bit frame-length boundaries (0,1,125,126,127,65535,65536,65537) echo intact", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        foreach (int size in new int[] { 0, 1, 125, 126, 127, 65535, 65536, 65537 })
                        {
                            byte[] data = Pattern(size, size);
                            await ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                            WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                            Check.Equal(size, m.Data.Length, "echo length for size " + size);
                            Check.True(m.Data.SequenceEqual(data), "echo content for size " + size);
                        }
                    }
                }),

                Rig(S, "LargeMessage1MB", "A 1 MB binary message round-trips intact", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        byte[] data = Pattern(1024 * 1024, 7);
                        await ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                        WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                        Check.Equal(data.Length, m.Data.Length, "1 MB length");
                        Check.True(m.Data.SequenceEqual(data), "1 MB content");
                    }
                }),

                Rig(S, "FragmentedMessage", "A message sent as several fragments is reassembled by the client after the round trip", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes("part1-")), WebSocketMessageType.Text, false, ct).ConfigureAwait(false);
                        await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes("part2-")), WebSocketMessageType.Text, false, ct).ConfigureAwait(false);
                        await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes("part3")), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                        WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                        Check.Equal("part1-part2-part3", m.Text, "reassembled message");
                    }
                }),

                Rig(S, "ManySequentialMessages", "500 request/response messages arrive in order", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        for (int i = 0; i < 500; i++)
                        {
                            await SendTextAsync(ws, "msg-" + i, ct).ConfigureAwait(false);
                            WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                            Check.Equal("msg-" + i, m.Text, "message " + i);
                        }
                        Check.Equal(500, rig.Ws[0].MessagesReceived, "origin received 500 messages");
                    }
                }),

                Rig(S, "PipelinedMessages", "200 messages sent back-to-back without waiting are echoed in order", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Task sender = Task.Run(async () =>
                        {
                            for (int i = 0; i < 200; i++) await SendTextAsync(ws, "p" + i, ct).ConfigureAwait(false);
                        });
                        for (int i = 0; i < 200; i++)
                        {
                            WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                            Check.Equal("p" + i, m.Text, "pipelined message " + i);
                        }
                        await sender.ConfigureAwait(false);
                    }
                }),

                Rig(S, "ConcurrentSockets", "10 concurrent sockets each exchange 25 messages without cross-talk", 1, null, async (rig, ct) =>
                {
                    List<Task> tasks = new List<Task>();
                    for (int s = 0; s < 10; s++)
                    {
                        int socketIndex = s;
                        tasks.Add(Task.Run(async () =>
                        {
                            using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo?socket=" + socketIndex, null, ct).ConfigureAwait(false))
                            {
                                for (int i = 0; i < 25; i++)
                                {
                                    string payload = "s" + socketIndex + "-m" + i;
                                    await SendTextAsync(ws, payload, ct).ConfigureAwait(false);
                                    WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                                    Check.Equal(payload, m.Text, "socket " + socketIndex + " message " + i);
                                }
                                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct).ConfigureAwait(false);
                            }
                        }));
                    }
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                    Check.Equal(10, rig.Ws[0].UpgradeCount, "origin saw 10 upgrades");
                    Check.Equal(250, rig.Ws[0].MessagesReceived, "origin received 250 messages");
                }),

                Rig(S, "ServerPush", "Messages the origin pushes right after the handshake reach the client in order", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/push?n=25", null, ct).ConfigureAwait(false))
                    {
                        for (int i = 0; i < 25; i++)
                        {
                            WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                            Check.Equal("push-" + i, m.Text, "pushed message " + i);
                        }
                        await SendTextAsync(ws, "after-push", ct).ConfigureAwait(false);
                        WsMessage echo = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                        Check.Equal("after-push", echo.Text, "echo works after the push burst");
                    }
                }),

                Rig(S, "ClientInitiatedClose", "Client close handshake completes with the client's status and description", 1, null, async (rig, ct) =>
                {
                    ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false);
                    using (ws)
                    {
                        await SendTextAsync(ws, "x", ct).ConfigureAwait(false);
                        await ReceiveAsync(ws, ct).ConfigureAwait(false);
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "client done", ct).ConfigureAwait(false);
                        Check.Equal(WebSocketState.Closed, ws.State, "client state after close");
                        Check.Equal(WebSocketCloseStatus.NormalClosure, ws.CloseStatus, "close status echoed by origin");
                        Check.Equal("client done", ws.CloseStatusDescription, "close description echoed by origin");
                    }
                    await WaitUntilAsync(() => rig.Ws[0].ClosesReceived == 1, "origin received the close frame").ConfigureAwait(false);
                    await WaitUntilAsync(() => rig.Ws[0].ConnectionsEnded == 1, "origin connection ended").ConfigureAwait(false);
                }),

                Rig(S, "ServerInitiatedClose", "Origin close handshake (1000, \"bye\") reaches the client and the client reply reaches the origin", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await SendTextAsync(ws, "close-me", ct).ConfigureAwait(false);
                        WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Close, m.Type, "client received close");
                        Check.Equal(WebSocketCloseStatus.NormalClosure, ws.CloseStatus, "close status from origin");
                        Check.Equal("bye", ws.CloseStatusDescription, "close description from origin");
                        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "ack", ct).ConfigureAwait(false);
                    }
                    await WaitUntilAsync(() => rig.Ws[0].ClosesReceived == 1, "origin received the client's close reply").ConfigureAwait(false);
                }),

                Rig(S, "CustomCloseCode", "An application close code (4001) and reason pass through the tunnel", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await ws.CloseAsync((WebSocketCloseStatus)4001, "app-specific", ct).ConfigureAwait(false);
                        Check.Equal(4001, (int)ws.CloseStatus!.Value, "custom close code echoed");
                        Check.Equal("app-specific", ws.CloseStatusDescription, "custom reason echoed");
                    }
                }),

                Rig(S, "PingPongRaw", "A raw client ping is answered by the origin's pong through the tunnel, payload intact", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(101, r.Status, "upgrade status");
                        await WriteMaskedFrameAsync(r.Stream!, 0x9, Encoding.ASCII.GetBytes("are-you-there"), ct).ConfigureAwait(false);
                        RawFrame f = await ReadFrameAsync(r, ct).ConfigureAwait(false);
                        Check.Equal(0xA, f.Opcode, "pong opcode");
                        Check.Equal("are-you-there", Encoding.ASCII.GetString(f.Payload), "pong payload");
                        await WriteMaskedFrameAsync(r.Stream!, 0x1, Encoding.ASCII.GetBytes("raw-text"), ct).ConfigureAwait(false);
                        RawFrame t = await ReadFrameAsync(r, ct).ConfigureAwait(false);
                        Check.Equal(0x1, t.Opcode, "text opcode");
                        Check.Equal("raw-text", Encoding.ASCII.GetString(t.Payload), "raw text echo");
                    }
                }),

                Rig(S, "KeepAlivePings", "Client keep-alive pings (200 ms interval, pong required) keep the socket healthy for 1.5 s", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", o =>
                    {
                        o.KeepAliveInterval = TimeSpan.FromMilliseconds(200);
                        o.KeepAliveTimeout = TimeSpan.FromSeconds(5);
                    }, ct).ConfigureAwait(false))
                    {
                        Task<WsMessage> pending = ReceiveAsync(ws, ct);
                        await Task.Delay(1500, ct).ConfigureAwait(false);
                        Check.False(pending.IsCompleted, "no unexpected message or failure while idle with keep-alives");
                        Check.Equal(WebSocketState.Open, ws.State, "socket still open");
                        await SendTextAsync(ws, "still-alive", ct).ConfigureAwait(false);
                        WsMessage m = await pending.ConfigureAwait(false);
                        Check.Equal("still-alive", m.Text, "echo after keep-alive period");
                    }
                }),

                Rig(S, "BytesAfterHandshakeInSameSegment", "A frame written in the same TCP write as the upgrade request is delivered to the origin", 1, null, async (rig, ct) =>
                {
                    // The client must not send frames before 101, but the tunnel must not lose bytes already buffered.
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(101, r.Status, "upgrade status");
                        byte[] a = BuildMaskedFrame(0x1, Encoding.ASCII.GetBytes("one"));
                        byte[] b = BuildMaskedFrame(0x1, Encoding.ASCII.GetBytes("two"));
                        await r.Stream!.WriteAsync(a.Concat(b).ToArray(), ct).ConfigureAwait(false);
                        RawFrame f1 = await ReadFrameAsync(r, ct).ConfigureAwait(false);
                        RawFrame f2 = await ReadFrameAsync(r, ct).ConfigureAwait(false);
                        Check.Equal("one", Encoding.ASCII.GetString(f1.Payload), "first coalesced frame");
                        Check.Equal("two", Encoding.ASCII.GetString(f2.Payload), "second coalesced frame");
                    }
                })
            });
        }

        private static TestSuiteDescriptor Handshake()
        {
            const string S = "V6Int_WebSocket_Handshake";
            return new TestSuiteDescriptor(S, "V6 WebSocket: upgrade request and 101 response decoration", new List<TestCaseDescriptor>
            {
                Rig(S, "ResponseHasOriginAndRequestId", "The relayed 101 carries x-sb-origin-id, x-sb-request-id, and the origin's own headers", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpStatusCode.SwitchingProtocols, ws.HttpStatusCode, "status code");
                        Check.Equal("ws-a", Header(ws, Constants.OriginServerHeader), "x-sb-origin-id");
                        Check.True(Guid.TryParse(Header(ws, Constants.RequestIdHeader), out _), "x-sb-request-id is a GUID");
                        Check.Equal("ws-a", Header(ws, "X-Origin-Server"), "origin's own header relayed");
                    }
                }),

                Rig(S, "RawResponseHead", "Raw 101 head: status line, Upgrade/Connection, correct Sec-WebSocket-Accept, single x-sb-origin-id", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(101, r.Status, "status");
                        Check.True(r.StatusLine.StartsWith("HTTP/1.1 101", StringComparison.Ordinal), "status line: " + r.StatusLine);
                        Check.Equal("websocket", (r.Headers.Get("Upgrade") ?? "").ToLowerInvariant(), "Upgrade header");
                        Check.Contains((r.Headers.Get("Connection") ?? "").ToLowerInvariant(), "upgrade", "Connection header");
                        Check.Equal(V6WebSocketOriginHost.ComputeAccept(WsKey), r.Headers.Get("Sec-WebSocket-Accept"), "accept key computed from the client's key");
                        Check.Equal(1, (r.Headers.GetValues(Constants.OriginServerHeader) ?? new string[0]).Length, "exactly one x-sb-origin-id");
                    }
                }),

                Rig(S, "ResponseRuleSet", "A response-phase Set rule (with {endpoint} template) decorates the 101", 1,
                    (ep, s) => ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Set, "X-Edge", "edge-{endpoint}")),
                    async (rig, ct) =>
                    {
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal("edge-" + rig.EndpointId, Header(ws, "X-Edge"), "response rule header on 101");
                        }
                    }),

                Rig(S, "ResponseRuleRemovesOriginId", "A response-phase Remove rule strips x-sb-origin-id from the 101", 1,
                    (ep, s) => ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Remove, Constants.OriginServerHeader)),
                    async (rig, ct) =>
                    {
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(101, r.Status, "status");
                            Check.True(r.Headers.Get(Constants.OriginServerHeader) == null, "x-sb-origin-id removed");
                            Check.True(r.Headers.Get(Constants.RequestIdHeader) != null, "x-sb-request-id still present");
                        }
                    }),

                Rig(S, "ResponseRuleAdd", "A response-phase Add rule appends a header to the 101", 1,
                    (ep, s) => ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Add, "X-Added", "a1")),
                    async (rig, ct) =>
                    {
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal("a1", r.Headers.Get("X-Added"), "added header");
                        }
                    }),

                Rig(S, "RequestRulesApplied", "Request-phase Set/Add/Remove rules (with {client_ip}) are applied to the forwarded upgrade request", 1,
                    (ep, s) =>
                    {
                        ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "X-Injected", "client={client_ip}"));
                        ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Add, "X-Also", "yes"));
                        ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Remove, "X-Remove-Me"));
                    },
                    async (rig, ct) =>
                    {
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", o => o.SetRequestHeader("X-Remove-Me", "secret"), ct).ConfigureAwait(false))
                        {
                            NameValueCollection h = rig.Ws[0].LastUpgradeHeaders!;
                            Check.Equal("client=127.0.0.1", h.Get("X-Injected"), "Set rule with template");
                            Check.Equal("yes", h.Get("X-Also"), "Add rule");
                            Check.True(h.Get("X-Remove-Me") == null, "Remove rule");
                        }
                    }),

                Rig(S, "ForwardingHeaders", "X-Forwarded-For/Proto/Host are set on the upgrade and a spoofed X-Forwarded-For is replaced", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", o => o.SetRequestHeader("X-Forwarded-For", "6.6.6.6"), ct).ConfigureAwait(false))
                    {
                        NameValueCollection h = rig.Ws[0].LastUpgradeHeaders!;
                        Check.Equal("127.0.0.1", h.Get("X-Forwarded-For"), "X-Forwarded-For is the real peer");
                        Check.Equal("http", h.Get("X-Forwarded-Proto"), "X-Forwarded-Proto");
                        Check.Contains(h.Get("X-Forwarded-Host") ?? "", "127.0.0.1", "X-Forwarded-Host");
                    }
                }),

                Rig(S, "ForwardingHeadersDisabled", "SendXForwardedFor/Proto=false suppresses those headers on the upgrade", 1,
                    (ep, s) =>
                    {
                        s.Forwarding.SendXForwardedFor = false;
                        s.Forwarding.SendXForwardedProto = false;
                    },
                    async (rig, ct) =>
                    {
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            NameValueCollection h = rig.Ws[0].LastUpgradeHeaders!;
                            Check.True(h.Get("X-Forwarded-For") == null, "no X-Forwarded-For");
                            Check.True(h.Get("X-Forwarded-Proto") == null, "no X-Forwarded-Proto");
                        }
                    }),

                Rig(S, "AuthorizationForwarded", "The client's Authorization header is forwarded on the upgrade", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", o => o.SetRequestHeader("Authorization", "Bearer abc.def"), ct).ConfigureAwait(false))
                    {
                        Check.Equal("Bearer abc.def", rig.Ws[0].LastUpgradeHeaders!.Get("Authorization"), "Authorization at origin");
                    }
                }),

                Rig(S, "HandshakeHeadersToOrigin", "Origin receives Host=origin host:port, Upgrade, Connection, the client's Sec-WebSocket-Key and Version", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(101, r.Status, "status");
                        NameValueCollection h = rig.Ws[0].LastUpgradeHeaders!;
                        Check.Equal("127.0.0.1:" + rig.Ws[0].Port, h.Get("Host"), "Host rewritten to the origin");
                        Check.Equal("websocket", h.Get("Upgrade"), "Upgrade");
                        Check.Equal("Upgrade", h.Get("Connection"), "Connection");
                        Check.Equal(WsKey, h.Get("Sec-WebSocket-Key"), "Sec-WebSocket-Key passed through");
                        Check.Equal("13", h.Get("Sec-WebSocket-Version"), "Sec-WebSocket-Version passed through");
                        Check.Equal(1, (h.GetValues("Host") ?? new string[0]).Length, "single Host header");
                    }
                }),

                Rig(S, "BlockedHeaderStripped", "A globally blocked header (x-blocked-secret) is not forwarded on the upgrade", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", o =>
                    {
                        o.SetRequestHeader("x-blocked-secret", "topsecret");
                        o.SetRequestHeader("X-Visible", "ok");
                    }, ct).ConfigureAwait(false))
                    {
                        NameValueCollection h = rig.Ws[0].LastUpgradeHeaders!;
                        Check.True(h.Get("x-blocked-secret") == null, "blocked header stripped");
                        Check.Equal("ok", h.Get("X-Visible"), "ordinary header forwarded");
                    }
                }),

                Rig(S, "SubprotocolNegotiated", "Sec-WebSocket-Protocol is forwarded and the origin's choice is honored by the client", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", o =>
                    {
                        o.AddSubProtocol("chat.v2");
                        o.AddSubProtocol("chat.v1");
                    }, ct).ConfigureAwait(false))
                    {
                        Check.Equal("chat.v2", ws.SubProtocol, "negotiated subprotocol");
                        Check.Contains(rig.Ws[0].LastUpgradeHeaders!.Get("Sec-WebSocket-Protocol") ?? "", "chat.v1", "offered subprotocols forwarded");
                    }
                }),

                Rig(S, "QueryStringPreserved", "The query string reaches the origin unchanged", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo?room=lobby&token=a%20b&empty=", null, ct).ConfigureAwait(false))
                    {
                        string path = rig.Ws[0].LastUpgradePath!;
                        Check.True(path.StartsWith("/ws/echo?", StringComparison.Ordinal), "path: " + path);
                        Check.Contains(path, "room=lobby", "room parameter");
                        Check.Contains(path, "token=a%20b", "encoded parameter preserved");
                        Check.Contains(path, "empty=", "empty parameter");
                    }
                }),

                Rig(S, "DeepCatchAllPath", "A multi-segment path under the catch-all reaches the origin unchanged", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/a/b/c/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal("/ws/a/b/c/echo", rig.Ws[0].LastUpgradePath, "origin path");
                        await SendTextAsync(ws, "deep", ct).ConfigureAwait(false);
                        Check.Equal("deep", (await ReceiveAsync(ws, ct).ConfigureAwait(false)).Text, "echo");
                    }
                }),

                Rig(S, "UrlRewriteApplied", "An endpoint URL rewrite (/ws-old/{room} -> /ws/rooms/{room}) applies to the upgrade, query kept", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws-old/lobby?x=1", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal("/ws/rooms/lobby?x=1", rig.Ws[0].LastUpgradePath, "rewritten origin path");
                        await SendTextAsync(ws, "rewritten", ct).ConfigureAwait(false);
                        Check.Equal("rewritten", (await ReceiveAsync(ws, ct).ConfigureAwait(false)).Text, "echo over rewritten route");
                    }
                }),

                Rig(S, "CaseInsensitiveUpgradeTokens", "Upgrade: WebSocket and Connection: keep-alive, Upgrade are recognized as an upgrade", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawRequestAsync(rig.Harness.ProxyPort,
                        "GET /ws/echo HTTP/1.1\r\nHost: 127.0.0.1\r\nUpgrade: WebSocket\r\nConnection: keep-alive, Upgrade\r\nSec-WebSocket-Key: " + WsKey + "\r\nSec-WebSocket-Version: 13\r\n\r\n", ct).ConfigureAwait(false))
                    {
                        Check.Equal(101, r.Status, "upgrade recognized");
                        Check.Equal(1, rig.Ws[0].UpgradeCount, "origin saw the upgrade");
                    }
                })
            });
        }

        private static TestSuiteDescriptor Failures()
        {
            const string S = "V6Int_WebSocket_Failures";
            return new TestSuiteDescriptor(S, "V6 WebSocket: rejection, timeouts, unreachable origins, idle timeout", new List<TestCaseDescriptor>
            {
                Rig(S, "OriginRejectsClientWebSocket", "An origin 403 makes ClientWebSocket.ConnectAsync fail with HttpStatusCode 403", 1, null, async (rig, ct) =>
                {
                    ClientWebSocket ws = new ClientWebSocket();
                    ws.Options.CollectHttpResponseDetails = true;
                    using (ws)
                    {
                        bool threw = false;
                        try
                        {
                            using (CancellationTokenSource cts = Timeout(ct))
                                await ws.ConnectAsync(new Uri(rig.WsUrl("/ws/reject")), cts.Token).ConfigureAwait(false);
                        }
                        catch (WebSocketException)
                        {
                            threw = true;
                        }
                        Check.True(threw, "connect failed");
                        Check.Equal(HttpStatusCode.Forbidden, ws.HttpStatusCode, "403 relayed");
                        Check.Equal(1, rig.Ws[0].UpgradeCount, "origin saw the upgrade attempt");
                    }
                }),

                Rig(S, "OriginRejectsRaw", "A raw client receives the origin's 403 status line, body, Content-Length, and x-sb-origin-id", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/reject", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(403, r.Status, "status");
                        Check.Equal(V6WebSocketOriginHost.RejectBody, r.Body, "body relayed");
                        Check.Equal(Encoding.UTF8.GetByteCount(V6WebSocketOriginHost.RejectBody).ToString(CultureInfo.InvariantCulture), r.Headers.Get("Content-Length"), "Content-Length relayed");
                        Check.Equal("ws-a", r.Headers.Get(Constants.OriginServerHeader), "x-sb-origin-id on the rejection");
                    }
                }),

                Rig(S, "OriginRejectsSplitBodyRaw", "An origin 403 whose Content-Length body arrives after the head is relayed completely", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/reject-split", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(403, r.Status, "status");
                        Check.Equal(V6WebSocketOriginHost.RejectBody, r.Body, "late body relayed");
                    }
                }),

                Rig(S, "OriginRejectsChunkedRaw", "An origin 403 with a chunked body sent after the head is relayed with its complete body", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/reject-chunked", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(403, r.Status, "status");
                        string body = await ReadToEndAsync(r, ct).ConfigureAwait(false);
                        Check.Contains(body, V6WebSocketOriginHost.RejectBody, "chunked body relayed");
                        Check.Contains(body, "\r\n0\r\n\r\n", "terminating chunk relayed");
                    }
                }),

                Rig(S, "OriginRejectsCloseDelimitedRaw", "An origin 403 with a close-delimited body (no Content-Length) sent after the head is relayed", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/reject-close", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(403, r.Status, "status");
                        Stopwatch sw = Stopwatch.StartNew();
                        string body = await ReadToEndAsync(r, ct).ConfigureAwait(false);
                        Check.Equal(V6WebSocketOriginHost.RejectBody, body, "close-delimited body relayed");
                        Check.True(sw.ElapsedMilliseconds < 4000, "proxy closed the client connection to delimit the body (" + sw.ElapsedMilliseconds + " ms)");
                    }
                }),

                Rig(S, "HandshakeTimeout504", "An origin that delays the handshake past ResponseHeadersTimeoutMs yields 504 quickly", 1,
                    (ep, s) => ep.Timeouts.ResponseHeadersTimeoutMs = 500,
                    async (rig, ct) =>
                    {
                        rig.Ws[0].HandshakeDelayMs = 8000;
                        Stopwatch sw = Stopwatch.StartNew();
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/slow", null, ct).ConfigureAwait(false))
                        {
                            sw.Stop();
                            Check.Equal(504, r.Status, "gateway timeout");
                            Check.True(sw.ElapsedMilliseconds < 6000, "timed out well before the origin answered (" + sw.ElapsedMilliseconds + " ms)");
                        }
                    }),

                Rig(S, "HandshakeTimeoutFromEndpointTimeout", "The legacy endpoint TimeoutMs also bounds the WebSocket handshake (504)", 1,
                    (ep, s) => ep.TimeoutMs = 700,
                    async (rig, ct) =>
                    {
                        rig.Ws[0].HandshakeDelayMs = 8000;
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/slow", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(504, r.Status, "gateway timeout");
                        }
                    }),

                Rig(S, "HandshakeTimeoutClientWebSocket", "ClientWebSocket sees 504 when the origin handshake times out", 1,
                    (ep, s) => ep.Timeouts.ResponseHeadersTimeoutMs = 500,
                    async (rig, ct) =>
                    {
                        rig.Ws[0].HandshakeDelayMs = 8000;
                        ClientWebSocket ws = new ClientWebSocket();
                        ws.Options.CollectHttpResponseDetails = true;
                        using (ws)
                        {
                            bool threw = false;
                            try
                            {
                                using (CancellationTokenSource cts = Timeout(ct))
                                    await ws.ConnectAsync(new Uri(rig.WsUrl("/ws/slow")), cts.Token).ConfigureAwait(false);
                            }
                            catch (WebSocketException)
                            {
                                threw = true;
                            }
                            Check.True(threw, "connect failed");
                            Check.Equal(HttpStatusCode.GatewayTimeout, ws.HttpStatusCode, "504");
                        }
                    }),

                Rig(S, "SlowHandshakeWithinTimeout", "A handshake delayed less than the timeout still upgrades", 1,
                    (ep, s) => ep.Timeouts.ResponseHeadersTimeoutMs = 5000,
                    async (rig, ct) =>
                    {
                        rig.Ws[0].HandshakeDelayMs = 300;
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/slow", null, ct).ConfigureAwait(false))
                        {
                            await SendTextAsync(ws, "late", ct).ConfigureAwait(false);
                            Check.Equal("late", (await ReceiveAsync(ws, ct).ConfigureAwait(false)).Text, "echo after slow handshake");
                        }
                    }),

                Rig(S, "UnreachableOrigin502", "An origin that refuses connections yields 502 BadGateway", 1, null, async (rig, ct) =>
                {
                    rig.Ws[0].Dispose();
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(502, r.Status, "bad gateway");
                    }
                }),

                Rig(S, "ConnectFailureFailsOver", "With MaxRetries=1, a refused connection fails over to the other origin", 2,
                    (ep, s) =>
                    {
                        ep.MaxRetries = 1;
                        foreach (OriginServer o in s.Origins) o.MaxFailures = 0;
                    },
                    async (rig, ct) =>
                    {
                        rig.Ws[0].Dispose();
                        for (int i = 0; i < 4; i++)
                        {
                            using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                            {
                                Check.Equal(101, r.Status, "upgrade " + i + " succeeded");
                                Check.Equal("ws-b", r.Headers.Get(Constants.OriginServerHeader), "served by the live origin");
                            }
                        }
                    }),

                Rig(S, "IdleTimeoutClosesTunnel", "Timeouts.IdleTimeoutMs closes a tunnel with no traffic", 1,
                    (ep, s) => ep.Timeouts.IdleTimeoutMs = 600,
                    async (rig, ct) =>
                    {
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Stopwatch sw = Stopwatch.StartNew();
                            bool ended = false;
                            try
                            {
                                WsMessage m = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                                ended = m.Type == WebSocketMessageType.Close;
                            }
                            catch (WebSocketException)
                            {
                                ended = true;
                            }
                            sw.Stop();
                            Check.True(ended, "tunnel ended");
                            Check.True(sw.ElapsedMilliseconds >= 400, "not before the idle period (" + sw.ElapsedMilliseconds + " ms)");
                            Check.True(sw.ElapsedMilliseconds < 8000, "soon after the idle period (" + sw.ElapsedMilliseconds + " ms)");
                        }
                        await WaitUntilAsync(() => rig.Ws[0].ConnectionsEnded == 1, "origin side of the tunnel closed").ConfigureAwait(false);
                    }),

                Rig(S, "ActivityKeepsTunnelAlive", "Traffic more often than the idle timeout keeps the tunnel open", 1,
                    (ep, s) => ep.Timeouts.IdleTimeoutMs = 1000,
                    async (rig, ct) =>
                    {
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            for (int i = 0; i < 12; i++)
                            {
                                await Task.Delay(200, ct).ConfigureAwait(false);
                                await SendTextAsync(ws, "tick" + i, ct).ConfigureAwait(false);
                                Check.Equal("tick" + i, (await ReceiveAsync(ws, ct).ConfigureAwait(false)).Text, "tick " + i);
                            }
                            Check.Equal(WebSocketState.Open, ws.State, "still open after 2.4 s of activity");
                        }
                    }),

                Rig(S, "NoIdleTimeoutByDefault", "With no idle timeout, an idle tunnel stays open", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Task.Delay(1500, ct).ConfigureAwait(false);
                        await SendTextAsync(ws, "after-idle", ct).ConfigureAwait(false);
                        Check.Equal("after-idle", (await ReceiveAsync(ws, ct).ConfigureAwait(false)).Text, "echo after idle period");
                    }
                }),

                Rig(S, "OriginDropClosesClient", "When the origin drops the connection the client's receive ends", 1, null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Task<WsMessage> pending = ReceiveAsync(ws, ct);
                        rig.Ws[0].Dispose();
                        bool ended = false;
                        try
                        {
                            WsMessage m = await pending.ConfigureAwait(false);
                            ended = m.Type == WebSocketMessageType.Close;
                        }
                        catch (WebSocketException)
                        {
                            ended = true;
                        }
                        Check.True(ended, "client observed the drop");
                    }
                })
            });
        }

        private static TestSuiteDescriptor Policies()
        {
            const string S = "V6Int_WebSocket_Policies";
            return new TestSuiteDescriptor(S, "V6 WebSocket: policies enforced before the upgrade and origin selection", new List<TestCaseDescriptor>
            {
                Rig(S, "IpFilterDeny403", "IpFilter Deny 127.0.0.0/8 rejects the upgrade with 403 before reaching the origin", 1,
                    (ep, s) => ep.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "127.0.0.0/8" } },
                    async (rig, ct) =>
                    {
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(403, r.Status, "forbidden");
                            Check.Equal(0, rig.Ws[0].UpgradeCount, "origin not contacted");
                        }
                    }),

                Rig(S, "IpFilterAllowOther403", "IpFilter Allow 10.0.0.0/8 rejects a loopback client", 1,
                    (ep, s) => ep.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Allow, Cidrs = new List<string> { "10.0.0.0/8" } },
                    async (rig, ct) =>
                    {
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(403, r.Status, "forbidden");
                            Check.Equal(0, rig.Ws[0].UpgradeCount, "origin not contacted");
                        }
                    }),

                Rig(S, "IpFilterAllowLoopback", "IpFilter Allow 127.0.0.1/32 admits the upgrade", 1,
                    (ep, s) => ep.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Allow, Cidrs = new List<string> { "127.0.0.1/32" } },
                    async (rig, ct) =>
                    {
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(WebSocketState.Open, ws.State, "upgraded");
                        }
                    }),

                Rig(S, "MaintenanceBlocksUpgrade", "Maintenance mode answers the upgrade with 503 and Retry-After", 1,
                    (ep, s) => ep.Maintenance = new MaintenancePolicy { Enabled = true, RetryAfterSeconds = 30 },
                    async (rig, ct) =>
                    {
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(503, r.Status, "maintenance");
                            Check.Equal("30", r.Headers.Get("Retry-After"), "Retry-After");
                            Check.Equal(0, rig.Ws[0].UpgradeCount, "origin not contacted");
                        }
                    }),

                Rig(S, "ApiKeyMissing401", "API-key auth: an upgrade without a key gets 401 and never reaches the origin", 1, ApiKeyConfig, async (rig, ct) =>
                {
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/wsauth/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(401, r.Status, "unauthorized");
                        Check.Equal(0, rig.Ws[0].UpgradeCount, "origin not contacted");
                    }
                }),

                Rig(S, "ApiKeyWrong401", "API-key auth: a wrong key gets 401", 1, ApiKeyConfig, async (rig, ct) =>
                {
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/wsauth/echo", new string[] { "x-api-key: nope" }, ct).ConfigureAwait(false))
                    {
                        Check.Equal(401, r.Status, "unauthorized");
                        Check.Equal(0, rig.Ws[0].UpgradeCount, "origin not contacted");
                    }
                }),

                Rig(S, "ApiKeyHeaderValid", "API-key auth: a valid header key upgrades and the key is stripped from the forwarded upgrade", 1, ApiKeyConfig, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/wsauth/echo", o => o.SetRequestHeader("x-api-key", "ws-secret-key"), ct).ConfigureAwait(false))
                    {
                        await SendTextAsync(ws, "authed", ct).ConfigureAwait(false);
                        Check.Equal("authed", (await ReceiveAsync(ws, ct).ConfigureAwait(false)).Text, "echo");
                        Check.True(rig.Ws[0].LastUpgradeHeaders!.Get("x-api-key") == null, "key stripped from the upgrade");
                    }
                }),

                Rig(S, "ApiKeyQueryValid", "API-key auth: a valid query key upgrades and is stripped from the origin's query string", 1, ApiKeyConfig, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/wsauth/echo?api_key=ws-secret-key&room=7", null, ct).ConfigureAwait(false))
                    {
                        string path = rig.Ws[0].LastUpgradePath!;
                        Check.False(path.Contains("api_key", StringComparison.Ordinal), "key stripped from query: " + path);
                        Check.Contains(path, "room=7", "other parameters kept");
                    }
                }),

                Rig(S, "CallbackAuthRequired", "Callback auth on an authenticated route: no Authorization gets 401, with Authorization upgrades", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/wsauth/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(401, r.Status, "unauthorized without Authorization");
                    }
                    Check.Equal(0, rig.Ws[0].UpgradeCount, "origin not contacted");
                    using (ClientWebSocket ws = await rig.ConnectAsync("/wsauth/echo", o => o.SetRequestHeader("Authorization", "Bearer anything"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(WebSocketState.Open, ws.State, "upgraded with Authorization");
                    }
                }),

                Rig(S, "RateLimit429", "Rate limit (2 per window) admits two upgrades and answers the third with 429 + Retry-After", 1,
                    (ep, s) => ep.RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 2, WindowSeconds = 60, IncludeHeaders = true },
                    async (rig, ct) =>
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            using (RawResponse ok = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                            {
                                Check.Equal(101, ok.Status, "upgrade " + i + " admitted");
                            }
                        }
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(429, r.Status, "rate limited");
                            Check.True(!String.IsNullOrEmpty(r.Headers.Get("Retry-After")), "Retry-After present");
                            Check.Equal("2", r.Headers.Get("RateLimit-Limit"), "RateLimit-Limit");
                        }
                        Check.Equal(2, rig.Ws[0].UpgradeCount, "origin saw only the admitted upgrades");
                    }),

                Rig(S, "RoundRobinAcrossOrigins", "Round-robin spreads upgrades across both WebSocket origins", 2, null, async (rig, ct) =>
                {
                    HashSet<string> seen = new HashSet<string>();
                    for (int i = 0; i < 6; i++)
                    {
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(101, r.Status, "upgrade " + i);
                            seen.Add(r.Headers.Get(Constants.OriginServerHeader) ?? "");
                        }
                    }
                    Check.True(seen.Contains("ws-a") && seen.Contains("ws-b"), "both origins used: " + String.Join(",", seen));
                    Check.Equal(6, rig.Ws[0].UpgradeCount + rig.Ws[1].UpgradeCount, "total upgrades");
                }),

                Rig(S, "PinningRuleRoutesUpgrade", "A pinning rule (X-Tenant: gold -> ws-b) routes every matching upgrade to the pinned origin", 2,
                    (ep, s) => ep.PinningRules.Add(new PinningRule { KeySource = RequestKeySourceEnum.Header, KeyName = "X-Tenant", Values = new List<string> { "gold" }, Origin = "ws-b" }),
                    async (rig, ct) =>
                    {
                        for (int i = 0; i < 6; i++)
                        {
                            using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", o => o.SetRequestHeader("X-Tenant", "gold"), ct).ConfigureAwait(false))
                            {
                                Check.Equal("ws-b", Header(ws, Constants.OriginServerHeader), "pinned origin " + i);
                                await SendTextAsync(ws, "whoami", ct).ConfigureAwait(false);
                                Check.Equal("ws-b", (await ReceiveAsync(ws, ct).ConfigureAwait(false)).Text, "tunnel connected to the pinned origin");
                            }
                        }
                        Check.Equal(0, rig.Ws[0].UpgradeCount, "unpinned origin never used");
                    }),

                Rig(S, "PinningRejectUnavailable503", "A Reject pinning rule whose origin is down answers the upgrade with 503", 2,
                    (ep, s) => ep.PinningRules.Add(new PinningRule { KeySource = RequestKeySourceEnum.Header, KeyName = "X-Tenant", Values = new List<string> { "gold" }, Origin = "ws-b", Fallback = PinningFallbackEnum.Reject }),
                    async (rig, ct) =>
                    {
                        rig.Ws[1].Dispose();
                        OriginServer b = rig.Harness.Settings.Origins.First(o => o.Identifier == "ws-b");
                        await WaitUntilAsync(() => !b.Healthy, "ws-b marked unhealthy", 20000).ConfigureAwait(false);
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", new string[] { "X-Tenant: gold" }, ct).ConfigureAwait(false))
                        {
                            Check.Equal(503, r.Status, "service unavailable");
                        }
                        using (RawResponse other = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", new string[] { "X-Tenant: silver" }, ct).ConfigureAwait(false))
                        {
                            Check.Equal(101, other.Status, "unpinned traffic still served");
                            Check.Equal("ws-a", other.Headers.Get(Constants.OriginServerHeader), "by the healthy origin");
                        }
                    }),

                Rig(S, "CookieAffinityIssuedAndHonored", "Cookie affinity: the 101 sets the cookie (no Secure over http), and later upgrades with it stick and are not re-issued", 2,
                    (ep, s) => ep.Affinity.Cookie = new AffinityCookieSettings { Enabled = true, Name = "sb-ws" },
                    async (rig, ct) =>
                    {
                        string cookie;
                        string first;
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(101, r.Status, "first upgrade");
                            first = r.Headers.Get(Constants.OriginServerHeader)!;
                            string? setCookie = r.Headers.Get("Set-Cookie");
                            Check.True(setCookie != null && setCookie.StartsWith("sb-ws=", StringComparison.Ordinal), "Set-Cookie on 101: " + setCookie);
                            Check.Contains(setCookie!, "HttpOnly", "HttpOnly");
                            Check.Contains(setCookie!, "SameSite=Lax", "SameSite default");
                            Check.False(setCookie!.Contains("Secure", StringComparison.Ordinal), "no Secure over http");
                            cookie = setCookie.Split(';')[0];
                        }
                        for (int i = 0; i < 6; i++)
                        {
                            using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", new string[] { "Cookie: " + cookie }, ct).ConfigureAwait(false))
                            {
                                Check.Equal(101, r.Status, "upgrade " + i);
                                Check.Equal(first, r.Headers.Get(Constants.OriginServerHeader), "sticky origin " + i);
                                Check.True(r.Headers.Get("Set-Cookie") == null, "cookie not re-issued " + i);
                            }
                        }
                    }),

                Rig(S, "CookieAffinityTamperedIgnored", "A forged affinity cookie is ignored and a fresh cookie is issued", 2,
                    (ep, s) => ep.Affinity.Cookie = new AffinityCookieSettings { Enabled = true, Name = "sb-ws" },
                    async (rig, ct) =>
                    {
                        using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", new string[] { "Cookie: sb-ws=forged.value" }, ct).ConfigureAwait(false))
                        {
                            Check.Equal(101, r.Status, "upgrade");
                            Check.True((r.Headers.Get("Set-Cookie") ?? "").StartsWith("sb-ws=", StringComparison.Ordinal), "fresh cookie issued");
                        }
                    }),

                Rig(S, "HeaderKeyedAffinity", "Sticky sessions with header-keyed affinity (X-User) map each user to a stable origin across upgrades", 2,
                    (ep, s) =>
                    {
                        ep.StickySessionEnabled = true;
                        ep.Affinity.KeySource = RequestKeySourceEnum.Header;
                        ep.Affinity.KeyName = "X-User";
                    },
                    async (rig, ct) =>
                    {
                        foreach (string user in new string[] { "alice", "bob", "carol", "dave" })
                        {
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < 5; i++)
                            {
                                using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/echo", new string[] { "X-User: " + user }, ct).ConfigureAwait(false))
                                {
                                    Check.Equal(101, r.Status, "upgrade for " + user);
                                    seen.Add(r.Headers.Get(Constants.OriginServerHeader) ?? "");
                                }
                            }
                            Check.Equal(1, seen.Count, "user " + user + " always on one origin");
                        }
                    })
            });
        }

        private static TestSuiteDescriptor Coexistence()
        {
            const string S = "V6Int_WebSocket_Coexistence";
            return new TestSuiteDescriptor(S, "V6 WebSocket: coexistence with HTTP traffic, accounting, telemetry", new List<TestCaseDescriptor>
            {
                Rig(S, "HttpWorksWhileSocketsOpen", "Ordinary HTTP requests succeed on other connections while 5 sockets are open", 1, null, async (rig, ct) =>
                {
                    List<ClientWebSocket> sockets = new List<ClientWebSocket>();
                    try
                    {
                        for (int i = 0; i < 5; i++) sockets.Add(await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false));
                        using (HttpClient http = new HttpClient())
                        {
                            for (int i = 0; i < 10; i++)
                            {
                                using (HttpResponseMessage resp = await http.GetAsync(rig.Harness.Url("/api/users"), ct).ConfigureAwait(false))
                                {
                                    Check.Equal(200, (int)resp.StatusCode, "HTTP request " + i);
                                }
                            }
                        }
                        for (int i = 0; i < sockets.Count; i++)
                        {
                            await SendTextAsync(sockets[i], "still-" + i, ct).ConfigureAwait(false);
                            Check.Equal("still-" + i, (await ReceiveAsync(sockets[i], ct).ConfigureAwait(false)).Text, "socket " + i + " still works");
                        }
                    }
                    finally
                    {
                        foreach (ClientWebSocket ws in sockets) ws.Dispose();
                    }
                }),

                Rig(S, "PlainGetOnWsRouteProxied", "A plain GET (no upgrade) on the WebSocket route is proxied as normal HTTP", 1, null, async (rig, ct) =>
                {
                    using (HttpClient http = new HttpClient())
                    using (HttpResponseMessage resp = await http.GetAsync(rig.Harness.Url("/ws/echo"), ct).ConfigureAwait(false))
                    {
                        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(404, (int)resp.StatusCode, "origin's plain-HTTP answer relayed");
                        Check.Contains(body, "not a websocket request", "origin body");
                        Check.Equal(1, rig.Ws[0].PlainCount, "origin saw a plain request");
                        Check.Equal(0, rig.Ws[0].UpgradeCount, "no upgrade");
                    }
                }),

                Rig(S, "UpgradeWithoutConnectionTokenNotTunneled", "Upgrade: websocket without Connection: upgrade is not tunneled", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawRequestAsync(rig.Harness.ProxyPort,
                        "GET /ws/echo HTTP/1.1\r\nHost: 127.0.0.1\r\nUpgrade: websocket\r\nConnection: keep-alive\r\nSec-WebSocket-Key: " + WsKey + "\r\nSec-WebSocket-Version: 13\r\n\r\n", ct).ConfigureAwait(false))
                    {
                        Check.True(r.Status != 101, "not switched (status " + r.Status + ")");
                        Check.Equal(0, rig.Ws[0].UpgradeCount, "origin saw no upgrade");
                    }
                }),

                Rig(S, "PostWithUpgradeHeadersNotTunneled", "A POST carrying upgrade headers is never tunneled", 1, null, async (rig, ct) =>
                {
                    using (RawResponse r = await RawRequestAsync(rig.Harness.ProxyPort,
                        "POST /ws/echo HTTP/1.1\r\nHost: 127.0.0.1\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: " + WsKey + "\r\nSec-WebSocket-Version: 13\r\nContent-Length: 0\r\n\r\n", ct).ConfigureAwait(false))
                    {
                        Check.True(r.Status != 101, "not switched (status " + r.Status + ")");
                        Check.Equal(0, rig.Ws[0].UpgradeCount, "origin saw no upgrade");
                    }
                }),

                Rig(S, "ActiveRequestsAccounting", "An open tunnel counts as one active request on its origin and is released on close", 1, null, async (rig, ct) =>
                {
                    OriginServer origin = rig.Harness.Settings.Origins.First(o => o.Identifier == "ws-a");
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await WaitUntilAsync(() => Volatile.Read(ref origin.ActiveRequests) == 1, "one active request while open").ConfigureAwait(false);
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", ct).ConfigureAwait(false);
                    }
                    await WaitUntilAsync(() => Volatile.Read(ref origin.ActiveRequests) == 0, "released after close").ConfigureAwait(false);
                }),

                Rig(S, "TelemetryRecorded", "WebSocket telemetry: connections_total, active (back to 0), and bytes in both directions", 1, null, async (rig, ct) =>
                {
                    ConcurrentDictionary<string, long> totals = new ConcurrentDictionary<string, long>();
                    using (MeterListener listener = new MeterListener())
                    {
                        listener.InstrumentPublished = (inst, l) =>
                        {
                            if (inst.Meter.Name == SwitchboardTelemetryName() && inst.Name.StartsWith("switchboard_websocket_", StringComparison.Ordinal))
                                l.EnableMeasurementEvents(inst);
                        };
                        listener.SetMeasurementEventCallback<long>((inst, value, tags, state) =>
                        {
                            string? endpoint = null;
                            string? direction = null;
                            foreach (KeyValuePair<string, object?> t in tags)
                            {
                                if (t.Key == "endpoint") endpoint = t.Value as string;
                                if (t.Key == "direction") direction = t.Value as string;
                            }
                            if (endpoint != rig.EndpointId) return;
                            string key = inst.Name + (direction != null ? ":" + direction : "");
                            totals.AddOrUpdate(key, value, (k, v) => v + value);
                        });
                        listener.Start();

                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            await SendTextAsync(ws, "telemetry", ct).ConfigureAwait(false);
                            await ReceiveAsync(ws, ct).ConfigureAwait(false);
                            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct).ConfigureAwait(false);
                        }

                        await WaitUntilAsync(() => totals.ContainsKey("switchboard_websocket_bytes_total:client_to_origin"), "bytes recorded after the tunnel ends").ConfigureAwait(false);
                        Check.Equal(1L, totals.GetValueOrDefault("switchboard_websocket_connections_total"), "one connection");
                        await WaitUntilAsync(() => totals.GetValueOrDefault("switchboard_websocket_connections_active", -1) == 0, "active back to zero").ConfigureAwait(false);
                        Check.True(totals.GetValueOrDefault("switchboard_websocket_bytes_total:client_to_origin") > 0, "client_to_origin bytes");
                        Check.True(totals.GetValueOrDefault("switchboard_websocket_bytes_total:origin_to_client") > 0, "origin_to_client bytes");
                    }
                }),

                Rig(S, "RejectedUpgradeTelemetryBalanced", "A rejected (403) upgrade leaves the active-connection gauge balanced", 1, null, async (rig, ct) =>
                {
                    long active = 0;
                    using (MeterListener listener = new MeterListener())
                    {
                        listener.InstrumentPublished = (inst, l) =>
                        {
                            if (inst.Meter.Name == SwitchboardTelemetryName() && inst.Name == "switchboard_websocket_connections_active") l.EnableMeasurementEvents(inst);
                        };
                        listener.SetMeasurementEventCallback<long>((inst, value, tags, state) =>
                        {
                            foreach (KeyValuePair<string, object?> t in tags)
                                if (t.Key == "endpoint" && (t.Value as string) == rig.EndpointId) Interlocked.Add(ref active, value);
                        });
                        listener.Start();
                        for (int i = 0; i < 3; i++)
                        {
                            using (RawResponse r = await RawUpgradeAsync(rig.Harness.ProxyPort, "/ws/reject", null, ct).ConfigureAwait(false))
                                Check.Equal(403, r.Status, "rejected " + i);
                        }
                        await Task.Delay(200, ct).ConfigureAwait(false);
                        Check.Equal(0L, Interlocked.Read(ref active), "active gauge balanced");
                    }
                }),

                Rig(S, "RequestHistoryCapturesUpgrade", "Request history records the WebSocket upgrade with status 101", 1,
                    (ep, s) => s.RequestHistory.Enable = true,
                    async (rig, ct) =>
                    {
                        ConcurrentQueue<Switchboard.Core.Models.RequestHistory> captured = new ConcurrentQueue<Switchboard.Core.Models.RequestHistory>();
                        Switchboard.Core.Services.RequestHistoryCaptureService svc = HistoryService(rig.Harness.Daemon!);
                        svc.RequestCaptured += (sender, h) => captured.Enqueue(h);
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct).ConfigureAwait(false);
                        }
                        await WaitUntilAsync(() => captured.Any(h => h.StatusCode == 101), "history entry with status 101").ConfigureAwait(false);
                    })
            });
        }

        #endregion

        #region Rig

        /// <summary>
        /// A running proxy with one HTTP origin (the stock "test-endpoint") plus WebSocket origins bound to a
        /// dedicated endpoint.
        /// </summary>
        private sealed class WsRig : IDisposable
        {
            public ProxyHarness Harness = null!;
            public List<V6WebSocketOriginHost> Ws = new List<V6WebSocketOriginHost>();
            public string EndpointId = "";

            public string WsUrl(string path)
            {
                return "ws://127.0.0.1:" + Harness.ProxyPort + path;
            }

            public async Task<ClientWebSocket> ConnectAsync(string path, Action<ClientWebSocketOptions>? options, CancellationToken ct)
            {
                ClientWebSocket ws = new ClientWebSocket();
                ws.Options.CollectHttpResponseDetails = true;
                options?.Invoke(ws.Options);
                try
                {
                    using (CancellationTokenSource cts = Timeout(ct))
                        await ws.ConnectAsync(new Uri(WsUrl(path)), cts.Token).ConfigureAwait(false);
                    return ws;
                }
                catch
                {
                    ws.Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                Harness?.Dispose();
                foreach (V6WebSocketOriginHost o in Ws) o.Dispose();
            }
        }

        private static TestCaseDescriptor Rig(string suiteId, string caseId, string displayName, int wsOrigins,
            Action<ApiEndpoint, SwitchboardSettings>? configure, Func<WsRig, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                WsRig rig = new WsRig();
                try
                {
                    rig.EndpointId = "ws-ep-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    string[] names = new string[] { "ws-a", "ws-b", "ws-c" };
                    for (int i = 0; i < wsOrigins; i++)
                    {
                        V6WebSocketOriginHost host = new V6WebSocketOriginHost(names[i]);
                        host.Start();
                        rig.Ws.Add(host);
                    }

                    rig.Harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        ApiEndpoint ep = BuildEndpoint(rig.EndpointId, rig.Ws);
                        foreach (V6WebSocketOriginHost host in rig.Ws) settings.Origins.Add(BuildOrigin(host));
                        settings.Endpoints.Add(ep);
                        configure?.Invoke(ep, settings);
                    });
                    await rig.Harness.StartAsync(ct).ConfigureAwait(false);
                    await body(rig, ct).ConfigureAwait(false);
                }
                finally
                {
                    rig.Dispose();
                }
            });
        }

        /// <summary>
        /// Build the WebSocket endpoint: unauthenticated GET <c>/ws/{*rest}</c> and <c>/ws-old/{room}</c> (rewritten
        /// to <c>/ws/rooms/{room}</c>), authenticated GET <c>/wsauth/{*rest}</c>.
        /// </summary>
        internal static ApiEndpoint BuildEndpoint(string id, IEnumerable<V6WebSocketOriginHost> origins)
        {
            return new ApiEndpoint
            {
                Identifier = id,
                Name = id,
                LoadBalancing = LoadBalancingMode.RoundRobin,
                TimeoutMs = 30000,
                MaxRequestBodySize = 10485760,
                Unauthenticated = new ApiEndpointGroup
                {
                    ParameterizedUrls = new Dictionary<string, List<string>>
                    {
                        { "GET", new List<string> { "/ws/{*rest}", "/ws-old/{room}" } }
                    }
                },
                Authenticated = new ApiEndpointGroup
                {
                    ParameterizedUrls = new Dictionary<string, List<string>>
                    {
                        { "GET", new List<string> { "/wsauth/{*rest}" } }
                    }
                },
                RewriteUrls = new Dictionary<string, Dictionary<string, string>>
                {
                    { "GET", new Dictionary<string, string> { { "/ws-old/{room}", "/ws/rooms/{room}" } } }
                },
                OriginServers = origins.Select(o => o.Name).ToList()
            };
        }

        /// <summary>
        /// Build an origin definition for a WebSocket origin host.
        /// </summary>
        internal static OriginServer BuildOrigin(V6WebSocketOriginHost host)
        {
            return new OriginServer
            {
                Identifier = host.Name,
                Name = host.Name,
                Hostname = "127.0.0.1",
                Port = host.Port,
                Ssl = false,
                HealthCheckIntervalMs = 1000,
                UnhealthyThreshold = 2,
                HealthyThreshold = 2,
                MaxParallelRequests = 100,
                RateLimitRequestsThreshold = 1000
            };
        }

        private static void ApiKeyConfig(ApiEndpoint ep, SwitchboardSettings s)
        {
            ep.Authentication.ApiKey = new ApiKeyAuthSettings
            {
                Enabled = true,
                QueryParameter = "api_key",
                UseCredentialStore = false,
                Keys = new List<StaticApiKey> { new StaticApiKey("ws-client", "ws-secret-key") }
            };
        }

        private static string SwitchboardTelemetryName()
        {
            return Switchboard.Core.Telemetry.SwitchboardTelemetry.Meter.Name;
        }

        private static Switchboard.Core.Services.RequestHistoryCaptureService HistoryService(SwitchboardDaemon daemon)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Switchboard.Core.Services.RequestHistoryCaptureService? svc = field?.GetValue(daemon) as Switchboard.Core.Services.RequestHistoryCaptureService;
            if (svc == null) throw new InvalidOperationException("Request history service not running.");
            return svc;
        }

        #endregion

        #region Client-Helpers

        internal sealed class WsMessage
        {
            public WebSocketMessageType Type;
            public byte[] Data = new byte[0];

            public string Text
            {
                get { return Encoding.UTF8.GetString(Data); }
            }
        }

        internal static CancellationTokenSource Timeout(CancellationToken ct)
        {
            CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_IoTimeout);
            return cts;
        }

        internal static async Task SendTextAsync(ClientWebSocket ws, string text, CancellationToken ct)
        {
            using (CancellationTokenSource cts = Timeout(ct))
                await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)), WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);
        }

        internal static async Task<WsMessage> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
        {
            using (CancellationTokenSource cts = Timeout(ct))
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buffer = new byte[65536];
                while (true)
                {
                    WebSocketReceiveResult r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close) return new WsMessage { Type = WebSocketMessageType.Close };
                    ms.Write(buffer, 0, r.Count);
                    if (r.EndOfMessage) return new WsMessage { Type = r.MessageType, Data = ms.ToArray() };
                }
            }
        }

        internal static string? Header(ClientWebSocket ws, string name)
        {
            if (ws.HttpResponseHeaders == null) return null;
            foreach (KeyValuePair<string, IEnumerable<string>> kvp in ws.HttpResponseHeaders)
                if (String.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase)) return String.Join(",", kvp.Value);
            return null;
        }

        internal static byte[] Pattern(int size, int seed)
        {
            byte[] data = new byte[size];
            for (int i = 0; i < size; i++) data[i] = (byte)((i * 31 + seed) & 0xFF);
            return data;
        }

        internal static async Task WaitUntilAsync(Func<bool> condition, string label, int timeoutMs = 10000)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.ElapsedMilliseconds > timeoutMs) throw new Exception("Timed out waiting for: " + label);
                await Task.Delay(25).ConfigureAwait(false);
            }
        }

        #endregion

        #region Raw-Helpers

        /// <summary>
        /// A raw HTTP response read from a TCP (or TLS) connection. For a 101 the connection stays open and
        /// <see cref="Stream"/> carries the tunnel; leftover bytes read past the head are kept in <see cref="Pending"/>.
        /// </summary>
        internal sealed class RawResponse : IDisposable
        {
            public int Status;
            public string StatusLine = "";
            public NameValueCollection Headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            public string Body = "";
            public Stream? Stream;
            public TcpClient? Client;
            public MemoryStream Pending = new MemoryStream();

            public void Dispose()
            {
                try { Stream?.Dispose(); } catch (Exception) { }
                try { Client?.Dispose(); } catch (Exception) { }
            }
        }

        internal sealed class RawFrame
        {
            public int Opcode;
            public bool Fin;
            public byte[] Payload = new byte[0];
        }

        internal static Task<RawResponse> RawUpgradeAsync(int port, string target, string[]? extraHeaders, CancellationToken ct)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("GET ").Append(target).Append(" HTTP/1.1\r\n");
            sb.Append("Host: 127.0.0.1:").Append(port.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("Upgrade: websocket\r\nConnection: Upgrade\r\n");
            sb.Append("Sec-WebSocket-Key: ").Append(WsKey).Append("\r\n");
            sb.Append("Sec-WebSocket-Version: 13\r\n");
            if (extraHeaders != null) foreach (string h in extraHeaders) sb.Append(h).Append("\r\n");
            sb.Append("\r\n");
            return RawRequestAsync(port, sb.ToString(), ct);
        }

        internal static async Task<RawResponse> RawRequestAsync(int port, string request, CancellationToken ct, Func<Stream, Task<Stream>>? wrap = null)
        {
            RawResponse ret = new RawResponse();
            TcpClient client = new TcpClient { NoDelay = true };
            ret.Client = client;
            try
            {
                using (CancellationTokenSource cts = Timeout(ct))
                {
                    await client.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false);
                    Stream stream = client.GetStream();
                    if (wrap != null) stream = await wrap(stream).ConfigureAwait(false);
                    ret.Stream = stream;
                    byte[] req = Encoding.ASCII.GetBytes(request);
                    await stream.WriteAsync(req, 0, req.Length, cts.Token).ConfigureAwait(false);
                    await stream.FlushAsync(cts.Token).ConfigureAwait(false);

                    MemoryStream head = new MemoryStream();
                    byte[] buf = new byte[8192];
                    int headEnd = -1;
                    while (headEnd < 0)
                    {
                        int n = await stream.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false);
                        if (n <= 0) break;
                        head.Write(buf, 0, n);
                        byte[] all = head.GetBuffer();
                        for (int i = 3; i < head.Length; i++)
                        {
                            if (all[i - 3] == '\r' && all[i - 2] == '\n' && all[i - 1] == '\r' && all[i] == '\n') { headEnd = i + 1; break; }
                        }
                    }
                    if (headEnd < 0) throw new IOException("Connection closed before a response head was received (" + head.Length + " bytes).");

                    byte[] bytes = head.ToArray();
                    string text = Encoding.ASCII.GetString(bytes, 0, headEnd);
                    string[] lines = text.Split("\r\n");
                    ret.StatusLine = lines[0];
                    string[] parts = lines[0].Split(' ');
                    ret.Status = parts.Length > 1 ? Int32.Parse(parts[1], CultureInfo.InvariantCulture) : 0;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon <= 0) continue;
                        ret.Headers.Add(lines[i].Substring(0, colon).Trim(), lines[i].Substring(colon + 1).Trim());
                    }
                    ret.Pending.Write(bytes, headEnd, bytes.Length - headEnd);

                    if (ret.Status != 101)
                    {
                        long length = -1;
                        if (Int64.TryParse(ret.Headers.Get("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out long cl)) length = cl;
                        if (length >= 0)
                        {
                            while (ret.Pending.Length < length)
                            {
                                int n = await stream.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false);
                                if (n <= 0) break;
                                ret.Pending.Write(buf, 0, n);
                            }
                            ret.Body = Encoding.UTF8.GetString(ret.Pending.GetBuffer(), 0, (int)Math.Min(length, ret.Pending.Length));
                        }
                    }
                }
                return ret;
            }
            catch
            {
                ret.Dispose();
                throw;
            }
        }

        internal static async Task<string> ReadToEndAsync(RawResponse r, CancellationToken ct)
        {
            MemoryStream all = new MemoryStream();
            r.Pending.Position = 0;
            r.Pending.CopyTo(all);
            byte[] buf = new byte[8192];
            using (CancellationTokenSource cts = Timeout(ct))
            {
                cts.CancelAfter(5000);
                try
                {
                    while (true)
                    {
                        int n = await r.Stream!.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false);
                        if (n <= 0) break;
                        all.Write(buf, 0, n);
                    }
                }
                catch (OperationCanceledException)
                {
                    // the server kept the connection open; return what arrived
                }
                catch (IOException)
                {
                }
            }
            return Encoding.UTF8.GetString(all.ToArray());
        }

        internal static byte[] BuildMaskedFrame(int opcode, byte[] payload)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                ms.WriteByte((byte)(0x80 | opcode));
                if (payload.Length < 126) ms.WriteByte((byte)(0x80 | payload.Length));
                else
                {
                    ms.WriteByte(0x80 | 126);
                    ms.WriteByte((byte)(payload.Length >> 8));
                    ms.WriteByte((byte)(payload.Length & 0xFF));
                }
                byte[] mask = new byte[] { 0x11, 0x22, 0x33, 0x44 };
                ms.Write(mask, 0, 4);
                for (int i = 0; i < payload.Length; i++) ms.WriteByte((byte)(payload[i] ^ mask[i % 4]));
                return ms.ToArray();
            }
        }

        internal static async Task WriteMaskedFrameAsync(Stream stream, int opcode, byte[] payload, CancellationToken ct)
        {
            byte[] frame = BuildMaskedFrame(opcode, payload);
            await stream.WriteAsync(frame, 0, frame.Length, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        internal static async Task<RawFrame> ReadFrameAsync(RawResponse r, CancellationToken ct)
        {
            byte[] h = await ReadExactAsync(r, 2, ct).ConfigureAwait(false);
            RawFrame f = new RawFrame { Fin = (h[0] & 0x80) != 0, Opcode = h[0] & 0x0F };
            long len = h[1] & 0x7F;
            if (len == 126)
            {
                byte[] e = await ReadExactAsync(r, 2, ct).ConfigureAwait(false);
                len = (e[0] << 8) | e[1];
            }
            else if (len == 127)
            {
                byte[] e = await ReadExactAsync(r, 8, ct).ConfigureAwait(false);
                len = 0;
                for (int i = 0; i < 8; i++) len = (len << 8) | e[i];
            }
            f.Payload = await ReadExactAsync(r, (int)len, ct).ConfigureAwait(false);
            return f;
        }

        private static async Task<byte[]> ReadExactAsync(RawResponse r, int count, CancellationToken ct)
        {
            byte[] ret = new byte[count];
            int got = 0;
            if (r.Pending.Length > 0)
            {
                byte[] pending = r.Pending.ToArray();
                int take = Math.Min(count, pending.Length);
                Buffer.BlockCopy(pending, 0, ret, 0, take);
                got = take;
                r.Pending = new MemoryStream();
                r.Pending.Write(pending, take, pending.Length - take);
            }
            using (CancellationTokenSource cts = Timeout(ct))
            {
                while (got < count)
                {
                    int n = await r.Stream!.ReadAsync(ret, got, count - got, cts.Token).ConfigureAwait(false);
                    if (n <= 0) throw new IOException("Connection closed while reading a frame.");
                    got += n;
                }
            }
            return ret;
        }

        #endregion
    }
}
