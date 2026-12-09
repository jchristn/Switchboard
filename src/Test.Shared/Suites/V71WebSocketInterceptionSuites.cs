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
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    using WsMessage = Test.Shared.V6WebSocketIntegrationSuites.WsMessage;

    /// <summary>
    /// v7.1.0 plan item E7: WebSocket message interception (<c>Hooks.WebSocketInterceptor</c>,
    /// <see cref="SwitchboardCallbacks.WebSocketInterceptors"/>). Integration cases boot a real daemon in front of the raw
    /// TCP <see cref="V6WebSocketOriginHost"/> echo origin and drive <see cref="ClientWebSocket"/> clients through it.
    /// </summary>
    public static class V71WebSocketInterceptionSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get
            {
                return new List<TestSuiteDescriptor> { UnitSuite() };
            }
        }

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get
            {
                return new List<TestSuiteDescriptor> { IntegrationSuite() };
            }
        }

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V71Unit_WebSocketInterception";
        private const string IntSuiteId = "V71Int_WebSocketInterception";
        private const string Key = "ws-gate";
        private const string AdminToken = "sbadmin";

        // Environment overrides for the load cases: connection count (default 1000) and the mixed-traffic run length in
        // seconds (default 30; set it to 3600 for the plan's hour-long run).
        private const string ConnectionsVariable = "SB_TEST_WS_CONNECTIONS";
        private const string SoakSecondsVariable = "SB_TEST_WS_SOAK_SECONDS";

        private const string ClientName = "\"project\":\"images\"";
        private const string OriginName = "\"project\":\"p-0abc123def456\"";

        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "VerdictFactories", "WebSocketVerdict factories set the kind and payload; Forward() and Drop() are shared instances", () =>
                {
                    Check.True(ReferenceEquals(WebSocketVerdict.Forward(), WebSocketVerdict.Forward()), "Forward shared");
                    Check.True(ReferenceEquals(WebSocketVerdict.Drop(), WebSocketVerdict.Drop()), "Drop shared");
                    Check.Equal(WebSocketVerdictKindEnum.Forward, WebSocketVerdict.Forward().Kind, "forward");
                    Check.Equal(WebSocketVerdictKindEnum.Drop, WebSocketVerdict.Drop().Kind, "drop");

                    WebSocketVerdict replace = WebSocketVerdict.Forward(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary);
                    Check.Equal(WebSocketVerdictKindEnum.Replace, replace.Kind, "replace");
                    Check.Equal(WebSocketMessageType.Binary, replace.MessageType, "binary");
                    Check.Equal(3, replace.Payload!.Length, "payload");

                    WebSocketVerdict text = WebSocketVerdict.Forward("héllo");
                    Check.Equal(WebSocketMessageType.Text, text.MessageType, "text");
                    Check.Equal("héllo", Encoding.UTF8.GetString(text.Payload!), "UTF-8");

                    WebSocketVerdict reply = WebSocketVerdict.Reply("pong");
                    Check.Equal(WebSocketVerdictKindEnum.Reply, reply.Kind, "reply");
                    Check.Equal(WebSocketVerdictKindEnum.Reply, WebSocketVerdict.Reply(new byte[0], WebSocketMessageType.Binary).Kind, "binary reply");

                    WebSocketVerdict close = WebSocketVerdict.Close(4001, "revoked");
                    Check.Equal(WebSocketVerdictKindEnum.Close, close.Kind, "close");
                    Check.Equal(4001, close.CloseCode, "code");
                    Check.Equal("revoked", close.CloseReason, "reason");
                    Check.True(close.Payload == null, "no payload");
                }),

                PolicyTestKit.Case(s, "VerdictValidation", "Invalid payloads, message types, close codes, and reasons are rejected when the verdict is built", () =>
                {
                    Check.Throws<ArgumentNullException>(() => WebSocketVerdict.Forward(null!, WebSocketMessageType.Text), "null payload");
                    Check.Throws<ArgumentOutOfRangeException>(() => WebSocketVerdict.Forward(new byte[0], WebSocketMessageType.Close), "close is not a message type");
                    Check.Throws<ArgumentException>(() => WebSocketVerdict.Forward(new byte[] { 0xC3, 0x28 }, WebSocketMessageType.Text), "invalid UTF-8 text");
                    Check.Equal(WebSocketVerdictKindEnum.Replace, WebSocketVerdict.Forward(new byte[] { 0xC3, 0x28 }, WebSocketMessageType.Binary).Kind, "any bytes as binary");
                    Check.Throws<ArgumentException>(() => WebSocketVerdict.Reply(new byte[] { 0xFF }, WebSocketMessageType.Text), "invalid UTF-8 reply");

                    foreach (int code in new[] { 999, 1004, 1005, 1006, 1012, 1015, 2999, 5000 })
                        Check.Throws<ArgumentOutOfRangeException>(() => WebSocketVerdict.Close(code, null), "code " + code);
                    foreach (int code in new[] { 1000, 1001, 1003, 1007, 1009, 1011, 3000, 4999 })
                        Check.True(WebSocketVerdict.IsValidCloseCode(code), "code " + code);
                    Check.Throws<ArgumentOutOfRangeException>(() => WebSocketVerdict.Close(1000, new string('x', 124)), "reason too long");
                    Check.Equal(1000, WebSocketVerdict.Close(1000, new string('x', 123)).CloseCode, "123 bytes fit");
                    Check.Throws<ArgumentOutOfRangeException>(() => WebSocketVerdict.Close(1000, new string('é', 62)), "reason counted in UTF-8 bytes");
                }),

                PolicyTestKit.Case(s, "MessageBasics", "WebSocketMessage carries direction, type, and payload, and decodes text", () =>
                {
                    WebSocketMessage m = new WebSocketMessage(WebSocketMessageDirectionEnum.OriginToClient, WebSocketMessageType.Text, Encoding.UTF8.GetBytes("你好"));
                    Check.Equal(WebSocketMessageDirectionEnum.OriginToClient, m.Direction, "direction");
                    Check.Equal(6, m.Length, "length in bytes");
                    Check.Equal("你好", m.GetText(), "text");
                    Check.Throws<ArgumentOutOfRangeException>(() => new WebSocketMessage(WebSocketMessageDirectionEnum.ClientToOrigin, WebSocketMessageType.Close, ReadOnlyMemory<byte>.Empty), "close is not a message");
                }),

                PolicyTestKit.Case(s, "CallbacksRegistry", "Callbacks.WebSocketInterceptors starts empty, is a concurrent dictionary, and compares keys ordinally", () =>
                {
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    Check.Equal(0, callbacks.WebSocketInterceptors.Count, "empty");
                    Check.True(callbacks.WebSocketInterceptors is ConcurrentDictionary<string, IWebSocketInterceptorFactory>, "thread-safe dictionary");
                    callbacks.WebSocketInterceptors[Key] = new Factory(c => new Interceptor());
                    Check.True(callbacks.WebSocketInterceptors.ContainsKey(Key), "registered");
                    Check.False(callbacks.WebSocketInterceptors.ContainsKey(Key.ToUpperInvariant()), "case-sensitive");
                }),

                PolicyTestKit.Case(s, "HandlerNotRegisteredWarning", "HookHandlerValidator reports a named WebSocket interceptor only while no factory is registered under its key", () =>
                {
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "e1" };
                    Check.True(HookHandlerValidator.UnresolvedWebSocketInterceptor(callbacks, ep) == null, "no key, no warning");
                    ep.Hooks.WebSocketInterceptor = Key;
                    Check.Equal(Key, HookHandlerValidator.UnresolvedWebSocketInterceptor(callbacks, ep), "unresolved");
                    Check.Equal(Key, HookHandlerValidator.UnresolvedWebSocketInterceptor(null, ep), "no callbacks");
                    callbacks.WebSocketInterceptors["other"] = new Factory(c => new Interceptor());
                    Check.Equal(Key, HookHandlerValidator.UnresolvedWebSocketInterceptor(callbacks, ep), "another key does not count");
                    callbacks.WebSocketInterceptors[Key] = new Factory(c => new Interceptor());
                    Check.True(HookHandlerValidator.UnresolvedWebSocketInterceptor(callbacks, ep) == null, "resolved");
                    Check.True(HookHandlerValidator.UnresolvedDecisionHandler(callbacks, ep) == null, "the decision check ignores the interceptor key");
                    Check.Contains(HookHandlerValidator.WebSocketMessage("e1", Key), "503", "message says what happens");
                    Check.Equal("WebSocket", HookHandlerValidator.WebSocketHook, "hook field");
                }),

                PolicyTestKit.Case(s, "RelayStreamPrefix", "The relay stream returns the bytes read past the response head first, reports every read, and flushes every write", () =>
                {
                    using (MemoryStream inner = new MemoryStream(new byte[] { 4, 5, 6 }))
                    {
                        long counted = 0;
                        using (WebSocketRelayStream stream = new WebSocketRelayStream(inner, new byte[] { 1, 2, 3 }, n => counted += n))
                        {
                            byte[] buffer = new byte[2];
                            List<byte> all = new List<byte>();
                            int read;
                            while ((read = stream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None).GetAwaiter().GetResult()) > 0)
                                all.AddRange(buffer.Take(read));
                            Check.True(all.SequenceEqual(new byte[] { 1, 2, 3, 4, 5, 6 }), "prefix, then inner");
                            Check.Equal(6L, counted, "every byte reported");
                        }
                        Check.True(inner.CanRead, "the inner stream is not disposed");
                    }

                    FlushCountingStream sink = new FlushCountingStream();
                    using (WebSocketRelayStream stream = new WebSocketRelayStream(sink, null, null))
                    {
                        stream.WriteAsync(new byte[] { 9 }, 0, 1, CancellationToken.None).GetAwaiter().GetResult();
                        Check.Equal(1, sink.Flushes, "write flushed");
                    }
                }),

                PolicyTestKit.Case(s, "PolicyDefaultsUnchanged", "Without a WebSocket interceptor the tunnel has no message relay and the limit default is 1 MiB", () =>
                {
                    EndpointHooksPolicy hooks = new EndpointHooksPolicy();
                    Check.True(hooks.WebSocketInterceptor == null, "no interceptor");
                    Check.Equal(1048576, hooks.WebSocketMaxMessageBytes, "1 MiB");
                    hooks.WebSocketMaxMessageBytes = 10;
                    Check.Equal(1024, hooks.WebSocketMaxMessageBytes, "clamped up");
                    Check.True(new TunnelOptions().MessageRelay == null, "byte relay by default");
                    Check.Equal(0, new GatewayService(new SwitchboardSettings(), new SwitchboardCallbacks(), new SyslogLogging.LoggingModule(), new SerializationHelper.Serializer()).GetWebSocketConnections(null).Count, "nothing listed");
                })
            };
            return new TestSuiteDescriptor(s, "V7.1 WebSocket interception: verdicts, registry, warnings (unit)", cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case(s, "EchoThroughInterceptor", "Messages pass an interceptor that forwards them; the origin is not offered permessage-deflate", null, async (rig, ct) =>
                {
                    Factory factory = rig.Register(c => new Interceptor());
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", o => o.DangerousDeflateOptions = new WebSocketDeflateOptions(), ct).ConfigureAwait(false))
                    {
                        await Send(ws, "hello", ct).ConfigureAwait(false);
                        Check.Equal("hello", (await Receive(ws, ct).ConfigureAwait(false)).Text, "echo");
                        byte[] binary = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
                        await ws.SendAsync(binary, WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                        WsMessage back = await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Binary, back.Type, "binary");
                        Check.True(back.Data.SequenceEqual(binary), "binary intact");
                        Check.True(rig.Origin.LastUpgradeHeaders!.Get("Sec-WebSocket-Extensions") == null, "extensions stripped (Q3)");
                        Check.True(ws.HttpResponseHeaders == null || V6WebSocketIntegrationSuites.Header(ws, "Sec-WebSocket-Extensions") == null, "none negotiated");
                        Check.Equal(1, factory.Contexts.Count, "one interceptor per connection");
                    }
                }),

                Case(s, "ReplaceBothDirections", "An interceptor rewrites a field in client messages and back in origin messages; the origin sees only the rewritten value", null, async (rig, ct) =>
                {
                    ConcurrentQueue<string> seenFromOrigin = new ConcurrentQueue<string>();
                    rig.Register(c => new Interceptor
                    {
                        OnClient = (m, t) => Task.FromResult(WebSocketVerdict.Forward(m.GetText().Replace(ClientName, OriginName))),
                        OnOrigin = (m, t) =>
                        {
                            seenFromOrigin.Enqueue(m.GetText());
                            return Task.FromResult(WebSocketVerdict.Forward(m.GetText().Replace(OriginName, ClientName)));
                        }
                    });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        string message = "{\"op\":\"list\"," + ClientName + "}";
                        await Send(ws, message, ct).ConfigureAwait(false);
                        Check.Equal(message, (await Receive(ws, ct).ConfigureAwait(false)).Text, "client sees its own name");
                        Check.True(seenFromOrigin.TryDequeue(out string? echoed), "origin answered");
                        Check.Contains(echoed!, OriginName, "origin saw the internal name");
                        Check.False(echoed!.Contains(ClientName, StringComparison.Ordinal), "and never the client's");
                    }
                }),

                Case(s, "BinaryReplace", "A binary message is replaced by a payload of another type and length", null, async (rig, ct) =>
                {
                    rig.Register(c => new Interceptor
                    {
                        OnClient = (m, t) => Task.FromResult(m.MessageType == WebSocketMessageType.Binary
                            ? WebSocketVerdict.Forward(m.Payload.ToArray().Reverse().Concat(new byte[] { 0xFF }).ToArray(), WebSocketMessageType.Binary)
                            : WebSocketVerdict.Forward())
                    });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await ws.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                        WsMessage back = await Receive(ws, ct).ConfigureAwait(false);
                        Check.True(back.Data.SequenceEqual(new byte[] { 3, 2, 1, 0xFF }), "replaced payload echoed");
                    }
                }),

                Case(s, "DropAndReply", "A dropped message never reaches the origin; a reply goes back to the client without the origin", null, async (rig, ct) =>
                {
                    rig.Register(c => new Interceptor
                    {
                        OnClient = (m, t) =>
                        {
                            string text = m.GetText();
                            if (text == "secret") return Task.FromResult(WebSocketVerdict.Drop());
                            if (text == "ping-app") return Task.FromResult(WebSocketVerdict.Reply("pong-app"));
                            return Task.FromResult(WebSocketVerdict.Forward());
                        }
                    });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Send(ws, "secret", ct).ConfigureAwait(false);
                        await Send(ws, "ping-app", ct).ConfigureAwait(false);
                        Check.Equal("pong-app", (await Receive(ws, ct).ConfigureAwait(false)).Text, "reply first");
                        await Send(ws, "visible", ct).ConfigureAwait(false);
                        Check.Equal("visible", (await Receive(ws, ct).ConfigureAwait(false)).Text, "forwarded");
                        Check.Equal(1, rig.Origin.MessagesReceived, "the origin got only the forwarded message");
                    }
                }),

                Case(s, "OriginReply", "A reply to an origin message goes back to the origin, which echoes it to the client through the interceptor", null, async (rig, ct) =>
                {
                    rig.Register(c => new Interceptor
                    {
                        OnOrigin = (m, t) => Task.FromResult(m.GetText() == "ask" ? WebSocketVerdict.Reply("answered") : WebSocketVerdict.Forward())
                    });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Send(ws, "ask", ct).ConfigureAwait(false);
                        Check.Equal("answered", (await Receive(ws, ct).ConfigureAwait(false)).Text, "the origin echoed the reply");
                        Check.Equal(2, rig.Origin.MessagesReceived, "origin received the message and the reply");
                    }
                }),

                Case(s, "FragmentedMessages", "Fragments are reassembled: the interceptor sees one complete message", null, async (rig, ct) =>
                {
                    ConcurrentQueue<string> seen = new ConcurrentQueue<string>();
                    rig.Register(c => new Interceptor
                    {
                        OnClient = (m, t) =>
                        {
                            seen.Enqueue(m.GetText());
                            return Task.FromResult(WebSocketVerdict.Forward());
                        }
                    });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await ws.SendAsync(Encoding.UTF8.GetBytes("part1-"), WebSocketMessageType.Text, false, ct).ConfigureAwait(false);
                        await ws.SendAsync(Encoding.UTF8.GetBytes("part2-"), WebSocketMessageType.Text, false, ct).ConfigureAwait(false);
                        await ws.SendAsync(Encoding.UTF8.GetBytes("part3"), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                        Check.Equal("part1-part2-part3", (await Receive(ws, ct).ConfigureAwait(false)).Text, "echo");
                        Check.Equal(1, seen.Count, "one message");
                        Check.Equal("part1-part2-part3", seen.Single(), "complete");

                        byte[] large = V6WebSocketIntegrationSuites.Pattern(300 * 1024, 3);
                        for (int offset = 0; offset < large.Length; offset += 64 * 1024)
                        {
                            int count = Math.Min(64 * 1024, large.Length - offset);
                            await ws.SendAsync(new ArraySegment<byte>(large, offset, count), WebSocketMessageType.Binary, offset + count == large.Length, ct).ConfigureAwait(false);
                        }
                        WsMessage back = await Receive(ws, ct).ConfigureAwait(false);
                        Check.True(back.Data.SequenceEqual(large), "300 KiB in five fragments round-trips");
                    }
                }),

                Case(s, "PushedAfterHandshake", "Frames the origin sends in the same read as its 101 response reach the interceptor and the client in order", null, async (rig, ct) =>
                {
                    rig.Register(c => new Interceptor
                    {
                        OnOrigin = (m, t) => Task.FromResult(WebSocketVerdict.Forward(m.GetText().Replace("push-", "event-")))
                    });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/push?n=5", null, ct).ConfigureAwait(false))
                    {
                        for (int i = 0; i < 5; i++)
                            Check.Equal("event-" + i, (await Receive(ws, ct).ConfigureAwait(false)).Text, "event " + i);
                    }
                }),

                Case(s, "OversizeClientMessage", "A client message over WebSocketMaxMessageBytes closes the connection with 1009; the interceptor never sees it", (ep, st) => ep.Hooks.WebSocketMaxMessageBytes = 1024, async (rig, ct) =>
                {
                    int seen = 0;
                    rig.Register(c => new Interceptor
                    {
                        OnClient = (m, t) =>
                        {
                            Interlocked.Increment(ref seen);
                            return Task.FromResult(WebSocketVerdict.Forward());
                        }
                    });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        byte[] exact = new byte[1024];
                        await ws.SendAsync(exact, WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                        Check.Equal(1024, (await Receive(ws, ct).ConfigureAwait(false)).Data.Length, "exactly the limit passes");
                        await ws.SendAsync(new byte[1025], WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                        WsMessage close = await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Close, close.Type, "closed");
                        Check.Equal(WebSocketCloseStatus.MessageTooBig, ws.CloseStatus, "1009");
                        Check.Equal(1, Volatile.Read(ref seen), "only the first message reached the interceptor");
                        await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Origin.ClosesReceived == 1, "origin closed too").ConfigureAwait(false);
                        // The client never answers the close here, so the relay gives up on it after the close handshake timeout.
                        await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Connections().Count == 0, "connection unlisted", 30000).ConfigureAwait(false);
                    }
                }),

                Case(s, "OversizeOriginMessage", "An origin message over the limit closes the client with 1009", (ep, st) => ep.Hooks.WebSocketMaxMessageBytes = 2048, async (rig, ct) =>
                {
                    rig.Register(c => new Interceptor
                    {
                        // The origin echoes what it gets, so a client message grown past the limit comes back too large.
                        OnClient = (m, t) => Task.FromResult(WebSocketVerdict.Forward(new byte[4096], WebSocketMessageType.Binary))
                    });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Send(ws, "grow", ct).ConfigureAwait(false);
                        WsMessage close = await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Close, close.Type, "closed");
                        Check.Equal(WebSocketCloseStatus.MessageTooBig, ws.CloseStatus, "1009");
                    }
                }),

                Case(s, "ClientClose", "A close started by the client reaches the origin and completes the handshake on both sides", null, async (rig, ct) =>
                {
                    rig.Register(c => new Interceptor());
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(1, rig.Connections().Count, "listed while open");
                        using (CancellationTokenSource cts = V6WebSocketIntegrationSuites.Timeout(ct))
                            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
                        Check.Equal(WebSocketState.Closed, ws.State, "client closed cleanly");
                        Check.Equal(WebSocketCloseStatus.NormalClosure, ws.CloseStatus, "1000 echoed by the origin");
                        await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Origin.ClosesReceived == 1, "origin got the close").ConfigureAwait(false);
                        await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Connections().Count == 0, "connection unlisted").ConfigureAwait(false);
                    }
                }),

                Case(s, "OriginClose", "A close started by the origin reaches the client with its code and reason", null, async (rig, ct) =>
                {
                    rig.Register(c => new Interceptor());
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Send(ws, "close-me", ct).ConfigureAwait(false);
                        WsMessage close = await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Close, close.Type, "closed");
                        Check.Equal(WebSocketCloseStatus.NormalClosure, ws.CloseStatus, "1000");
                        Check.Equal("bye", ws.CloseStatusDescription, "origin's reason");
                        using (CancellationTokenSource cts = V6WebSocketIntegrationSuites.Timeout(ct))
                            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token).ConfigureAwait(false);
                        await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Connections().Count == 0, "connection unlisted").ConfigureAwait(false);
                    }
                }),

                Case(s, "HostClose", "The host lists connections per endpoint with the decision State and closes one through its handle", (ep, st) => ep.Hooks.DecisionHandler = "gate", async (rig, ct) =>
                {
                    object state = new object();
                    rig.Daemon.Callbacks.DecideRequest = (c, t) => Task.FromResult(new GatewayDecision { Identity = "user-9", State = state });
                    Factory factory = rig.Register(c => new Interceptor());
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Send(ws, "hi", ct).ConfigureAwait(false);
                        Check.Equal("hi", (await Receive(ws, ct).ConfigureAwait(false)).Text, "open");

                        List<IWebSocketConnectionHandle> listed = rig.Daemon.GetWebSocketConnections(rig.EndpointId);
                        Check.Equal(1, listed.Count, "one connection on the endpoint");
                        Check.Equal(0, rig.Daemon.GetWebSocketConnections("other-endpoint").Count, "none on another endpoint");
                        Check.Equal(1, rig.Daemon.GetWebSocketConnections(null).Count, "one in all");
                        IWebSocketConnectionHandle handle = listed[0];
                        Check.True(ReferenceEquals(state, handle.State), "decision State on the handle");
                        Check.Equal("user-9", handle.Identity, "identity");
                        Check.Equal(rig.EndpointId, handle.EndpointId, "endpoint");
                        Check.Equal(rig.Origin.Name, handle.OriginId, "origin");
                        Check.True(handle.IsOpen, "open");
                        Check.True(ReferenceEquals(handle, factory.Contexts.Single().Connection), "the factory got the same handle");
                        Check.Throws<ArgumentOutOfRangeException>(() => handle.CloseAsync(1006, null).GetAwaiter().GetResult(), "reserved code rejected");

                        Task closing = handle.CloseAsync(4001, "session revoked");
                        WsMessage close = await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Close, close.Type, "closed");
                        Check.Equal(4001, (int)ws.CloseStatus!.Value, "host's code");
                        Check.Equal("session revoked", ws.CloseStatusDescription, "host's reason");
                        using (CancellationTokenSource cts = V6WebSocketIntegrationSuites.Timeout(ct))
                            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token).ConfigureAwait(false);
                        await closing.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                        Check.False(handle.IsOpen, "closed");
                        Check.Equal(0, rig.Daemon.GetWebSocketConnections(rig.EndpointId).Count, "unlisted");
                        await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Origin.ClosesReceived == 1, "origin was closed as well").ConfigureAwait(false);
                    }
                }),

                Case(s, "ContextFacts", "The factory context carries the decision State, identity, key, path, origin, client address, headers, and subprotocol", (ep, st) => ep.Hooks.DecisionHandler = "gate", async (rig, ct) =>
                {
                    object state = new object();
                    rig.Daemon.Callbacks.DecideRequest = (c, t) => Task.FromResult(new GatewayDecision { Identity = "tenant-1", State = state });
                    Factory factory = rig.Register(c => new Interceptor());
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/rooms/7?x=1", o =>
                    {
                        o.AddSubProtocol("chat.v2");
                        o.SetRequestHeader("X-App", "demo");
                    }, ct).ConfigureAwait(false))
                    {
                        Check.Equal("chat.v2", ws.SubProtocol, "subprotocol negotiated through the proxy");
                        WebSocketInterceptorContext c = factory.Contexts.Single();
                        Check.True(ReferenceEquals(state, c.State), "State");
                        Check.Equal("tenant-1", c.Identity, "identity");
                        Check.Equal(Key, c.HandlerKey, "key");
                        Check.Equal("/ws/rooms/7", c.Path, "path");
                        Check.Equal(rig.EndpointId, c.EndpointId, "endpoint");
                        Check.Equal(rig.Origin.Name, c.OriginId, "origin");
                        Check.Equal("chat.v2", c.SubProtocol, "subprotocol");
                        Check.Equal("127.0.0.1", c.ClientIp, "client");
                        Check.Equal("demo", c.Headers.Get("X-App"), "headers");
                        Check.Equal(1048576, c.MaxMessageBytes, "limit");
                        Check.False(String.IsNullOrEmpty(c.RequestId), "request ID");
                        Check.Equal(c.RequestId, c.Connection!.ConnectionId, "connection ID is the request ID");
                    }
                }),

                Case(s, "InterceptorClose", "A Close verdict closes both sides with the interceptor's code and reason", null, async (rig, ct) =>
                {
                    rig.Register(c => new Interceptor
                    {
                        OnClient = (m, t) => Task.FromResult(m.GetText() == "forbidden" ? WebSocketVerdict.Close(4003, "not allowed") : WebSocketVerdict.Forward())
                    });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Send(ws, "forbidden", ct).ConfigureAwait(false);
                        WsMessage close = await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Close, close.Type, "closed");
                        Check.Equal(4003, (int)ws.CloseStatus!.Value, "code");
                        Check.Equal("not allowed", ws.CloseStatusDescription, "reason");
                        await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Origin.ClosesReceived == 1, "origin closed").ConfigureAwait(false);
                        Check.Equal(0, rig.Origin.MessagesReceived, "the message was not forwarded");
                    }
                }),

                Case(s, "InterceptorThrows", "An interceptor exception closes both sides with 1011 (D4) and is counted", null, async (rig, ct) =>
                {
                    rig.Register(c => new Interceptor { OnClient = (m, t) => throw new InvalidOperationException("secret detail") });
                    using (MetricProbe probe = new MetricProbe())
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Send(ws, "boom", ct).ConfigureAwait(false);
                        WsMessage close = await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Close, close.Type, "closed");
                        Check.Equal(WebSocketCloseStatus.InternalServerError, ws.CloseStatus, "1011");
                        Check.False((ws.CloseStatusDescription ?? "").Contains("secret", StringComparison.Ordinal), "no exception text on the wire");
                        await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Origin.ClosesReceived == 1, "origin closed").ConfigureAwait(false);
                        Check.True(probe.Sum("switchboard_hook_errors_total", "hook", "websocket", "reason", "exception") >= 1, "hook error counted");
                        Check.True(probe.Sum("switchboard_ws_messages_intercepted_total", "direction", "client_to_origin", "verdict", "error") >= 1, "message counted as error");
                    }
                }),

                Case(s, "InterceptorTimeout", "An interceptor that passes HookTimeoutMs closes both sides with 1011", null, async (rig, ct) =>
                {
                    rig.Daemon.Callbacks.HookTimeoutMs = 300;
                    rig.Register(c => new Interceptor
                    {
                        // Ignores its token, so only the relay's own timeout ends the wait.
                        OnClient = async (m, t) =>
                        {
                            await Task.Delay(3000).ConfigureAwait(false);
                            return WebSocketVerdict.Forward();
                        }
                    });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        Stopwatch sw = Stopwatch.StartNew();
                        await Send(ws, "slow", ct).ConfigureAwait(false);
                        WsMessage close = await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Close, close.Type, "closed");
                        Check.Equal(WebSocketCloseStatus.InternalServerError, ws.CloseStatus, "1011");
                        Check.True(sw.ElapsedMilliseconds < 2500, "closed at the timeout, not when the call finished");
                    }
                }),

                Case(s, "FactoryFails", "A factory that throws or returns null closes the new connection with 1011", null, async (rig, ct) =>
                {
                    int calls = 0;
                    rig.Register(c =>
                    {
                        if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("no");
                        return null!;
                    });
                    for (int i = 0; i < 2; i++)
                    {
                        using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                        {
                            WsMessage close = await Receive(ws, ct).ConfigureAwait(false);
                            Check.Equal(WebSocketMessageType.Close, close.Type, "closed " + i);
                            Check.Equal(WebSocketCloseStatus.InternalServerError, ws.CloseStatus, "1011 " + i);
                        }
                    }
                    Check.Equal(0, rig.Origin.MessagesReceived, "nothing relayed");
                }),

                Case(s, "NotRegistered", "A key with no registered factory answers the upgrade with 503 before the origin; /config/validate warns until one is registered", null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = new ClientWebSocket())
                    {
                        ws.Options.CollectHttpResponseDetails = true;
                        bool failed = false;
                        try
                        {
                            using (CancellationTokenSource cts = V6WebSocketIntegrationSuites.Timeout(ct))
                                await ws.ConnectAsync(new Uri(rig.WsUrl("/ws/echo")), cts.Token).ConfigureAwait(false);
                        }
                        catch (WebSocketException)
                        {
                            failed = true;
                        }
                        Check.True(failed, "upgrade refused");
                        Check.Equal(503, (int)ws.HttpStatusCode, "503");
                    }
                    Check.Equal(0, rig.Origin.UpgradeCount, "origin never contacted");

                    ConfigValidationRequest request = new ConfigValidationRequest
                    {
                        Origins = new List<OriginServerConfig> { new OriginServerConfig("o1") { Hostname = "localhost", Port = 1 } },
                        Endpoints = new List<ApiEndpointConfig> { new ApiEndpointConfig("e1") },
                        Routes = new List<EndpointRoute> { new EndpointRoute("e1", "GET", "/x") },
                        Mappings = new List<EndpointOriginMapping> { new EndpointOriginMapping("e1", "o1") }
                    };
                    request.Endpoints[0].Hooks.WebSocketInterceptor = Key;
                    string validate = await ValidateAsync(rig, request).ConfigureAwait(false);
                    using (JsonDocument doc = JsonDocument.Parse(validate))
                    {
                        JsonElement warning = doc.RootElement.GetProperty("warnings").EnumerateArray().Single(w => w.GetProperty("code").GetString() == "HookHandlerNotRegistered");
                        Check.Equal(Key, warning.GetProperty("handler").GetString(), "handler named");
                        Check.Equal("e1", warning.GetProperty("endpoint").GetString(), "endpoint named");
                        Check.Equal("WebSocket", warning.GetProperty("hook").GetString(), "hook named");
                    }

                    rig.Register(c => new Interceptor());
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Send(ws, "now", ct).ConfigureAwait(false);
                        Check.Equal("now", (await Receive(ws, ct).ConfigureAwait(false)).Text, "registered");
                    }
                    Check.False((await ValidateAsync(rig, request).ConfigureAwait(false)).Contains("HookHandlerNotRegistered", StringComparison.Ordinal), "warning gone");
                }, register: false),

                Case(s, "ShutdownClosesWith1001", "Shutdown tells intercepted connections the server is going away (1001)", null, async (rig, ct) =>
                {
                    rig.Register(c => new Interceptor());
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Send(ws, "before", ct).ConfigureAwait(false);
                        Check.Equal("before", (await Receive(ws, ct).ConfigureAwait(false)).Text, "open");
                        Task stopping = rig.Daemon.StopAsync();
                        WsMessage close = await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketMessageType.Close, close.Type, "closed");
                        Check.Equal(WebSocketCloseStatus.EndpointUnavailable, ws.CloseStatus, "1001");
                        using (CancellationTokenSource cts = V6WebSocketIntegrationSuites.Timeout(ct))
                            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token).ConfigureAwait(false);
                        Stopwatch sw = Stopwatch.StartNew();
                        await stopping.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                        Check.True(sw.ElapsedMilliseconds < 9000, "the drain did not wait for the drain timeout");
                    }
                }, configure: st => st.Shutdown.DrainTimeoutMs = 20000),

                Case(s, "AnalyticsAndHistory", "Intercepted tunnels count as open WebSocket tunnels, and an interceptor failure is noted in request history", null, async (rig, ct) =>
                {
                    ConcurrentQueue<RequestHistory> captured = new ConcurrentQueue<RequestHistory>();
                    HistoryService(rig.Daemon).RequestCaptured += (sender, h) => captured.Enqueue(h);
                    rig.Register(c => new Interceptor { OnClient = (m, t) => Task.FromResult(m.GetText() == "fail" ? null! : WebSocketVerdict.Forward()) });
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", null, ct).ConfigureAwait(false))
                    {
                        await Send(ws, "x", ct).ConfigureAwait(false);
                        await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(1L, rig.Gateway.WebSocketTunnelsOpen, "open tunnel counted");
                        Check.Equal(1, rig.Gateway.InterceptedWebSocketsOpen, "intercepted counted");
                        await Send(ws, "fail", ct).ConfigureAwait(false);
                        await Receive(ws, ct).ConfigureAwait(false);
                        Check.Equal(WebSocketCloseStatus.InternalServerError, ws.CloseStatus, "null verdict fails closed");
                    }
                    await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Gateway.WebSocketTunnelsOpen == 0, "tunnel closed").ConfigureAwait(false);
                    await V6WebSocketIntegrationSuites.WaitUntilAsync(() => captured.Any(h => h.StatusCode == 101), "upgrade recorded").ConfigureAwait(false);
                    RequestHistory entry = captured.First(h => h.StatusCode == 101);
                    Check.Contains(entry.ErrorMessage ?? "", "1011", "failure noted");
                }, configure: st => st.RequestHistory.Enable = true),

                Case(s, "ByteRelayUnchanged", "An endpoint without an interceptor still relays bytes: extensions pass through and nothing is listed", (ep, st) => ep.Hooks.WebSocketInterceptor = null, async (rig, ct) =>
                {
                    using (ClientWebSocket ws = await rig.ConnectAsync("/ws/echo", o => o.DangerousDeflateOptions = new WebSocketDeflateOptions(), ct).ConfigureAwait(false))
                    {
                        Check.Contains(rig.Origin.LastUpgradeHeaders!.Get("Sec-WebSocket-Extensions") ?? "", "permessage-deflate", "extensions offered to the origin");
                        await Send(ws, "plain", ct).ConfigureAwait(false);
                        Check.Equal("plain", (await Receive(ws, ct).ConfigureAwait(false)).Text, "echo");
                        Check.Equal(0, rig.Daemon.GetWebSocketConnections(null).Count, "byte tunnels are not listed");
                        Check.Equal(1L, rig.Gateway.WebSocketTunnelsOpen, "but counted as tunnels");
                    }
                }, register: false),

                Case(s, "ConcurrentConnections", "1,000 concurrent intercepted connections (SB_TEST_WS_CONNECTIONS) each rewrite in both directions without cross-talk", null, async (rig, ct) =>
                {
                    int count = EnvInt(ConnectionsVariable, 1000);
                    rig.Register(c => RewritingInterceptor());
                    List<ClientWebSocket> sockets = new List<ClientWebSocket>();
                    try
                    {
                        using (SemaphoreSlim connectGate = new SemaphoreSlim(64))
                        {
                            List<Task<ClientWebSocket>> connects = new List<Task<ClientWebSocket>>();
                            for (int i = 0; i < count; i++)
                            {
                                connects.Add(Task.Run(async () =>
                                {
                                    await connectGate.WaitAsync(ct).ConfigureAwait(false);
                                    try
                                    {
                                        return await rig.ConnectAsync("/ws/echo", o => o.KeepAliveInterval = TimeSpan.Zero, ct, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
                                    }
                                    finally
                                    {
                                        connectGate.Release();
                                    }
                                }));
                            }
                            sockets.AddRange(await Task.WhenAll(connects).ConfigureAwait(false));
                        }

                        await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Daemon.GetWebSocketConnections(rig.EndpointId).Count == count, "all listed", 30000).ConfigureAwait(false);
                        Check.Equal((long)count, rig.Gateway.WebSocketTunnelsOpen, "all counted as open tunnels");

                        List<Task> exchanges = new List<Task>();
                        for (int i = 0; i < sockets.Count; i++)
                        {
                            ClientWebSocket ws = sockets[i];
                            int index = i;
                            exchanges.Add(Task.Run(async () =>
                            {
                                for (int m = 0; m < 3; m++)
                                {
                                    string text = "{\"c\":" + index + ",\"m\":" + m + "," + ClientName + "}";
                                    await Send(ws, text, ct, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
                                    WsMessage back = await Receive(ws, ct, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
                                    Check.Equal(text, back.Text, "connection " + index + " message " + m);
                                }
                            }));
                        }
                        await Task.WhenAll(exchanges).ConfigureAwait(false);
                        Check.Equal(3 * count, rig.Origin.MessagesReceived, "origin received every message");

                        List<Task> closes = new List<Task>();
                        foreach (ClientWebSocket ws in sockets)
                        {
                            closes.Add(Task.Run(async () =>
                            {
                                using (CancellationTokenSource cts = V6WebSocketIntegrationSuites.Timeout(ct))
                                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
                            }));
                        }
                        await Task.WhenAll(closes).ConfigureAwait(false);
                        await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Gateway.WebSocketTunnelsOpen == 0, "all closed", 60000).ConfigureAwait(false);
                    }
                    finally
                    {
                        foreach (ClientWebSocket ws in sockets) ws.Dispose();
                    }
                }),

                Case(s, "AcceptanceMixedTraffic", "Acceptance: 30 s (SB_TEST_WS_SOAK_SECONDS) of mixed traffic with a field rewritten in client messages and origin events, and no protocol errors", null, async (rig, ct) =>
                {
                    int seconds = EnvInt(SoakSecondsVariable, 30);
                    rig.Register(c => RewritingInterceptor());
                    const int Connections = 16;
                    long exchanged = 0;
                    DateTime until = DateTime.UtcNow.AddSeconds(seconds);
                    List<Task> workers = new List<Task>();
                    for (int w = 0; w < Connections; w++)
                    {
                        int worker = w;
                        workers.Add(Task.Run(async () =>
                        {
                            Random random = new Random(worker);
                            // A third of the connections also receive origin-initiated events right after the handshake.
                            string path = worker % 3 == 0 ? "/ws/push?n=20" : "/ws/echo";
                            using (ClientWebSocket ws = await rig.ConnectAsync(path, null, ct).ConfigureAwait(false))
                            {
                                if (worker % 3 == 0)
                                {
                                    for (int i = 0; i < 20; i++)
                                        Check.Equal("push-" + i, (await Receive(ws, ct).ConfigureAwait(false)).Text, "event " + i);
                                }

                                int n = 0;
                                while (DateTime.UtcNow < until)
                                {
                                    int kind = random.Next(4);
                                    if (kind == 0)
                                    {
                                        byte[] data = V6WebSocketIntegrationSuites.Pattern(random.Next(0, 200000), n);
                                        await ws.SendAsync(data, WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                                        WsMessage back = await Receive(ws, ct).ConfigureAwait(false);
                                        Check.True(back.Type == WebSocketMessageType.Binary && back.Data.SequenceEqual(data), "binary " + worker + "/" + n);
                                    }
                                    else if (kind == 1)
                                    {
                                        string text = "{\"w\":" + worker + ",\"n\":" + n + "," + ClientName + ",\"pad\":\"" + new string('é', random.Next(0, 3000)) + "\"}";
                                        byte[] bytes = Encoding.UTF8.GetBytes(text);
                                        int split = bytes.Length / 2;
                                        await ws.SendAsync(new ArraySegment<byte>(bytes, 0, split), WebSocketMessageType.Text, false, ct).ConfigureAwait(false);
                                        await ws.SendAsync(new ArraySegment<byte>(bytes, split, bytes.Length - split), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                                        Check.Equal(text, (await Receive(ws, ct).ConfigureAwait(false)).Text, "fragmented " + worker + "/" + n);
                                    }
                                    else
                                    {
                                        string text = "{\"w\":" + worker + ",\"n\":" + n + "," + ClientName + "}";
                                        await Send(ws, text, ct).ConfigureAwait(false);
                                        Check.Equal(text, (await Receive(ws, ct).ConfigureAwait(false)).Text, "text " + worker + "/" + n);
                                    }
                                    n++;
                                    Interlocked.Increment(ref exchanged);
                                }

                                using (CancellationTokenSource cts = V6WebSocketIntegrationSuites.Timeout(ct))
                                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
                                Check.Equal(WebSocketCloseStatus.NormalClosure, ws.CloseStatus, "clean close " + worker);
                            }
                        }));
                    }
                    await Task.WhenAll(workers).ConfigureAwait(false);
                    Check.True(Interlocked.Read(ref exchanged) > Connections, "traffic flowed");
                    await V6WebSocketIntegrationSuites.WaitUntilAsync(() => rig.Origin.ClosesReceived == Connections, "every origin connection closed with a handshake", 30000).ConfigureAwait(false);
                })
            };
            return new TestSuiteDescriptor(s, "V7.1 WebSocket interception: message relay, verdicts, closes, limits, load", cases);
        }

        #endregion

        #region Helpers

        // Rewrites the project name to the internal one toward the origin and back toward the client. Binary messages pass.
        private static Interceptor RewritingInterceptor()
        {
            return new Interceptor
            {
                OnClient = (m, t) => Task.FromResult(m.MessageType == WebSocketMessageType.Text
                    ? WebSocketVerdict.Forward(m.GetText().Replace(ClientName, OriginName))
                    : WebSocketVerdict.Forward()),
                OnOrigin = (m, t) =>
                {
                    if (m.MessageType != WebSocketMessageType.Text) return Task.FromResult(WebSocketVerdict.Forward());
                    string text = m.GetText();
                    if (text.Contains(ClientName, StringComparison.Ordinal)) throw new InvalidOperationException("the origin saw the client's name");
                    return Task.FromResult(WebSocketVerdict.Forward(text.Replace(OriginName, ClientName)));
                }
            };
        }

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Action<ApiEndpoint, SwitchboardSettings>? configureEndpoint,
            Func<Rig, CancellationToken, Task> body, bool register = true, Action<SwitchboardSettings>? configure = null)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                Rig rig = new Rig();
                try
                {
                    rig.EndpointId = "wsi-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    rig.Origin = new V6WebSocketOriginHost("wsi-a");
                    rig.Origin.Start();
                    rig.Harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true, configure: settings =>
                    {
                        ApiEndpoint ep = V6WebSocketIntegrationSuites.BuildEndpoint(rig.EndpointId, new[] { rig.Origin });
                        ep.Hooks.WebSocketInterceptor = Key;
                        settings.Origins.Add(V6WebSocketIntegrationSuites.BuildOrigin(rig.Origin));
                        settings.Endpoints.Add(ep);
                        settings.Shutdown.ReadinessGraceMs = 0;
                        configureEndpoint?.Invoke(ep, settings);
                        configure?.Invoke(settings);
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

        private static async Task<string> ValidateAsync(Rig rig, ConfigValidationRequest request)
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, rig.Harness.ManagementUrl("/_sb/v1.0/config/validate"));
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AdminToken);
            req.Content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            Check.Equal(200, (int)resp.StatusCode, "validate");
            return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        }

        private static async Task Send(ClientWebSocket ws, string text, CancellationToken ct, TimeSpan? timeout = null)
        {
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
                await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);
            }
        }

        private static async Task<WsMessage> Receive(ClientWebSocket ws, CancellationToken ct, TimeSpan? timeout = null)
        {
            if (timeout == null) return await V6WebSocketIntegrationSuites.ReceiveAsync(ws, ct).ConfigureAwait(false);
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(timeout.Value);
                return await V6WebSocketIntegrationSuites.ReceiveAsync(ws, cts.Token).ConfigureAwait(false);
            }
        }

        private static int EnvInt(string name, int fallback)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            return Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) && parsed > 0 ? parsed : fallback;
        }

        private static RequestHistoryCaptureService HistoryService(SwitchboardDaemon daemon)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            RequestHistoryCaptureService? svc = field?.GetValue(daemon) as RequestHistoryCaptureService;
            if (svc == null) throw new InvalidOperationException("Request history service not running.");
            return svc;
        }

        #endregion

        #region Private-Classes

        private sealed class Rig : IDisposable
        {
            public ProxyHarness Harness = null!;
            public V6WebSocketOriginHost Origin = null!;
            public string EndpointId = "";

            public SwitchboardDaemon Daemon
            {
                get { return Harness.Daemon!; }
            }

            public GatewayService Gateway
            {
                get
                {
                    System.Reflection.FieldInfo gatewayField = typeof(SwitchboardDaemon).GetField("_GatewayService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    return (GatewayService)gatewayField.GetValue(Daemon)!;
                }
            }

            public Factory Register(Func<WebSocketInterceptorContext, IWebSocketInterceptor> create)
            {
                Factory factory = new Factory(create);
                Daemon.Callbacks.WebSocketInterceptors[Key] = factory;
                return factory;
            }

            public List<IWebSocketConnectionHandle> Connections()
            {
                return Daemon.GetWebSocketConnections(EndpointId);
            }

            public string WsUrl(string path)
            {
                return "ws://127.0.0.1:" + Harness.ProxyPort + path;
            }

            public async Task<ClientWebSocket> ConnectAsync(string path, Action<ClientWebSocketOptions>? options, CancellationToken ct, TimeSpan? timeout = null)
            {
                ClientWebSocket ws = new ClientWebSocket();
                ws.Options.CollectHttpResponseDetails = true;
                options?.Invoke(ws.Options);
                try
                {
                    using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
                        await ws.ConnectAsync(new Uri(WsUrl(path)), cts.Token).ConfigureAwait(false);
                    }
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
                Origin?.Dispose();
            }
        }

        private sealed class Factory : IWebSocketInterceptorFactory
        {
            private readonly Func<WebSocketInterceptorContext, IWebSocketInterceptor> _Create;

            public ConcurrentQueue<WebSocketInterceptorContext> Contexts { get; } = new ConcurrentQueue<WebSocketInterceptorContext>();

            public Factory(Func<WebSocketInterceptorContext, IWebSocketInterceptor> create)
            {
                _Create = create;
            }

            public IWebSocketInterceptor Create(WebSocketInterceptorContext context)
            {
                Contexts.Enqueue(context);
                return _Create(context);
            }
        }

        private sealed class Interceptor : IWebSocketInterceptor
        {
            public Func<WebSocketMessage, CancellationToken, Task<WebSocketVerdict>>? OnClient { get; set; }

            public Func<WebSocketMessage, CancellationToken, Task<WebSocketVerdict>>? OnOrigin { get; set; }

            public Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token)
            {
                return OnClient != null ? OnClient(message, token) : Task.FromResult(WebSocketVerdict.Forward());
            }

            public Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token)
            {
                return OnOrigin != null ? OnOrigin(message, token) : Task.FromResult(WebSocketVerdict.Forward());
            }
        }

        private sealed class FlushCountingStream : MemoryStream
        {
            public int Flushes;

            public override Task FlushAsync(CancellationToken cancellationToken)
            {
                Flushes++;
                return Task.CompletedTask;
            }

            public override void Flush()
            {
                Flushes++;
            }
        }

        // Sums counter measurements of the Switchboard meter with the given name and label values while it is alive.
        private sealed class MetricProbe : IDisposable
        {
            private readonly MeterListener _Listener = new MeterListener();
            private readonly ConcurrentQueue<KeyValuePair<string, Dictionary<string, string>>> _Seen = new ConcurrentQueue<KeyValuePair<string, Dictionary<string, string>>>();

            public MetricProbe()
            {
                _Listener.InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == Switchboard.Core.Telemetry.SwitchboardTelemetry.Meter.Name) listener.EnableMeasurementEvents(instrument);
                };
                _Listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                {
                    Dictionary<string, string> labels = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, object?> tag in tags) labels[tag.Key] = tag.Value?.ToString() ?? "";
                    for (long i = 0; i < value; i++) _Seen.Enqueue(new KeyValuePair<string, Dictionary<string, string>>(instrument.Name, labels));
                });
                _Listener.Start();
            }

            public int Sum(string name, string key1, string value1, string key2, string value2)
            {
                return _Seen.Count(e => e.Key == name
                    && e.Value.TryGetValue(key1, out string? a) && a == value1
                    && e.Value.TryGetValue(key2, out string? b) && b == value2);
            }

            public void Dispose()
            {
                _Listener.Dispose();
            }
        }

        #endregion
    }
}
