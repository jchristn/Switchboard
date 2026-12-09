#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Authentication;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7.1 E8 integration: TCP session handlers over real sockets. A handler that requires a password line and then
    /// relays (<see cref="TcpRelay.PumpAsync"/>); a wrong password; handler and factory failures; an unregistered key
    /// (closed at accept, reported by <c>/config/validate</c>); registration and <c>Callbacks</c> reassignment at run
    /// time; failover on dial; a handler that reconnects to a surviving origin; drain notice and the drain deadline; idle
    /// and lifetime limits; a handler that ignores its token; byte counts and close reasons in session history; SNI and
    /// inbound PROXY headers through a handler; 1,000 concurrent sessions; and the management API field. The Redis cases
    /// (Docker; skipped without it like the other Docker suites) are the E8 acceptance: a RESP handler that answers
    /// <c>AUTH</c>, relays <c>SET</c> and <c>GET</c>, keeps a <c>SUBSCRIBE</c> session alive (25 seconds here; set
    /// <c>SWITCHBOARD_TEST_TCP_HANDLER_SOAK_SECONDS</c> for a longer run, for example 3600), and reconnects to a
    /// surviving Redis when its own stops.
    /// </summary>
    public static partial class V71TcpHandlerSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string IntSuiteId = "V71Int_TcpHandlers";
        private const string AdminToken = "sbadmin";
        private const string Key = "pw";
        private const string Password = "s3cret";
        private const string SoakVariable = "SWITCHBOARD_TEST_TCP_HANDLER_SOAK_SECONDS";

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

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Int("PasswordThenRelay", "A handler that requires a password line and then relays: echo works, the session records the handler's bytes and the relay's end", async (h, ct) =>
                {
                    DelegateTcpSessionHandler handler = PasswordRelay();
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = handler;
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendTextAsync(c, "PASSWORD " + Password + "\n", ct);
                        await ExpectTextAsync(c, "+OK\n", ct);
                        await SendTextAsync(c, "hello", ct);
                        await ExpectTextAsync(c, "hello", ct);
                        c.Shutdown(SocketShutdown.Send);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed after both ends");
                    }

                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ClientFin, r.CloseReason, "the relay's end is the close reason");
                    Check.Equal(TcpOutcomeEnum.Clean, r.Outcome, "clean");
                    Check.Equal(TcpProxyHarness.OriginId(0), r.OriginIdentifier, "origin");
                    Check.Equal(1, r.ConnectAttempts, "one dial");
                    Check.Equal(16L + 5L, r.BytesFromClient, "password line and data read from the client");
                    Check.Equal(4L + 5L, r.BytesToClient, "reply and echo written to the client");
                    Check.Equal("127.0.0.1", r.ClientAddress, "client");
                    Check.True(r.OriginConnectedUtc.HasValue && r.ConnectLatencyMs.HasValue, "connect timings");

                    TcpSessionContext ctx = handler.LastContext!;
                    Check.Equal(TcpProxyHarness.ListenerId, ctx.ListenerId, "listener");
                    Check.Equal(TcpProxyHarness.EndpointId, ctx.EndpointId, "endpoint");
                    Check.Equal(Key, ctx.HandlerKey, "key");
                    Check.Equal(r.ConnectionGUID, ctx.ConnectionId, "connection id");
                    Check.Equal("authenticated", ctx.State as string, "state kept");
                    Check.True(ctx.ClientEndPoint != null && ctx.PeerEndPoint != null && !ctx.ProxyProtocolReceived, "addresses");
                    Check.False(ctx.DrainToken.IsCancellationRequested, "no drain");
                    await Throws<ObjectDisposedException>(() => ctx.DialOriginAsync(), "no dial after the session ended");
                }, handler: Key),

                Int("WrongPassword", "A wrong password gets the handler's reply and a FIN; no origin is dialed; the close reason is HandlerClosed", async (h, ct) =>
                {
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = PasswordRelay();
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendTextAsync(c, "PASSWORD nope\n", ct);
                        await ExpectTextAsync(c, "-ERR\n", ct);
                        Check.True(await EndsWithFinAsync(c, TimeSpan.FromSeconds(10)), "a FIN, not a reset, so the reply is not lost");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.HandlerClosed, r.CloseReason, "reason");
                    Check.Equal(TcpOutcomeEnum.Clean, r.Outcome, "outcome");
                    Check.Equal(0, r.ConnectAttempts, "no dial");
                    Check.True(r.OriginIdentifier == null && r.OriginConnectedUtc == null, "no origin");
                }, handler: Key),

                Int("HandlerThrows", "A handler exception resets the client and records HandlerError (D4)", async (h, ct) =>
                {
                    DelegateTcpSessionHandler handler = new DelegateTcpSessionHandler(async (ctx, token) =>
                    {
                        await ReadLineAsync(ctx.ClientStream, token);
                        throw new InvalidOperationException("handler failed on purpose");
                    });
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = handler;
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendTextAsync(c, "anything\n", ct);
                        Check.True(await IsResetAsync(c, TimeSpan.FromSeconds(10)), "the client sees a reset");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.HandlerError, r.CloseReason, "reason");
                    Check.Equal(TcpOutcomeEnum.ResetOrTimeout, r.Outcome, "outcome");
                    Check.Equal(1, handler.Finished, "ran once");
                }, handler: Key),

                Int("FactoryFails", "A factory that throws or returns null closes the connection with HandlerError", async (h, ct) =>
                {
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = new FailingTcpSessionHandlerFactory(true);
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed (throws)");
                    }
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = new FailingTcpSessionHandlerFactory(false);
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed (null)");
                    }
                    List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, 2);
                    Check.True(rows.All(r => r.CloseReason == TcpCloseReasonEnum.HandlerError && r.ConnectAttempts == 0), "both HandlerError");
                }, handler: Key),

                Int("NotRegistered", "A key with no factory closes each connection at accept, /config/validate warns, and registering the key at run time serves the next connection", async (h, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed at accept");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.HandlerError, r.CloseReason, "reason");
                    Check.Equal(0, r.ConnectAttempts, "no dial");

                    Resp validate = await Api(h, "POST", "/config/validate", null);
                    Check.Equal(200, validate.Status, "validate");
                    using (JsonDocument doc = JsonDocument.Parse(validate.Body))
                    {
                        JsonElement warning = doc.RootElement.GetProperty("warnings").EnumerateArray()
                            .FirstOrDefault(w => w.GetProperty("code").GetString() == "HookHandlerNotRegistered");
                        Check.True(warning.ValueKind == JsonValueKind.Object, "HookHandlerNotRegistered warning: " + validate.Body);
                        Check.Equal(TcpProxyHarness.EndpointId, warning.GetProperty("endpoint").GetString(), "names the endpoint");
                        Check.Equal("Handler", warning.GetProperty("field").GetString(), "names the field");
                        Check.Equal("TcpSession", warning.GetProperty("hook").GetString(), "names the hook");
                        Check.Equal(Key, warning.GetProperty("handler").GetString(), "names the key");
                        Check.True(doc.RootElement.GetProperty("valid").GetBoolean(), "a warning, not an error");
                    }

                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = PasswordRelay();
                    await PasswordEchoAsync(h, "late", ct);
                    Resp again = await Api(h, "POST", "/config/validate", null);
                    Check.False(again.Body.Contains("HookHandlerNotRegistered", StringComparison.Ordinal), "warning gone once registered");
                }, handler: Key),

                Int("CallbacksReassigned", "Assigning a new Callbacks instance applies to the next connection; removing a key fails closed again", async (h, ct) =>
                {
                    SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
                    callbacks.TcpSessionHandlers[Key] = PasswordRelay();
                    h.Daemon.Callbacks = callbacks;
                    await PasswordEchoAsync(h, "one", ct);
                    h.Daemon.Callbacks = null!;
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed: the empty instance has no handler");
                    }
                    List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, 2);
                    Check.Equal(1, rows.Count(x => x.CloseReason == TcpCloseReasonEnum.HandlerError), "one fail-closed connection");
                }, handler: Key),

                Int("FailoverOnDial", "DialOriginAsync fails over from a refusing origin to the next; both attempts are counted", async (h, ct) =>
                {
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = PasswordRelay();
                    h.Origins[0].Dispose();
                    await PasswordEchoAsync(h, "failover", ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpProxyHarness.OriginId(1), r.OriginIdentifier, "served by the second origin");
                    Check.Equal(2, r.ConnectAttempts, "the refused attempt counts");
                }, origins: 2, handler: Key),

                Int("NoOriginReachable", "A dial that reaches no origin throws TcpOriginDialException; uncaught, it becomes the session's close reason", async (h, ct) =>
                {
                    DelegateTcpSessionHandler handler = PasswordRelay();
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = handler;
                    h.Origins[0].Dispose();
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendTextAsync(c, "PASSWORD " + Password + "\n", ct);
                        await ExpectTextAsync(c, "+OK\n", ct);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(10)), "closed");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ConnectRefused, r.CloseReason, "the dial's reason");
                    Check.Equal(TcpOutcomeEnum.DialFailure, r.Outcome, "outcome");
                }, handler: Key),

                Int("ReconnectAfterOriginStops", "A handler that loses its origin dials again and reaches the surviving one; the session names the last origin", async (h, ct) =>
                {
                    ConcurrentQueue<string> used = new ConcurrentQueue<string>();
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = LineForwarder(used);
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendTextAsync(c, "first\n", ct);
                        await ExpectTextAsync(c, "first\n", ct);
                        string firstOrigin = used.Single();
                        int index = firstOrigin == TcpProxyHarness.OriginId(0) ? 0 : 1;
                        h.Origins[index].Dispose();
                        await SendTextAsync(c, "second\n", ct);
                        await ExpectTextAsync(c, "second\n", ct);
                        Check.True(used.Last() != firstOrigin, "dialed the other origin");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(used.Last(), r.OriginIdentifier, "the last origin is recorded");
                    Check.True(r.ConnectAttempts >= 2, "every dial counted");
                    Check.Equal(TcpCloseReasonEnum.HandlerClosed, r.CloseReason, "the handler ended the session at the client's end");
                }, origins: 2, handler: Key),

                Int("DrainNotifiesHandler", "An origin drain cancels DrainToken first; a handler that says goodbye and returns closes with HandlerClosed before the deadline", async (h, ct) =>
                {
                    TaskCompletionSource<DateTime?> deadline = new TaskCompletionSource<DateTime?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = new DelegateTcpSessionHandler(async (ctx, token) =>
                    {
                        await using (TcpOriginConnection origin = await ctx.DialOriginAsync(token))
                        {
                            await WriteTextAsync(ctx.ClientStream, "READY\n", token);
                            await Task.Delay(Timeout.Infinite, ctx.DrainToken).ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                            deadline.TrySetResult(ctx.DrainDeadlineUtc);
                            await WriteTextAsync(ctx.ClientStream, "BYE\n", token);
                        }
                    });
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await ExpectTextAsync(c, "READY\n", ct);
                        Resp drain = await Api(h, "POST", "/origins/" + TcpProxyHarness.OriginId(0) + "/drain", null);
                        Check.True(drain.Status == 200 || drain.Status == 202, "drain accepted: " + drain.Status);
                        await ExpectTextAsync(c, "BYE\n", ct);
                        Check.True(await EndsWithFinAsync(c, TimeSpan.FromSeconds(10)), "closed with a FIN");
                    }
                    Check.True((await deadline.Task.WaitAsync(TimeSpan.FromSeconds(10), ct)).HasValue, "the deadline was known");
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.HandlerClosed, r.CloseReason, "the handler ended it");
                }, handler: Key, configure: s => s.TcpEndpoints[0].DrainTimeoutMs = 20000),

                Int("DrainClosesAtDeadline", "A handler that ignores the drain notice is closed at the drain deadline with Drained and a FIN", async (h, ct) =>
                {
                    DelegateTcpSessionHandler handler = PasswordRelay();
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = handler;
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendTextAsync(c, "PASSWORD " + Password + "\n", ct);
                        await ExpectTextAsync(c, "+OK\n", ct);
                        Stopwatch sw = Stopwatch.StartNew();
                        Resp drain = await Api(h, "POST", "/origins/" + TcpProxyHarness.OriginId(0) + "/drain", null);
                        Check.True(drain.Status == 200 || drain.Status == 202, "drain accepted");
                        Check.True(await EndsWithFinAsync(c, TimeSpan.FromSeconds(15)), "closed with a FIN");
                        Check.True(sw.Elapsed >= TimeSpan.FromMilliseconds(700), "not before the deadline (" + sw.ElapsedMilliseconds + " ms)");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.Drained, r.CloseReason, "reason");
                    await WaitFor(() => handler.Finished == 1, "the handler to return");
                }, handler: Key),

                Int("IdleTimeout", "IdleTimeoutMs closes a handler session with no traffic; the handler's token is cancelled", async (h, ct) =>
                {
                    DelegateTcpSessionHandler handler = PasswordRelay();
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = handler;
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendTextAsync(c, "PASSWORD " + Password + "\n", ct);
                        await ExpectTextAsync(c, "+OK\n", ct);
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(15)), "closed when idle");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.IdleTimeout, r.CloseReason, "reason");
                    await WaitFor(() => handler.Finished == 1, "the handler to return");
                }, handler: Key, configure: s => s.TcpEndpoints[0].IdleTimeoutMs = 1000),

                Int("LifetimeLimit", "MaxConnectionLifetimeMs closes a busy handler session", async (h, ct) =>
                {
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = PasswordRelay();
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        await SendTextAsync(c, "PASSWORD " + Password + "\n", ct);
                        await ExpectTextAsync(c, "+OK\n", ct);
                        Stopwatch sw = Stopwatch.StartNew();
                        bool closed = false;
                        while (sw.Elapsed < TimeSpan.FromSeconds(15) && !closed)
                        {
                            try
                            {
                                await SendTextAsync(c, "x", ct);
                                await ExpectTextAsync(c, "x", ct);
                                await Task.Delay(100, ct);
                            }
                            catch (Exception e) when (e is SocketException || e is InvalidOperationException)
                            {
                                closed = true;
                            }
                        }
                        Check.True(closed, "closed while busy");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.LifetimeExceeded, r.CloseReason, "reason");
                }, handler: Key, configure: s => s.TcpEndpoints[0].MaxConnectionLifetimeMs = 1500),

                Int("HandlerIgnoresToken", "A handler that ignores its token is forced: its sockets are reset after the grace period and the session is recorded", async (h, ct) =>
                {
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = new DelegateTcpSessionHandler(async (ctx, token) =>
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None);
                    });
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        Check.True(await IsClosedAsync(c, TimeSpan.FromSeconds(15)), "closed");
                    }
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.IdleTimeout, r.CloseReason, "the proxy's reason");
                }, handler: Key, configure: s => s.TcpEndpoints[0].IdleTimeoutMs = 500),

                Int("ClientResetUnderRelay", "A client reset under TcpRelay.PumpAsync resets the origin side too and records ClientRst", async (h, ct) =>
                {
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = PasswordRelay();
                    Socket c = await h.ConnectAsync(ct);
                    await SendTextAsync(c, "PASSWORD " + Password + "\n", ct);
                    await ExpectTextAsync(c, "+OK\n", ct);
                    await SendTextAsync(c, "y", ct);
                    await ExpectTextAsync(c, "y", ct);
                    c.LingerState = new LingerOption(true, 0);
                    c.Close();
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.ClientRst, r.CloseReason, "reason");
                }, handler: Key),

                Int("SniThroughHandler", "With CaptureSni, the server name of a ClientHello the handler reads is captured and recorded", async (h, ct) =>
                {
                    DelegateTcpSessionHandler handler = new DelegateTcpSessionHandler(async (ctx, token) =>
                    {
                        await using (TcpOriginConnection origin = await ctx.DialOriginAsync(token))
                        {
                            await TcpRelay.PumpAsync(ctx.ClientStream, origin.Stream, token);
                        }
                    });
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = handler;
                    await TlsAttemptAsync(h, "Shop.Example.Test", ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal("shop.example.test", r.SniHostname, "server name");
                    Check.Equal("shop.example.test", handler.LastContext!.Sni, "on the context");
                }, handler: Key),

                Int("ProxyHeaderThroughHandler", "An inbound PROXY header is removed before the handler, the context carries the claimed client, and DialOriginAsync sends it on", async (h, ct) =>
                {
                    DelegateTcpSessionHandler handler = PasswordRelay();
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = handler;
                    IPEndPoint claimed = new IPEndPoint(IPAddress.Parse("198.51.100.7"), 51234);
                    IPEndPoint destination = new IPEndPoint(IPAddress.Parse("203.0.113.1"), 6379);
                    using (Socket c = await h.ConnectAsync(ct))
                    {
                        byte[] header = ProxyProtocolV2.Build(claimed, destination, "edge");
                        await SendAllAsync(c, header.Concat(Encoding.ASCII.GetBytes("PASSWORD " + Password + "\n")).ToArray(), ct);
                        await ExpectTextAsync(c, "+OK\n", ct);
                        await SendTextAsync(c, "z", ct);
                        await ExpectTextAsync(c, "z", ct);
                    }
                    TcpSessionContext ctx = handler.LastContext!;
                    Check.Equal(claimed.ToString(), ctx.ClientEndPoint!.ToString(), "claimed client");
                    Check.True(ctx.ProxyProtocolReceived, "received");
                    Check.Equal("127.0.0.1", ctx.PeerEndPoint!.Address.ToString(), "peer is the balancer");
                    byte[]? captured = null;
                    await WaitFor(() => (captured = h.Origins[0].CapturedHeaders.FirstOrDefault(b => b.Length > 0)) != null, "the origin header");
                    Check.Equal(ProxyProtocolV2ParseResultEnum.Complete, ProxyProtocolV2.TryParse(captured, out ProxyProtocolV2Header? outbound), "outbound header");
                    Check.Equal(claimed.ToString(), outbound!.Source!.ToString(), "sent on");
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(16L + 1L, r.BytesFromClient, "the inbound header is not client bytes");
                }, handler: Key, configure: s =>
                {
                    TcpListenerSettings l = s.Listeners.Tcp[0];
                    l.AcceptProxyProtocol = TcpAcceptProxyProtocolEnum.V2;
                    l.TrustedProxies = new List<string> { "127.0.0.1" };
                    s.TcpEndpoints[0].ProxyProtocol = TcpProxyProtocolEnum.V2;
                }, configureOrigin: o => o.Handler = o.CaptureProxyHeaderThenEchoAsync),

                Int("OptionalHeaderPrefix", "With V2Optional and no header, the bytes read while looking for one reach the handler first", async (h, ct) =>
                {
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = PasswordRelay();
                    await PasswordEchoAsync(h, "prefix", ct);
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.False(r.ProxyProtocolReceived, "no header");
                    Check.Equal(16L + 6L, r.BytesFromClient, "every client byte counted once");
                }, handler: Key, configure: s =>
                {
                    TcpListenerSettings l = s.Listeners.Tcp[0];
                    l.AcceptProxyProtocol = TcpAcceptProxyProtocolEnum.V2Optional;
                    l.TrustedProxies = new List<string> { "127.0.0.1" };
                }),

                Int("Concurrent1000", "1,000 concurrent handler sessions authenticate and relay; every one is recorded", async (h, ct) =>
                {
                    h.Daemon.Callbacks.TcpSessionHandlers[Key] = PasswordRelay();
                    const int count = 1000;
                    List<Socket> sockets = new List<Socket>();
                    try
                    {
                        SemaphoreSlim connectGate = new SemaphoreSlim(100);
                        Task<Socket>[] connects = Enumerable.Range(0, count).Select(async i =>
                        {
                            await connectGate.WaitAsync(ct);
                            try
                            {
                                Socket s = await h.ConnectAsync(ct);
                                await SendTextAsync(s, "PASSWORD " + Password + "\n", ct);
                                await ExpectTextAsync(s, "+OK\n", ct);
                                return s;
                            }
                            finally
                            {
                                connectGate.Release();
                            }
                        }).ToArray();
                        sockets.AddRange(await Task.WhenAll(connects));
                        await WaitFor(() => h.Daemon.TcpProxy.OpenConnections >= count, "1,000 open sessions");
                        await Task.WhenAll(sockets.Select(async (s, i) =>
                        {
                            string text = "m" + i;
                            await SendTextAsync(s, text, ct);
                            await ExpectTextAsync(s, text, ct);
                            s.Shutdown(SocketShutdown.Send);
                        }));
                    }
                    finally
                    {
                        foreach (Socket s in sockets) s.Dispose();
                    }
                    List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, count, 60);
                    Check.Equal(count, rows.Count, "every session recorded");
                    Check.True(rows.All(x => x.OriginIdentifier == TcpProxyHarness.OriginId(0)), "all relayed");
                }, handler: Key, configure: s => s.Listeners.Tcp[0].Backlog = 2048),

                Int("ApiField", "The management API stores and returns Handler, and rejects an invalid key", async (h, ct) =>
                {
                    Resp got = await Api(h, "GET", "/tcp-endpoints/" + TcpProxyHarness.EndpointId, null);
                    Check.Equal(200, got.Status, "get");
                    Check.True(got.Body.Contains("\"Handler\": \"" + Key + "\"", StringComparison.Ordinal) || got.Body.Contains("\"Handler\":\"" + Key + "\"", StringComparison.Ordinal), "settings-file endpoint reports its key: " + got.Body);

                    string body = "{\"Identifier\":\"api-ep\",\"Listener\":\"tcp-api\",\"OriginServers\":[\"" + TcpProxyHarness.OriginId(0) + "\"],\"Handler\":\"HANDLER\"}";
                    Resp invalid = await Api(h, "POST", "/tcp-endpoints", body.Replace("HANDLER", "has space"));
                    Check.Equal(400, invalid.Status, "invalid key refused");
                    Check.True(invalid.Body.Contains("TcpEndpointHandlerInvalid", StringComparison.Ordinal), "code: " + invalid.Body);

                    Resp created = await Api(h, "POST", "/tcp-endpoints", body.Replace("HANDLER", " resp-auth "));
                    Check.Equal(201, created.Status, "create: " + created.Body);
                    TcpEndpointConfig? stored = await h.Daemon.Client.TcpEndpoints.GetByIdentifierAsync("api-ep");
                    Check.Equal("resp-auth", stored!.Handler, "trimmed and stored");
                    Resp fetched = await Api(h, "GET", "/tcp-endpoints/api-ep", null);
                    using (JsonDocument doc = JsonDocument.Parse(fetched.Body))
                    {
                        Check.Equal("resp-auth", doc.RootElement.GetProperty("Handler").GetString(), "returned");
                    }
                }, handler: Key, configure: s => s.Listeners.Tcp.Add(new TcpListenerSettings { Id = "tcp-api", IpAddress = "127.0.0.1", Port = TestPorts.Next() })),

                Pump("PumpAsyncHalfClose", "TcpRelay.PumpAsync on plain network streams passes a FIN on and keeps the other direction; returns the side that ended first", async ct =>
                {
                    using (SocketPair client = await SocketPair.CreateAsync(ct))
                    using (SocketPair origin = await SocketPair.CreateAsync(ct))
                    using (NetworkStream clientStream = new NetworkStream(client.Server, false))
                    using (NetworkStream originStream = new NetworkStream(origin.Client, false))
                    {
                        Task<TcpCloseReasonEnum> pump = TcpRelay.PumpAsync(clientStream, originStream, ct);
                        await SendTextAsync(client.Client, "up", ct);
                        await ExpectTextAsync(origin.Server, "up", ct);
                        client.Client.Shutdown(SocketShutdown.Send);
                        Check.True(await EndsWithFinAsync(origin.Server, TimeSpan.FromSeconds(10)), "the FIN reached the origin");
                        await SendTextAsync(origin.Server, "down", ct);
                        await ExpectTextAsync(client.Client, "down", ct);
                        origin.Server.Shutdown(SocketShutdown.Send);
                        Check.Equal(TcpCloseReasonEnum.ClientFin, await pump.WaitAsync(TimeSpan.FromSeconds(10), ct), "client ended first");
                    }
                }),

                Pump("PumpAsyncReset", "TcpRelay.PumpAsync resets both sides when one resets, and returns that side", async ct =>
                {
                    using (SocketPair client = await SocketPair.CreateAsync(ct))
                    using (SocketPair origin = await SocketPair.CreateAsync(ct))
                    using (NetworkStream clientStream = new NetworkStream(client.Server, false))
                    using (NetworkStream originStream = new NetworkStream(origin.Client, false))
                    {
                        Task<TcpCloseReasonEnum> pump = TcpRelay.PumpAsync(clientStream, originStream, ct);
                        origin.Server.LingerState = new LingerOption(true, 0);
                        origin.Server.Close();
                        Check.Equal(TcpCloseReasonEnum.OriginRst, await pump.WaitAsync(TimeSpan.FromSeconds(10), ct), "origin reset");
                        Check.True(await IsResetAsync(client.Client, TimeSpan.FromSeconds(10)), "the client side was reset too");
                    }
                }),

                Redis("RespAuthSetGet", "Redis: the RESP handler refuses commands before AUTH, checks the password, then relays SET, GET, and PING", async (h, factory, redis, ct) =>
                {
                    using (RespConnection c = await RespConnection.OpenAsync(h, ct))
                    {
                        Check.Equal("-NOAUTH Authentication required.", (await c.CallAsync(ct, "GET", "k")).TrimEnd(), "NOAUTH before AUTH");
                        Check.True((await c.CallAsync(ct, "AUTH", "wrong")).StartsWith("-WRONGPASS", StringComparison.Ordinal), "wrong password");
                        Check.Equal("+OK", (await c.CallAsync(ct, "AUTH", Password)).TrimEnd(), "AUTH");
                        Check.Equal("+OK", (await c.CallAsync(ct, "SET", "e8:key", "value-1")).TrimEnd(), "SET");
                        Check.Equal("$7\r\nvalue-1", (await c.CallAsync(ct, "GET", "e8:key")).TrimEnd(), "GET");
                        Check.Equal("+PONG", (await c.CallAsync(ct, "PING")).TrimEnd(), "PING");
                        Check.Equal("+OK", (await c.CallAsync(ct, "QUIT")).TrimEnd(), "QUIT");
                    }
                    Check.Equal("$7\r\nvalue-1", (await DirectAsync(redis[0].Endpoint, ct, "GET", "e8:key")).TrimEnd(), "the value is in Redis");
                    TcpSessionRecord r = await SingleAsync(h);
                    Check.Equal(TcpCloseReasonEnum.HandlerClosed, r.CloseReason, "QUIT ends the session");
                    Check.Equal(1, r.ConnectAttempts, "one dial");
                }, 1),

                Redis("RespSubscribeKeepAlive", "Redis: a SUBSCRIBE session stays open and receives every message for 25 seconds (an hour with " + SoakVariable + "=3600)", async (h, factory, redis, ct) =>
                {
                    int seconds = SoakSeconds() ?? 25;
                    using (RespConnection c = await RespConnection.OpenAsync(h, ct))
                    {
                        Check.Equal("+OK", (await c.CallAsync(ct, "AUTH", Password)).TrimEnd(), "AUTH");
                        RespFrame confirm = await c.SubscribeAsync(ct, "e8-news");
                        Check.Equal("subscribe", confirm.Items![0], "subscribed");
                        Stopwatch sw = Stopwatch.StartNew();
                        int n = 0;
                        while (sw.Elapsed < TimeSpan.FromSeconds(seconds))
                        {
                            await Task.Delay(TimeSpan.FromSeconds(Math.Min(5, seconds)), ct);
                            string text = "tick-" + n++;
                            await DirectAsync(redis[0].Endpoint, ct, "PUBLISH", "e8-news", text);
                            RespFrame message = await c.ReadAsync(ct);
                            Check.Equal("message", message.Items![0], "a message");
                            Check.Equal(text, message.Items[2], "its payload");
                        }
                        Check.True(n >= 5, "at least five messages over the session");
                    }
                }, 1),

                Redis("RespReconnect", "Redis: when the session's Redis stops, the handler reconnects to the surviving one, subscribes again, and relays SET and GET", async (h, factory, redis, ct) =>
                {
                    using (RespConnection sub = await RespConnection.OpenAsync(h, ct))
                    using (RespConnection cmd = await RespConnection.OpenAsync(h, ct))
                    {
                        Check.Equal("+OK", (await sub.CallAsync(ct, "AUTH", Password)).TrimEnd(), "AUTH subscriber");
                        await sub.SubscribeAsync(ct, "e8-failover");
                        Check.Equal("+OK", (await cmd.CallAsync(ct, "AUTH", Password)).TrimEnd(), "AUTH commands");
                        Check.Equal("+PONG", (await cmd.CallAsync(ct, "PING")).TrimEnd(), "PING before");

                        // Both sessions alternate over the two origins (round robin); stop the first origin.
                        RedisContainer stopped = redis[0];
                        RedisContainer survivor = redis[1];
                        int before = factory.Reconnects;
                        stopped.Stop();
                        await WaitFor(() => factory.Reconnects > before, "a session to reconnect", 60);

                        // Until each session noticed, a command could go to the stopped origin and be lost; retry.
                        string? got = null;
                        Stopwatch sw = Stopwatch.StartNew();
                        while (got == null && sw.Elapsed < TimeSpan.FromSeconds(60))
                        {
                            try
                            {
                                if ((await cmd.CallAsync(ct, "SET", "e8:after", "v2", TimeSpan.FromSeconds(3))).StartsWith("+OK", StringComparison.Ordinal))
                                    got = await cmd.CallAsync(ct, "GET", "e8:after", TimeSpan.FromSeconds(3));
                            }
                            catch (TimeoutException)
                            {
                            }
                        }
                        Check.Equal("$2\r\nv2", got?.TrimEnd(), "SET and GET through the surviving origin");
                        Check.Equal("$2\r\nv2", (await DirectAsync(survivor.Endpoint, ct, "GET", "e8:after")).TrimEnd(), "stored in the survivor");

                        RespFrame? message = null;
                        sw.Restart();
                        while (message == null && sw.Elapsed < TimeSpan.FromSeconds(60))
                        {
                            await DirectAsync(survivor.Endpoint, ct, "PUBLISH", "e8-failover", "after-stop");
                            try
                            {
                                message = await sub.ReadAsync(ct, TimeSpan.FromSeconds(2));
                            }
                            catch (TimeoutException)
                            {
                            }
                        }
                        Check.True(message != null, "the subscriber gets messages from the survivor");
                        Check.Equal("message", message!.Items![0], "a message, not a repeated subscribe confirmation");
                        Check.Equal("after-stop", message.Items[2], "payload");
                    }
                    List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, 2);
                    Check.True(rows.Any(r => r.ConnectAttempts >= 2), "a session dialed more than once");
                    Check.True(rows.All(r => r.OriginIdentifier == "redis-2"), "each session ends on the survivor");
                }, 2)
            };

            return new TestSuiteDescriptor(suiteId: IntSuiteId, displayName: "v7.1 E8 TCP session handlers (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Int(
            string caseId,
            string displayName,
            Func<TcpProxyHarness, CancellationToken, Task> body,
            int origins = 1,
            string? handler = null,
            Action<SwitchboardSettings>? configure = null,
            Action<TcpTestOrigin>? configureOrigin = null)
        {
            Action<SwitchboardSettings> all = s =>
            {
                s.TcpEndpoints[0].Handler = handler;
                configure?.Invoke(s);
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

        private static TestCaseDescriptor Pump(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId: IntSuiteId, caseId: caseId, displayName: displayName, executeAsync: body);
        }

        // A daemon whose TCP endpoint relays through RespAuthHandler to Redis containers redis-1, redis-2, ...
        private static TestCaseDescriptor Redis(
            string caseId,
            string displayName,
            Func<TcpProxyHarness, RespAuthHandler, List<RedisContainer>, CancellationToken, Task> body,
            int redisCount)
        {
            string? skip = CacheStoreFixture.SkipReason;
            if (skip == null && caseId == "RespSubscribeKeepAlive" && SoakSeconds() == null && Environment.GetEnvironmentVariable("SWITCHBOARD_SKIP_SLOW_TESTS") == "1")
                skip = "SWITCHBOARD_SKIP_SLOW_TESTS=1";
            return new TestCaseDescriptor(
                suiteId: IntSuiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: async ct =>
                {
                    List<RedisContainer> redis = new List<RedisContainer>();
                    try
                    {
                        for (int i = 0; i < redisCount; i++) redis.Add(new RedisContainer("r" + (i + 1)));
                        Action<SwitchboardSettings> configure = s =>
                        {
                            s.TcpEndpoints[0].OriginServers.Clear();
                            for (int i = 0; i < redis.Count; i++)
                            {
                                string id = "redis-" + (i + 1);
                                s.Origins.Add(new OriginServer
                                {
                                    Identifier = id,
                                    Name = id,
                                    Hostname = "127.0.0.1",
                                    Port = redis[i].Port,
                                    Type = OriginTypeEnum.Tcp,
                                    HealthCheckIntervalMs = 1000,
                                    HealthyThreshold = 1,
                                    UnhealthyThreshold = 1,
                                    MaxParallelRequests = 5000
                                });
                                s.TcpEndpoints[0].OriginServers.Add(id);
                            }
                            s.TcpEndpoints[0].Handler = "resp-auth";
                            s.TcpEndpoints[0].ConnectTimeoutMs = 2000;
                        };
                        using (TcpProxyHarness h = new TcpProxyHarness(0, true, configure))
                        {
                            h.Start();
                            RespAuthHandler factory = new RespAuthHandler(Password);
                            h.Daemon.Callbacks.TcpSessionHandlers["resp-auth"] = factory;
                            await body(h, factory, redis, ct).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        foreach (RedisContainer r in redis) r.Dispose();
                    }
                },
                tags: null,
                skipReason: skip);
        }

        private static int? SoakSeconds()
        {
            string? value = Environment.GetEnvironmentVariable(SoakVariable);
            if (Int32.TryParse(value, out int seconds) && seconds > 0) return seconds;
            return null;
        }

        // The E8.8 test handler: a password line, then a plain relay.
        private static DelegateTcpSessionHandler PasswordRelay()
        {
            return new DelegateTcpSessionHandler(async (ctx, token) =>
            {
                string? line = await ReadLineAsync(ctx.ClientStream, token).ConfigureAwait(false);
                if (line != "PASSWORD " + Password)
                {
                    await WriteTextAsync(ctx.ClientStream, "-ERR\n", token).ConfigureAwait(false);
                    return;
                }
                ctx.State = "authenticated";
                await WriteTextAsync(ctx.ClientStream, "+OK\n", token).ConfigureAwait(false);
                await using (TcpOriginConnection origin = await ctx.DialOriginAsync(token).ConfigureAwait(false))
                {
                    await TcpRelay.PumpAsync(ctx.ClientStream, origin.Stream, token).ConfigureAwait(false);
                }
            });
        }

        // Forwards each line to an echo origin and its answer back; dials again when the origin is lost.
        private static DelegateTcpSessionHandler LineForwarder(ConcurrentQueue<string> used)
        {
            return new DelegateTcpSessionHandler(async (ctx, token) =>
            {
                TcpOriginConnection? origin = null;
                try
                {
                    while (true)
                    {
                        string? line = await ReadLineAsync(ctx.ClientStream, token).ConfigureAwait(false);
                        if (line == null) return;
                        for (int attempt = 0; ; attempt++)
                        {
                            if (origin == null)
                            {
                                origin = await ctx.DialOriginAsync(token).ConfigureAwait(false);
                                used.Enqueue(origin.OriginId);
                            }
                            try
                            {
                                await WriteTextAsync(origin.Stream, line + "\n", token).ConfigureAwait(false);
                                string? back = await ReadLineAsync(origin.Stream, token).ConfigureAwait(false);
                                if (back == null) throw new IOException("the origin ended its stream");
                                await WriteTextAsync(ctx.ClientStream, back + "\n", token).ConfigureAwait(false);
                                break;
                            }
                            catch (IOException) when (attempt < 5)
                            {
                                await origin.DisposeAsync().ConfigureAwait(false);
                                origin = null;
                            }
                        }
                    }
                }
                finally
                {
                    if (origin != null) await origin.DisposeAsync().ConfigureAwait(false);
                }
            });
        }

        private static async Task PasswordEchoAsync(TcpProxyHarness h, string text, CancellationToken token)
        {
            using (Socket c = await h.ConnectAsync(token).ConfigureAwait(false))
            {
                await SendTextAsync(c, "PASSWORD " + Password + "\n", token).ConfigureAwait(false);
                await ExpectTextAsync(c, "+OK\n", token).ConfigureAwait(false);
                await SendTextAsync(c, text, token).ConfigureAwait(false);
                await ExpectTextAsync(c, text, token).ConfigureAwait(false);
                c.Shutdown(SocketShutdown.Send);
                await IsClosedAsync(c, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
        }

        private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken token)
        {
            List<byte> bytes = new List<byte>();
            byte[] one = new byte[1];
            while (true)
            {
                int read = await stream.ReadAsync(one.AsMemory(0, 1), token).ConfigureAwait(false);
                if (read == 0) return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
                if (one[0] == (byte)'\n') return Encoding.ASCII.GetString(bytes.ToArray());
                bytes.Add(one[0]);
            }
        }

        private static async Task WriteTextAsync(Stream stream, string text, CancellationToken token)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(text), token).ConfigureAwait(false);
        }

        private static Task SendTextAsync(Socket s, string text, CancellationToken token)
        {
            return SendAllAsync(s, Encoding.ASCII.GetBytes(text), token);
        }

        private static async Task SendAllAsync(Socket s, byte[] data, CancellationToken token)
        {
            int sent = 0;
            while (sent < data.Length) sent += await s.SendAsync(new ArraySegment<byte>(data, sent, data.Length - sent), SocketFlags.None, token).ConfigureAwait(false);
        }

        private static async Task ExpectTextAsync(Socket s, string expected, CancellationToken token)
        {
            byte[] want = Encoding.ASCII.GetBytes(expected);
            byte[] back = new byte[want.Length];
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(15));
                int got = await TcpTestOrigin.ReadAtMostAsync(s, back, back.Length, cts.Token).ConfigureAwait(false);
                if (got != want.Length) throw new InvalidOperationException("connection closed after " + got + " of " + want.Length + " bytes waiting for '" + expected.Trim() + "'");
            }
            if (!back.SequenceEqual(want)) throw new InvalidOperationException("expected '" + expected.Trim() + "', got '" + Encoding.ASCII.GetString(back).Trim() + "'");
        }

        // True when the peer closed (end of stream or reset) within the timeout.
        private static async Task<bool> IsClosedAsync(Socket s, TimeSpan timeout)
        {
            return await CloseKindAsync(s, timeout).ConfigureAwait(false) != 0;
        }

        // True when the peer ended its stream with a FIN (not a reset) within the timeout.
        private static async Task<bool> EndsWithFinAsync(Socket s, TimeSpan timeout)
        {
            return await CloseKindAsync(s, timeout).ConfigureAwait(false) == 1;
        }

        // True when the connection was reset within the timeout.
        private static async Task<bool> IsResetAsync(Socket s, TimeSpan timeout)
        {
            return await CloseKindAsync(s, timeout).ConfigureAwait(false) == 2;
        }

        // 1 for a FIN, 2 for a reset, 0 when still open at the timeout.
        private static async Task<int> CloseKindAsync(Socket s, TimeSpan timeout)
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(timeout))
            {
                byte[] buffer = new byte[4096];
                try
                {
                    while (true)
                    {
                        int n = await s.ReceiveAsync(buffer, SocketFlags.None, cts.Token).ConfigureAwait(false);
                        if (n == 0) return 1;
                    }
                }
                catch (SocketException)
                {
                    return 2;
                }
                catch (ObjectDisposedException)
                {
                    return 2;
                }
                catch (OperationCanceledException)
                {
                    return 0;
                }
            }
        }

        // A TLS client handshake through the proxy to the echo origin; the handshake fails, then the client closes.
        private static async Task TlsAttemptAsync(TcpProxyHarness h, string serverName, CancellationToken token)
        {
            using (Socket c = await h.ConnectAsync(token).ConfigureAwait(false))
            using (NetworkStream stream = new NetworkStream(c, false))
            using (SslStream ssl = new SslStream(stream, true, (sender, cert, chain, errors) => true))
            {
                try
                {
                    using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(5));
                        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = serverName }, cts.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is AuthenticationException || e is IOException || e is OperationCanceledException)
                {
                    // Expected: the echo origin is not a TLS server.
                }
                try { c.Shutdown(SocketShutdown.Send); } catch (SocketException) { }
                await IsClosedAsync(c, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
        }

        private static async Task<TcpSessionRecord> SingleAsync(TcpProxyHarness h)
        {
            List<TcpSessionRecord> rows = await WaitForSessionsAsync(h, 1).ConfigureAwait(false);
            if (rows.Count != 1) throw new InvalidOperationException("expected one session, found " + rows.Count);
            return rows[0];
        }

        private static async Task<List<TcpSessionRecord>> WaitForSessionsAsync(TcpProxyHarness h, int count, int seconds = 30)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (true)
            {
                await h.Daemon.TcpProxy.Sessions!.FlushAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                EnumerationResult<TcpSessionRecord> page = await h.Daemon.Client.TcpSessions.EnumerateAsync(new TcpSessionEnumerationQuery { MaxResults = 1000 }).ConfigureAwait(false);
                if (page.Objects.Count >= count) return page.Objects;
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for " + count + " sessions, found " + page.Objects.Count);
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        private static async Task WaitFor(Func<bool> condition, string what, int seconds = 20)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for: " + what);
                await Task.Delay(50).ConfigureAwait(false);
            }
        }

        private static async Task Throws<T>(Func<Task> action, string what) where T : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (T)
            {
                return;
            }
            throw new InvalidOperationException("expected " + typeof(T).Name + ": " + what);
        }

        // One command to a Redis server directly (not through the proxy); returns its reply as text.
        private static async Task<string> DirectAsync(string endpoint, CancellationToken token, params string[] command)
        {
            string[] parts = endpoint.Split(':');
            using (Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                await s.ConnectAsync(new IPEndPoint(IPAddress.Parse(parts[0]), Int32.Parse(parts[1])), token).ConfigureAwait(false);
                using (NetworkStream stream = new NetworkStream(s, false))
                {
                    await stream.WriteAsync(RespReader.Command(command), token).ConfigureAwait(false);
                    RespReader reader = new RespReader(stream);
                    using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(10));
                        RespFrame? frame = await reader.ReadFrameAsync(cts.Token).ConfigureAwait(false);
                        return frame == null ? "" : Encoding.UTF8.GetString(frame.Raw);
                    }
                }
            }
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

        // Two connected loopback sockets.
        private sealed class SocketPair : IDisposable
        {
            public Socket Client { get; private set; } = null!;

            public Socket Server { get; private set; } = null!;

            public static async Task<SocketPair> CreateAsync(CancellationToken token)
            {
                using (Socket listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    listener.Listen(1);
                    Socket client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    Task<Socket> accept = listener.AcceptAsync(token).AsTask();
                    await client.ConnectAsync(listener.LocalEndPoint!, token).ConfigureAwait(false);
                    return new SocketPair { Client = client, Server = await accept.ConfigureAwait(false) };
                }
            }

            public void Dispose()
            {
                Client.Dispose();
                Server.Dispose();
            }
        }

        // A RESP client connection to the proxy.
        private sealed class RespConnection : IDisposable
        {
            private Socket _Socket = null!;
            private NetworkStream _Stream = null!;
            private RespReader _Reader = null!;

            public static async Task<RespConnection> OpenAsync(TcpProxyHarness h, CancellationToken token)
            {
                Socket socket = await h.ConnectAsync(token).ConfigureAwait(false);
                NetworkStream stream = new NetworkStream(socket, false);
                return new RespConnection { _Socket = socket, _Stream = stream, _Reader = new RespReader(stream) };
            }

            public Task<string> CallAsync(CancellationToken token, params string[] command)
            {
                return CallAsync(token, command[0], command.Skip(1).ToArray(), TimeSpan.FromSeconds(15));
            }

            public Task<string> CallAsync(CancellationToken token, string name, string argument, TimeSpan timeout)
            {
                return CallAsync(token, name, new[] { argument }, timeout);
            }

            public Task<string> CallAsync(CancellationToken token, string name, string first, string second, TimeSpan timeout)
            {
                return CallAsync(token, name, new[] { first, second }, timeout);
            }

            public async Task<RespFrame> SubscribeAsync(CancellationToken token, string channel)
            {
                await _Stream.WriteAsync(RespReader.Command("SUBSCRIBE", channel), token).ConfigureAwait(false);
                return await ReadAsync(token).ConfigureAwait(false);
            }

            public Task<RespFrame> ReadAsync(CancellationToken token)
            {
                return ReadAsync(token, TimeSpan.FromSeconds(15));
            }

            public async Task<RespFrame> ReadAsync(CancellationToken token, TimeSpan timeout)
            {
                using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    cts.CancelAfter(timeout);
                    try
                    {
                        RespFrame? frame = await _Reader.ReadFrameAsync(cts.Token).ConfigureAwait(false);
                        return frame ?? throw new InvalidOperationException("the proxy closed the connection");
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        throw new TimeoutException("no RESP reply within " + timeout.TotalSeconds + " s");
                    }
                }
            }

            public void Dispose()
            {
                _Stream.Dispose();
                _Socket.Dispose();
            }

            private async Task<string> CallAsync(CancellationToken token, string name, string[] arguments, TimeSpan timeout)
            {
                List<string> parts = new List<string> { name };
                parts.AddRange(arguments);
                await _Stream.WriteAsync(RespReader.Command(parts.ToArray()), token).ConfigureAwait(false);
                RespFrame frame = await ReadAsync(token, timeout).ConfigureAwait(false);
                return Encoding.UTF8.GetString(frame.Raw);
            }
        }

        #endregion
    }
}
