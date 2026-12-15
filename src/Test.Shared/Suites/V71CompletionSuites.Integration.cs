#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Reflection;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    public static partial class V71CompletionSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        /// <summary>
        /// Environment variable with the load acceptance run's length in seconds (default 5).
        /// </summary>
        public const string LoadSecondsVariable = "SWITCHBOARD_TEST_COMPLETION_LOAD_SECONDS";

        #endregion

        #region Private-Members

        private const string IntSuiteId = "V71Int_Completion";
        private const string Handler = "gate";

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
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Http(s, "Success", "A proxied request yields one summary with its IDs, paths, status, timings, bytes, client, and source Origin", null, async (h, sink) =>
                {
                    using HttpResponseMessage resp = await _Http.GetAsync(h.Url("/api/v2/users/42?api_key=secret")).ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "proxied");
                    string requestId = resp.Headers.GetValues("x-sb-request-id").First();
                    GatewayRequestSummary r = await sink.SingleAsync().ConfigureAwait(false);
                    Check.Equal(requestId, r.RequestId, "request ID");
                    Check.Equal("default", r.ListenerId, "listener");
                    Check.Equal("test-endpoint", r.EndpointId, "endpoint");
                    Check.Equal("o1", r.OriginId, "origin");
                    Check.Equal("GET", r.Method, "method");
                    Check.Equal("/api/v2/users/42", r.Path, "path as received, no query");
                    Check.Equal("/v1/users/42", r.OriginPath, "path as sent (RewriteUrls), no query");
                    Check.Equal(200, r.StatusCode, "status");
                    Check.Equal(ResponseSourceEnum.Origin, r.ResponseSource, "source");
                    Check.True(r.ErrorCategory == null, "no error");
                    Check.Equal("127.0.0.1", r.ClientIp, "client");
                    Check.True(r.DurationMs > 0 && r.TimeToFirstByteMs > 0 && r.TimeToFirstByteMs <= r.DurationMs, "timings");
                    Check.True(r.BytesOut > 0, "bytes out");
                    Check.True(r.StartedUtc <= DateTime.UtcNow && r.StartedUtc > DateTime.UtcNow.AddMinutes(-1), "started");
                    Check.False(r.IsWebSocket, "not a WebSocket");
                    Check.True(r.TunnelDurationMs == null && r.State == null && r.HistoryTags == null, "no tunnel, state, or tags");
                }),

                Http(s, "OriginFailure", "An origin error status is reported as the origin's; an origin that cannot be reached is no_origin", null, async (h, sink) =>
                {
                    h.Origins[0].ForcedStatusCode = 500;
                    using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/api/users")).ConfigureAwait(false))
                        Check.Equal(500, (int)resp.StatusCode, "origin's 500");
                    GatewayRequestSummary r = await sink.SingleAsync().ConfigureAwait(false);
                    Check.Equal(500, r.StatusCode, "status");
                    Check.Equal(ResponseSourceEnum.Origin, r.ResponseSource, "the origin answered");
                    Check.True(r.ErrorCategory == null, "not a Switchboard error");

                    h.Origins[0].Stop();
                    using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/api/users")).ConfigureAwait(false))
                        Check.True((int)resp.StatusCode == 502 || (int)resp.StatusCode == 503, "no origin (" + (int)resp.StatusCode + ")");
                    List<GatewayRequestSummary> all = await sink.WaitForAsync(2).ConfigureAwait(false);
                    GatewayRequestSummary failed = all[1];
                    Check.Equal(TelemetryLabels.Policy.NoOrigin, failed.ErrorCategory, "error category");
                    Check.Equal(ResponseSourceEnum.NoOrigin, failed.ResponseSource, "source");
                }),

                Http(s, "ClientAbort", "A client that leaves while the origin is slow yields one summary with 499 and client_disconnected", null, async (h, sink) =>
                {
                    h.Origins[0].ArtificialDelayMs = 5000;
                    using (HttpClient impatient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) })
                    {
                        try
                        {
                            await impatient.GetAsync(h.Url("/api/users")).ConfigureAwait(false);
                            Check.True(false, "the client should have given up");
                        }
                        catch (TaskCanceledException)
                        {
                        }
                    }
                    GatewayRequestSummary r = await sink.SingleAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                    Check.Equal(499, r.StatusCode, "499 (" + r.ErrorCategory + ", " + r.ResponseSource + ", " + r.DurationMs + " ms)");
                    Check.Equal(GatewayRequestSummary.ClientDisconnectedCategory, r.ErrorCategory, "category");
                    Check.Equal("/api/users", r.OriginPath, "the request was sent");
                    await Task.Delay(500).ConfigureAwait(false);
                    Check.Equal(1, sink.Count, "exactly one");
                }),

                Http(s, "Timeout", "An origin timeout yields one summary with 504, timeout, and source Timeout",
                    settings => settings.Endpoints[0].Timeouts.ResponseHeadersTimeoutMs = 500, async (h, sink) =>
                    {
                        h.Origins[0].ArtificialDelayMs = 5000;
                        using (HttpResponseMessage resp = await _Http.GetAsync(h.Url("/api/users")).ConfigureAwait(false))
                            Check.Equal(504, (int)resp.StatusCode, "504");
                        GatewayRequestSummary r = await sink.SingleAsync().ConfigureAwait(false);
                        Check.Equal(504, r.StatusCode, "status");
                        Check.Equal(TelemetryLabels.Policy.Timeout, r.ErrorCategory, "category");
                        Check.Equal(ResponseSourceEnum.Timeout, r.ResponseSource, "source");
                    }),

                Http(s, "DecisionRespondAndContinue", "Respond and Continue decisions hand back their State and HistoryTags; a hook failure or timeout is categorized",
                    settings =>
                    {
                        settings.Endpoints[0].Hooks.DecisionHandler = Handler;
                        settings.Endpoints[0].Hooks.DecisionTimeoutMs = 300;
                    }, async (h, sink) =>
                    {
                        object tenant = new object();
                        h.Daemon!.Callbacks.DecideRequest = async (c, t) =>
                        {
                            string mode = c.Headers.Get("x-mode") ?? "";
                            if (mode == "throw") throw new InvalidOperationException("no");
                            if (mode == "slow")
                            {
                                await Task.Delay(3000, CancellationToken.None).ConfigureAwait(false);
                                return GatewayDecision.Continue();
                            }
                            GatewayDecision d = mode == "deny"
                                ? GatewayDecision.Respond(403, "application/json", "{\"error\":\"denied\"}")
                                : GatewayDecision.Continue();
                            if (mode == "") d.RewritePath = "/api/data";
                            d.State = tenant;
                            d.Identity = "acct-7";
                            d.HistoryTags = new Dictionary<string, string> { ["tenant"] = "acme" };
                            return d;
                        };

                        Check.Equal(403, await StatusAsync(h.Url("/api/users"), "x-mode", "deny").ConfigureAwait(false), "deny");
                        GatewayRequestSummary denied = await sink.SingleAsync().ConfigureAwait(false);
                        Check.Equal(403, denied.StatusCode, "status");
                        Check.Equal(ResponseSourceEnum.Hook, denied.ResponseSource, "source Hook");
                        Check.True(denied.ErrorCategory == null, "a Respond answer is not an error");
                        Check.True(Object.ReferenceEquals(tenant, denied.State), "State handed back unchanged");
                        Check.Equal("acme", denied.HistoryTags!["tenant"], "tags");
                        Check.True(denied.OriginPath == null && denied.OriginId == null, "no origin");

                        Check.Equal(200, await StatusAsync(h.Url("/api/users"), null, null).ConfigureAwait(false), "continue");
                        GatewayRequestSummary ok = (await sink.WaitForAsync(2).ConfigureAwait(false))[1];
                        Check.True(Object.ReferenceEquals(tenant, ok.State), "State from a Continue decision");
                        Check.Equal("/api/data", ok.OriginPath, "rewritten path as sent");
                        Check.Equal("/api/users", ok.Path, "path as received");
                        Check.Equal("acct-7", ok.Identity, "identity");
                        Check.Equal("acme", ok.HistoryTags!["tenant"], "tags");

                        Check.Equal(500, await StatusAsync(h.Url("/api/users"), "x-mode", "throw").ConfigureAwait(false), "hook error");
                        Check.Equal(504, await StatusAsync(h.Url("/api/users"), "x-mode", "slow").ConfigureAwait(false), "hook timeout");
                        List<GatewayRequestSummary> all = await sink.WaitForAsync(4).ConfigureAwait(false);
                        Check.Equal(TelemetryLabels.Policy.HookError, all[2].ErrorCategory, "hook_error");
                        Check.Equal(TelemetryLabels.Policy.HookTimeout, all[3].ErrorCategory, "hook_timeout");
                        Check.True(all[2].State == null && all[3].State == null, "no decision, no state");
                    }),

                Http(s, "BufferedTransform", "A Buffered response transform that changes the status and the body size is summarized with the status and bytes the client got",
                    settings => settings.Endpoints[0].Hooks.DecisionHandler = Handler, async (h, sink) =>
                    {
                        const string replaced = "transformed body, longer than the origin's own answer to this request";
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            GatewayDecision d = GatewayDecision.Continue();
                            d.ResponseMode = GatewayResponseModeEnum.Buffered;
                            return Task.FromResult(d);
                        };
                        h.Daemon.Callbacks.TransformResponse = (r, t) =>
                        {
                            r.StatusCode = 203;
                            r.ReplaceBodyText(replaced, "text/plain");
                            return Task.CompletedTask;
                        };

                        using HttpResponseMessage resp = await _Http.GetAsync(h.Url("/api/users")).ConfigureAwait(false);
                        string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Check.Equal(203, (int)resp.StatusCode, "transformed status");
                        Check.Equal(replaced, text, "transformed body");
                        GatewayRequestSummary r = await sink.SingleAsync().ConfigureAwait(false);
                        Check.Equal(203, r.StatusCode, "summary status is the transformed one");
                        Check.Equal((long)Encoding.UTF8.GetByteCount(replaced), r.BytesOut, "summary bytes out are the transformed body's");
                        Check.Equal(ResponseSourceEnum.Origin, r.ResponseSource, "source");
                        Check.True(r.ErrorCategory == null, "no error");
                    }),

                Http(s, "EventStreamTransform", "An EventStream transform that changes every event is summarized with the bytes the client got, not the bytes the origin sent",
                    settings => settings.Endpoints[0].Hooks.DecisionHandler = Handler, async (h, sink) =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            GatewayDecision d = GatewayDecision.Continue();
                            d.ResponseMode = GatewayResponseModeEnum.EventStream;
                            return Task.FromResult(d);
                        };
                        h.Daemon.Callbacks.TransformEvent = (e, t) =>
                        {
                            e.Event.Data = "x";
                            return Task.CompletedTask;
                        };

                        using HttpResponseMessage resp = await _Http.GetAsync(h.Url("/events")).ConfigureAwait(false);
                        byte[] got = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "streamed");
                        Check.True(got.Length > 0 && Encoding.UTF8.GetString(got).Contains("data: x", StringComparison.Ordinal), "events transformed");
                        GatewayRequestSummary r = await sink.SingleAsync().ConfigureAwait(false);
                        Check.Equal((long)got.Length, r.BytesOut, "summary bytes out are the bytes sent");
                    }),

                Http(s, "ReplacedRequestBody", "A request body the decision hook replaces is summarized with the bytes the client sent",
                    settings =>
                    {
                        settings.Endpoints[0].Hooks.DecisionHandler = Handler;
                        settings.Endpoints[0].Hooks.DecisionBodyLimitBytes = 4096;
                    }, async (h, sink) =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            Check.Equal(GatewayBodyStateEnum.Buffered, c.BodyState, "the hook saw the body");
                            return Task.FromResult(GatewayDecision.Continue().ReplaceBody(Encoding.UTF8.GetBytes("{}"), "application/json"));
                        };

                        string sent = "{\"name\":\"" + new string('x', 300) + "\"}";
                        using HttpResponseMessage resp = await _Http.PostAsync(h.Url("/api/users"), new StringContent(sent, Encoding.UTF8, "application/json")).ConfigureAwait(false);
                        await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        Check.True((int)resp.StatusCode < 500, "proxied (" + (int)resp.StatusCode + ")");
                        GatewayRequestSummary r = await sink.SingleAsync().ConfigureAwait(false);
                        Check.Equal((long)Encoding.UTF8.GetByteCount(sent), r.BytesIn, "bytes in are what the client sent, not the replacement");
                        Check.Equal("POST", r.Method, "method");
                        Check.Equal("/api/users", r.OriginPath, "sent to the origin");
                    }),

                Http(s, "PolicyRejections", "IP filter, maintenance, authentication, rate limit, body size, and unmatched requests each yield one categorized summary",
                    settings =>
                    {
                        AddEndpoint(settings, "ep-ip", "GET", "/ip", ep =>
                        {
                            ep.IpFilter.Enabled = true;
                            ep.IpFilter.Mode = IpFilterModeEnum.Deny;
                            ep.IpFilter.Cidrs = new List<string> { "127.0.0.0/8" };
                        });
                        AddEndpoint(settings, "ep-maint", "GET", "/maint", ep => ep.Maintenance.Enabled = true);
                        AddEndpoint(settings, "ep-rate", "GET", "/rate", ep =>
                        {
                            ep.RateLimit.Enabled = true;
                            ep.RateLimit.PermitLimit = 1;
                            ep.RateLimit.WindowSeconds = 60;
                            ep.RateLimit.Burst = 1;
                        });
                        AddEndpoint(settings, "ep-size", "POST", "/size", ep => ep.MaxRequestBodySize = 10);
                    }, async (h, sink) =>
                    {
                        Check.Equal(403, await StatusAsync(h.Url("/ip"), null, null).ConfigureAwait(false), "ip filter");
                        Check.Equal(503, await StatusAsync(h.Url("/maint"), null, null).ConfigureAwait(false), "maintenance");
                        Check.Equal(401, await StatusAsync(h.Url("/authenticated"), null, null).ConfigureAwait(false), "auth");
                        Check.Equal(200, await StatusAsync(h.Url("/rate"), null, null).ConfigureAwait(false), "first allowed");
                        Check.Equal(429, await StatusAsync(h.Url("/rate"), null, null).ConfigureAwait(false), "rate limited");
                        using (HttpResponseMessage big = await _Http.PostAsync(h.Url("/size"), new StringContent(new string('x', 100))).ConfigureAwait(false))
                            Check.Equal(413, (int)big.StatusCode, "too large");
                        Check.Equal(400, await StatusAsync(h.Url("/nothing-here"), null, null).ConfigureAwait(false), "unmatched");

                        List<GatewayRequestSummary> all = await sink.WaitForAsync(7).ConfigureAwait(false);
                        Expect(all[0], "ep-ip", 403, TelemetryLabels.Policy.IpFilter, ResponseSourceEnum.IpFilter);
                        Expect(all[1], "ep-maint", 503, TelemetryLabels.Policy.Maintenance, ResponseSourceEnum.Maintenance);
                        Expect(all[2], "test-endpoint", 401, TelemetryLabels.Policy.Auth, ResponseSourceEnum.AuthFailed);
                        Expect(all[3], "ep-rate", 200, null, ResponseSourceEnum.Origin);
                        Expect(all[4], "ep-rate", 429, TelemetryLabels.Policy.RateLimit, ResponseSourceEnum.RateLimited);
                        Expect(all[5], "ep-size", 413, TelemetryLabels.Policy.BodyTooLarge, ResponseSourceEnum.TooLarge);
                        Expect(all[6], null, 400, TelemetryLabels.Policy.NoRoute, ResponseSourceEnum.NoRoute);
                        Check.True(all.Take(3).Concat(all.Skip(4)).All(x => x.OriginPath == null), "no origin request for a rejection");
                        await Task.Delay(300).ConfigureAwait(false);
                        Check.Equal(7, sink.Count, "exactly one each");
                    }),

                Http(s, "CorsPreflight", "A CORS preflight Switchboard answers is summarized with source Cors; a refused one is cors_preflight_rejected",
                    settings =>
                    {
                        settings.Endpoints[0].Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "https://app.example" } };
                    }, async (h, sink) =>
                    {
                        foreach (string origin in new[] { "https://app.example", "https://evil.example" })
                        {
                            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Options, h.Url("/api/users"));
                            req.Headers.TryAddWithoutValidation("Origin", origin);
                            req.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "GET");
                            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
                            Check.Equal(204, (int)resp.StatusCode, "answered by Switchboard");
                        }
                        List<GatewayRequestSummary> all = await sink.WaitForAsync(2).ConfigureAwait(false);
                        Check.Equal("OPTIONS", all[0].Method, "method");
                        Check.Equal(ResponseSourceEnum.Cors, all[0].ResponseSource, "allowed: source Cors");
                        Check.True(all[0].ErrorCategory == null, "allowed: no error");
                        Check.Equal("test-endpoint", all[0].EndpointId, "endpoint");
                        Check.Equal(ResponseSourceEnum.Cors, all[1].ResponseSource, "refused: source Cors");
                        Check.Equal(TelemetryLabels.Policy.CorsPreflightRejected, all[1].ErrorCategory, "refused: category");
                        Check.True(all.All(x => x.OriginPath == null), "never proxied");
                    }),

                Case(s, "WebSocketTunnel", "A WebSocket upgrade is summarized after the tunnel closes, with the tunnel duration and its bytes", async ct =>
                {
                    V6WebSocketOriginHost host = new V6WebSocketOriginHost("ws-a");
                    host.Start();
                    try
                    {
                        using ProxyHarness h = new ProxyHarness(new List<string> { "o1" }, configure: settings =>
                        {
                            settings.Origins.Add(V6WebSocketIntegrationSuites.BuildOrigin(host));
                            settings.Endpoints.Add(V6WebSocketIntegrationSuites.BuildEndpoint("ws-ep", new[] { host }));
                        });
                        await h.StartAsync(ct).ConfigureAwait(false);
                        Sink sink = Sink.Attach(h.Daemon!);
                        using (ClientWebSocket ws = new ClientWebSocket())
                        {
                            await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + h.ProxyPort + "/ws/echo"), ct).ConfigureAwait(false);
                            byte[] hello = Encoding.UTF8.GetBytes("hello");
                            await ws.SendAsync(hello, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                            byte[] buffer = new byte[64];
                            await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                            await Task.Delay(600, ct).ConfigureAwait(false);
                            Check.Equal(0, sink.Count, "no summary while the tunnel is open");
                            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct).ConfigureAwait(false);
                        }
                        GatewayRequestSummary r = await sink.SingleAsync().ConfigureAwait(false);
                        Check.True(r.IsWebSocket, "WebSocket");
                        Check.Equal(101, r.StatusCode, "101");
                        Check.Equal("ws-ep", r.EndpointId, "endpoint");
                        Check.Equal("ws-a", r.OriginId, "origin");
                        Check.Equal("/ws/echo", r.OriginPath, "path as sent");
                        Check.True(r.TunnelDurationMs.HasValue && r.TunnelDurationMs.Value >= 500, "tunnel duration (" + r.TunnelDurationMs + ")");
                        Check.True(r.DurationMs >= r.TunnelDurationMs!.Value, "duration includes the tunnel");
                        Check.True(r.BytesIn > 0 && r.BytesOut > 0, "tunnel bytes");
                        Check.Equal(ResponseSourceEnum.Origin, r.ResponseSource, "source");
                    }
                    finally
                    {
                        host.Dispose();
                    }
                }),

                Case(s, "WebSocketIntercepted", "An intercepted WebSocket upgrade (Hooks.WebSocketInterceptor) is summarized after the tunnel closes, with the path sent and the tunnel duration", async ct =>
                {
                    V6WebSocketOriginHost host = new V6WebSocketOriginHost("ws-a");
                    host.Start();
                    try
                    {
                        using ProxyHarness h = new ProxyHarness(new List<string> { "o1" }, configure: settings =>
                        {
                            settings.Origins.Add(V6WebSocketIntegrationSuites.BuildOrigin(host));
                            ApiEndpoint ep = V6WebSocketIntegrationSuites.BuildEndpoint("ws-ep", new[] { host });
                            ep.Hooks.WebSocketInterceptor = "upper";
                            settings.Endpoints.Add(ep);
                        });
                        await h.StartAsync(ct).ConfigureAwait(false);
                        UpperCaseInterceptor interceptor = new UpperCaseInterceptor();
                        h.Daemon!.Callbacks.WebSocketInterceptors["upper"] = interceptor;
                        Sink sink = Sink.Attach(h.Daemon!);
                        using (ClientWebSocket ws = new ClientWebSocket())
                        {
                            await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + h.ProxyPort + "/ws/echo"), ct).ConfigureAwait(false);
                            byte[] hello = Encoding.UTF8.GetBytes("hello");
                            await ws.SendAsync(hello, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                            byte[] buffer = new byte[64];
                            WebSocketReceiveResult received = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                            Check.Equal("HELLO", Encoding.UTF8.GetString(buffer, 0, received.Count), "the interceptor saw the echo");
                            await Task.Delay(600, ct).ConfigureAwait(false);
                            Check.Equal(0, sink.Count, "no summary while the tunnel is open");
                            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct).ConfigureAwait(false);
                        }
                        GatewayRequestSummary r = await sink.SingleAsync().ConfigureAwait(false);
                        Check.True(interceptor.Created > 0, "intercepted");
                        Check.True(r.IsWebSocket, "WebSocket");
                        Check.Equal(101, r.StatusCode, "101");
                        Check.Equal("ws-ep", r.EndpointId, "endpoint");
                        Check.Equal("ws-a", r.OriginId, "origin");
                        Check.Equal("/ws/echo", r.OriginPath, "path as sent");
                        Check.True(r.TunnelDurationMs.HasValue && r.TunnelDurationMs.Value >= 500, "tunnel duration (" + r.TunnelDurationMs + ")");
                        Check.True(r.DurationMs >= r.TunnelDurationMs!.Value, "duration includes the tunnel");
                        Check.True(r.BytesIn > 0 && r.BytesOut > 0, "tunnel bytes");
                        Check.Equal(ResponseSourceEnum.Origin, r.ResponseSource, "source");
                    }
                    finally
                    {
                        host.Dispose();
                    }
                }),

                Http(s, "NoCallbackNoQueue", "With no callback assigned no queue is created; assigning one later starts it", null, async (h, sink) =>
                {
                    h.Daemon!.Callbacks.RequestCompleted = null;
                    CompletionDispatcher d = Dispatcher(h.Daemon);
                    for (int i = 0; i < 20; i++) Check.Equal(200, await StatusAsync(h.Url("/api/users"), null, null).ConfigureAwait(false), "proxied");
                    Check.False(d.Started, "no queue without a callback");
                    Check.Equal(0, sink.Count, "nothing delivered");
                    h.Daemon.Callbacks.RequestCompleted = sink.Add;
                    Check.Equal(200, await StatusAsync(h.Url("/api/users"), null, null).ConfigureAwait(false), "proxied");
                    await sink.SingleAsync().ConfigureAwait(false);
                    Check.True(d.Started, "queue created by the first summary");
                }),

                Http(s, "ThrowingCallback", "A throwing callback never affects the request and is not retried", null, async (h, sink) =>
                {
                    int calls = 0;
                    h.Daemon!.Callbacks.RequestCompleted = r =>
                    {
                        Interlocked.Increment(ref calls);
                        throw new InvalidOperationException("host failure");
                    };
                    for (int i = 0; i < 5; i++) Check.Equal(200, await StatusAsync(h.Url("/api/users"), null, null).ConfigureAwait(false), "proxied");
                    CompletionDispatcher d = Dispatcher(h.Daemon);
                    // The summary is queued after the response is sent, so the last one may not be in the queue yet.
                    await V6IntKit.WaitUntilAsync(() => Volatile.Read(ref calls) >= 5, 10000).ConfigureAwait(false);
                    Check.True(await d.DrainAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false), "drained");
                    Check.Equal(5, calls, "one call per request");
                    Check.True(d.Failed >= 5, "failures counted");
                }),

                Http(s, "QueueOverflow", "With a small queue and a stalled callback, every request yields one summary or one counted drop",
                    null, async (h, sink) =>
                    {
                        SwitchboardCallbacks callbacks = new SwitchboardCallbacks { CompletionQueueCapacity = 100 };
                        using ManualResetEventSlim gate = new ManualResetEventSlim(false);
                        int delivered = 0;
                        callbacks.RequestCompleted = r =>
                        {
                            gate.Wait(TimeSpan.FromSeconds(60));
                            Interlocked.Increment(ref delivered);
                        };
                        h.Daemon!.Callbacks = callbacks;
                        CompletionDispatcher d = Dispatcher(h.Daemon);
                        int total = 300;
                        int ok = 0;
                        await ParallelAsync(total, 16, async i =>
                        {
                            if (await StatusAsync(h.Url("/api/users"), null, null).ConfigureAwait(false) == 200) Interlocked.Increment(ref ok);
                        }).ConfigureAwait(false);
                        Check.Equal(total, ok, "every request answered while the callback is stalled");
                        Check.Equal(100, d.Capacity, "capacity from Callbacks.CompletionQueueCapacity");
                        Check.True(d.DroppedRequests > 0, "drops counted");
                        gate.Set();
                        // The summary is queued (or dropped) after the response is sent, so the last ones may still be on their way.
                        await V6IntKit.WaitUntilAsync(() => Volatile.Read(ref delivered) + d.DroppedRequests >= total, 30000).ConfigureAwait(false);
                        Check.True(await d.DrainAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "drained");
                        Check.Equal((long)total, delivered + d.DroppedRequests, "exactly one summary or one counted drop per request");
                    }),

                Http(s, "ShutdownDrains", "StopAsync delivers the summaries still queued before it returns",
                    settings => settings.Shutdown.DrainTimeoutMs = 20000, async (h, sink) =>
                    {
                        int delivered = 0;
                        h.Daemon!.Callbacks.RequestCompleted = r =>
                        {
                            Thread.Sleep(30);
                            Interlocked.Increment(ref delivered);
                        };
                        await ParallelAsync(40, 8, async i => Check.Equal(200, await StatusAsync(h.Url("/api/users"), null, null).ConfigureAwait(false), "proxied")).ConfigureAwait(false);
                        Check.True(Volatile.Read(ref delivered) < 40, "still queued when shutdown starts");
                        await h.Daemon.StopAsync().ConfigureAwait(false);
                        Check.Equal(40, Volatile.Read(ref delivered), "all delivered when StopAsync returns");
                    }),

                Case(s, "AcceptanceLoad", "Acceptance: under sustained load every request yields exactly one summary or one counted drop", LoadAsync),

                Tcp(s, "TcpRelay", "A relayed connection yields one summary with its client, origin, bytes, and close reason", null, async (h, sink, ct) =>
                {
                    using (Socket c = await h.ConnectAsync(ct).ConfigureAwait(false))
                    {
                        await c.SendAsync(Encoding.ASCII.GetBytes("hello"), SocketFlags.None, ct).ConfigureAwait(false);
                        byte[] buffer = new byte[5];
                        int got = 0;
                        while (got < 5) got += await c.ReceiveAsync(buffer.AsMemory(got), SocketFlags.None, ct).ConfigureAwait(false);
                        c.Shutdown(SocketShutdown.Send);
                        while (await c.ReceiveAsync(buffer, SocketFlags.None, ct).ConfigureAwait(false) > 0) { }
                    }
                    TcpSessionSummary r = await sink.SingleAsync().ConfigureAwait(false);
                    Check.Equal(TcpProxyHarness.ListenerId, r.ListenerId, "listener");
                    Check.Equal(TcpProxyHarness.EndpointId, r.EndpointId, "endpoint");
                    Check.Equal(TcpProxyHarness.OriginId(0), r.OriginId, "origin");
                    Check.Equal("127.0.0.1", r.ClientAddress, "client");
                    Check.True(r.ClientPort > 0, "client port");
                    Check.Equal(5L, r.BytesFromClient, "bytes from client");
                    Check.Equal(5L, r.BytesToClient, "bytes to client");
                    Check.Equal(TcpCloseReasonEnum.ClientFin, r.CloseReason, "close reason");
                    Check.True(r.HandlerKey == null && r.State == null && !r.ProxyProtocolReceived, "no handler, state, or PROXY header");
                    Check.True(r.ConnectionId != Guid.Empty && r.DurationMs >= 0 && r.ClosedUtc >= r.ConnectedUtc, "identity and times");
                }),

                Tcp(s, "TcpHandlerState", "A handler session's summary carries the handler key and the session State",
                    settings => settings.TcpEndpoints[0].Handler = Handler, async (h, sink, ct) =>
                    {
                        object account = new object();
                        h.Daemon.Callbacks.TcpSessionHandlers[Handler] = new DelegateTcpSessionHandler(async (context, token) =>
                        {
                            context.State = account;
                            byte[] reply = Encoding.ASCII.GetBytes("+OK\n");
                            await context.ClientStream.WriteAsync(reply, token).ConfigureAwait(false);
                        });
                        using (Socket c = await h.ConnectAsync(ct).ConfigureAwait(false))
                        {
                            byte[] buffer = new byte[16];
                            while (await c.ReceiveAsync(buffer, SocketFlags.None, ct).ConfigureAwait(false) > 0) { }
                        }
                        TcpSessionSummary r = await sink.SingleAsync().ConfigureAwait(false);
                        Check.Equal(Handler, r.HandlerKey, "handler key");
                        Check.True(Object.ReferenceEquals(account, r.State), "State handed back unchanged");
                        Check.Equal(TcpCloseReasonEnum.HandlerClosed, r.CloseReason, "close reason");
                        Check.Equal(4L, r.BytesToClient, "the handler's reply");
                    }),

                Tcp(s, "TcpHandlerNotRegistered", "A connection whose handler key has no factory is closed at accept and yields one summary",
                    settings => settings.TcpEndpoints[0].Handler = "missing", async (h, sink, ct) =>
                    {
                        await ConnectUntilClosedAsync(h, ct).ConfigureAwait(false);
                        TcpSessionSummary r = await sink.SingleAsync().ConfigureAwait(false);
                        Check.Equal(TcpCloseReasonEnum.HandlerError, r.CloseReason, "fail closed");
                        Check.Equal("missing", r.HandlerKey, "the key");
                        Check.True(r.State == null, "no state");
                    }),

                Tcp(s, "TcpRejected", "A connection refused by the IP filter yields one summary",
                    settings =>
                    {
                        settings.TcpEndpoints[0].IpFilter.Enabled = true;
                        settings.TcpEndpoints[0].IpFilter.Mode = IpFilterModeEnum.Deny;
                        settings.TcpEndpoints[0].IpFilter.Cidrs = new List<string> { "127.0.0.0/8" };
                    }, async (h, sink, ct) =>
                    {
                        await ConnectUntilClosedAsync(h, ct).ConfigureAwait(false);
                        TcpSessionSummary r = await sink.SingleAsync().ConfigureAwait(false);
                        Check.Equal(TcpCloseReasonEnum.RejectedFilter, r.CloseReason, "rejected by the filter");
                        Check.True(r.OriginId == null && r.ConnectAttempts == 0, "no origin");
                    }),

                Tcp(s, "TcpProxyProtocolClient", "Behind a load balancer, the summary's client is the PROXY header's and the peer is the balancer",
                    settings =>
                    {
                        settings.Listeners.Tcp[0].AcceptProxyProtocol = TcpAcceptProxyProtocolEnum.V2;
                        settings.Listeners.Tcp[0].TrustedProxies = new List<string> { "127.0.0.1" };
                    }, async (h, sink, ct) =>
                    {
                        using (Socket c = await h.ConnectAsync(ct).ConfigureAwait(false))
                        {
                            byte[] header = ProxyProtocolV2.Build(new IPEndPoint(IPAddress.Parse("203.0.113.9"), 4242), new IPEndPoint(IPAddress.Loopback, h.TcpPort), null);
                            await c.SendAsync(header, SocketFlags.None, ct).ConfigureAwait(false);
                            await c.SendAsync(Encoding.ASCII.GetBytes("ping"), SocketFlags.None, ct).ConfigureAwait(false);
                            byte[] buffer = new byte[4];
                            int got = 0;
                            while (got < 4) got += await c.ReceiveAsync(buffer.AsMemory(got), SocketFlags.None, ct).ConfigureAwait(false);
                            c.Shutdown(SocketShutdown.Send);
                            while (await c.ReceiveAsync(buffer, SocketFlags.None, ct).ConfigureAwait(false) > 0) { }
                        }
                        TcpSessionSummary r = await sink.SingleAsync().ConfigureAwait(false);
                        Check.Equal("203.0.113.9", r.ClientAddress, "client from the PROXY header");
                        Check.Equal(4242, r.ClientPort, "client port from the PROXY header");
                        Check.Equal("127.0.0.1", r.PeerAddress, "the balancer");
                        Check.True(r.ProxyProtocolReceived, "header received");
                    }),

                Tcp(s, "TcpNoCallback", "Without TcpSessionCompleted no queue is created by TCP connections", null, async (h, sink, ct) =>
                {
                    h.Daemon.Callbacks.TcpSessionCompleted = null;
                    for (int i = 0; i < 3; i++) await ConnectUntilClosedAsync(h, ct, true).ConfigureAwait(false);
                    await Task.Delay(300, ct).ConfigureAwait(false);
                    Check.False(Dispatcher(h.Daemon).Started, "no queue");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.1 completion callbacks (integration)", cases: cases);
        }

        #endregion

        #region Load

        // The acceptance criterion: 10,000 requests per second, each yielding exactly one summary or one counted drop. The
        // achieved rate depends on the machine; the run reports it, and the invariant is asserted at whatever rate it reached.
        private static async Task LoadAsync(CancellationToken ct)
        {
            int seconds = Int32.TryParse(Environment.GetEnvironmentVariable(LoadSecondsVariable), out int parsed) && parsed > 0 ? parsed : 5;
            using ProxyHarness h = new ProxyHarness(new List<string> { "o1", "o2" }, maxParallelRequests: 2000, rateLimitThreshold: 100000);
            await h.StartAsync(ct).ConfigureAwait(false);

            ConcurrentDictionary<string, int> seen = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
            long delivered = 0;
            h.Daemon!.Callbacks.RequestCompleted = r =>
            {
                seen.AddOrUpdate(r.RequestId, 1, (k, v) => v + 1);
                Interlocked.Increment(ref delivered);
            };
            CompletionDispatcher d = Dispatcher(h.Daemon);

            using HttpClient http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 256, UseCookies = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(60)
            };
            ConcurrentBag<string> clientIds = new ConcurrentBag<string>();
            long sent = 0;
            long failed = 0;
            Stopwatch sw = Stopwatch.StartNew();
            TimeSpan length = TimeSpan.FromSeconds(seconds);
            Task[] workers = Enumerable.Range(0, 128).Select(_ => Task.Run(async () =>
            {
                while (sw.Elapsed < length)
                {
                    Interlocked.Increment(ref sent);
                    try
                    {
                        using HttpResponseMessage resp = await http.GetAsync(h.Url("/api/users")).ConfigureAwait(false);
                        await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (resp.Headers.TryGetValues("x-sb-request-id", out IEnumerable<string>? ids)) clientIds.Add(ids.First());
                    }
                    catch (Exception)
                    {
                        Interlocked.Increment(ref failed);
                    }
                }
            })).ToArray();
            await Task.WhenAll(workers).ConfigureAwait(false);
            double elapsed = sw.Elapsed.TotalSeconds;
            long total = Interlocked.Read(ref sent);

            // The gateway queues a summary in its finally block, after the response has gone out, so the client can see
            // its last response before that summary is queued. Wait for every request to be summarized or counted as
            // dropped (or for the deadline, which the assertion below then reports), and only then drain.
            DateTime queuedDeadline = DateTime.UtcNow.AddSeconds(30);
            while (Interlocked.Read(ref delivered) + d.DroppedRequests < total && DateTime.UtcNow < queuedDeadline)
                await Task.Delay(20, ct).ConfigureAwait(false);
            Check.True(await d.DrainAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false), "drained");

            double rate = total / elapsed;
            Console.WriteLine("  V71Int_Completion AcceptanceLoad: " + total + " requests in " + elapsed.ToString("F1") + " s = "
                + rate.ToString("F0") + " requests per second; " + delivered + " summaries, " + d.DroppedRequests + " dropped, " + failed + " client failures");

            Check.Equal(0L, Interlocked.Read(ref failed), "no client failures");
            Check.Equal(total, Interlocked.Read(ref delivered) + d.DroppedRequests, "exactly one summary or one counted drop per request");
            Check.True(seen.Values.All(v => v == 1), "no request summarized twice");
            if (d.DroppedRequests == 0)
                Check.True(clientIds.All(seen.ContainsKey), "every request the client saw was summarized");
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId: suiteId, caseId: caseId, displayName: displayName, executeAsync: body);
        }

        private static TestCaseDescriptor Http(string suiteId, string caseId, string displayName, Action<SwitchboardSettings>? configure, Func<ProxyHarness, Sink, Task> body)
        {
            return Case(suiteId, caseId, displayName, async ct =>
            {
                using (ProxyHarness h = new ProxyHarness(new[] { "o1" }, configure: configure))
                {
                    await h.StartAsync(ct).ConfigureAwait(false);
                    Sink sink = Sink.Attach(h.Daemon!);
                    await body(h, sink).ConfigureAwait(false);
                }
            });
        }

        private static TestCaseDescriptor Tcp(string suiteId, string caseId, string displayName, Action<SwitchboardSettings>? configure, Func<TcpProxyHarness, TcpSink, CancellationToken, Task> body)
        {
            return Case(suiteId, caseId, displayName, async ct =>
            {
                using (TcpProxyHarness h = new TcpProxyHarness(1, configure: configure))
                {
                    h.Start();
                    TcpSink sink = new TcpSink();
                    h.Daemon.Callbacks.TcpSessionCompleted = sink.Add;
                    await body(h, sink, ct).ConfigureAwait(false);
                }
            });
        }

        private static void AddEndpoint(SwitchboardSettings settings, string id, string method, string path, Action<ApiEndpoint> configure)
        {
            ApiEndpoint ep = new ApiEndpoint
            {
                Identifier = id,
                Name = id,
                TimeoutMs = 30000,
                Unauthenticated = new ApiEndpointGroup
                {
                    ParameterizedUrls = new Dictionary<string, List<string>> { { method, new List<string> { path } } }
                },
                RewriteUrls = new Dictionary<string, Dictionary<string, string>>
                {
                    { method, new Dictionary<string, string> { { path, "/api/users" } } }
                },
                OriginServers = new List<string> { "o1" }
            };
            configure(ep);
            settings.Endpoints.Add(ep);
        }

        private static void Expect(GatewayRequestSummary r, string? endpoint, int status, string? category, ResponseSourceEnum source)
        {
            string label = r.Path + " ";
            Check.Equal(endpoint, r.EndpointId, label + "endpoint");
            Check.Equal(status, r.StatusCode, label + "status");
            Check.Equal(category, r.ErrorCategory, label + "category");
            Check.Equal(source, r.ResponseSource, label + "source");
        }

        private static async Task<int> StatusAsync(string url, string? headerName, string? headerValue)
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, url);
            if (headerName != null) req.Headers.TryAddWithoutValidation(headerName, headerValue);
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            return (int)resp.StatusCode;
        }

        private static async Task ParallelAsync(int count, int workers, Func<int, Task> body)
        {
            int next = -1;
            Task[] tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
            {
                int i;
                while ((i = Interlocked.Increment(ref next)) < count) await body(i).ConfigureAwait(false);
            })).ToArray();
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        private static async Task ConnectUntilClosedAsync(TcpProxyHarness h, CancellationToken ct, bool closeFirst = false)
        {
            using (Socket c = await h.ConnectAsync(ct).ConfigureAwait(false))
            {
                if (closeFirst) c.Shutdown(SocketShutdown.Send);
                byte[] buffer = new byte[16];
                try
                {
                    using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(15));
                    while (await c.ReceiveAsync(buffer, SocketFlags.None, cts.Token).ConfigureAwait(false) > 0) { }
                }
                catch (SocketException)
                {
                    // A reset ends the connection too.
                }
            }
        }

        private static CompletionDispatcher Dispatcher(SwitchboardDaemon daemon)
        {
            FieldInfo? field = typeof(SwitchboardDaemon).GetField("_Completion", BindingFlags.Instance | BindingFlags.NonPublic);
            CompletionDispatcher? d = field?.GetValue(daemon) as CompletionDispatcher;
            if (d == null) throw new InvalidOperationException("Completion dispatcher not found.");
            return d;
        }

        private sealed class Sink
        {
            private readonly ConcurrentQueue<GatewayRequestSummary> _Items = new ConcurrentQueue<GatewayRequestSummary>();

            public int Count => _Items.Count;

            public static Sink Attach(SwitchboardDaemon daemon)
            {
                Sink sink = new Sink();
                daemon.Callbacks.RequestCompleted = sink.Add;
                return sink;
            }

            public void Add(GatewayRequestSummary summary)
            {
                _Items.Enqueue(summary);
            }

            public async Task<GatewayRequestSummary> SingleAsync(TimeSpan? timeout = null)
            {
                List<GatewayRequestSummary> all = await WaitForAsync(1, timeout).ConfigureAwait(false);
                return all[0];
            }

            public async Task<List<GatewayRequestSummary>> WaitForAsync(int count, TimeSpan? timeout = null)
            {
                DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
                while (_Items.Count < count && DateTime.UtcNow < deadline) await Task.Delay(20).ConfigureAwait(false);
                List<GatewayRequestSummary> all = _Items.ToList();
                Check.True(all.Count >= count, "expected " + count + " summaries, got " + all.Count);
                return all;
            }
        }

        private sealed class TcpSink
        {
            private readonly ConcurrentQueue<TcpSessionSummary> _Items = new ConcurrentQueue<TcpSessionSummary>();

            public void Add(TcpSessionSummary summary)
            {
                _Items.Enqueue(summary);
            }

            public async Task<TcpSessionSummary> SingleAsync()
            {
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
                while (_Items.IsEmpty && DateTime.UtcNow < deadline) await Task.Delay(20).ConfigureAwait(false);
                Check.True(_Items.TryPeek(out TcpSessionSummary? first), "a TCP session summary");
                await Task.Delay(200).ConfigureAwait(false);
                Check.Equal(1, _Items.Count, "exactly one");
                return first!;
            }
        }

        private sealed class UpperCaseInterceptor : IWebSocketInterceptorFactory, IWebSocketInterceptor
        {
            private int _Created = 0;

            public int Created => Volatile.Read(ref _Created);

            public IWebSocketInterceptor Create(WebSocketInterceptorContext context)
            {
                Interlocked.Increment(ref _Created);
                return this;
            }

            public Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token)
            {
                return Task.FromResult(WebSocketVerdict.Forward());
            }

            public Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token)
            {
                return Task.FromResult(WebSocketVerdict.Forward(message.GetText().ToUpperInvariant()));
            }
        }

        #endregion
    }
}
