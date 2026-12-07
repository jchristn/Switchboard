#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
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
    using Test.Shared.Harness;
    using Touchstone.Core;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Streaming relay (server-sent events and chunked bodies relayed as raw bytes with no added delay), response
    /// header hygiene, failover for requests the origin never received, origin priority from settings files, and
    /// the HTTP version used to reach origins.
    /// </summary>
    public static class V6StreamingRelaySuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { OriginEntriesSuite(), ProtocolSelectorSuite(), LivenessUnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { RelaySuite(), FailoverSuite(), OriginProtocolSuite(), LoggingSuite(), LivenessSuite() };

        #endregion

        #region Private-Members

        private const string EntriesSuiteId = "V6Unit_OriginServerEntries";
        private const string SelectorSuiteId = "V6Unit_OriginProtocol";
        private const string RelaySuiteId = "V6Int_StreamingRelay";
        private const string FailoverSuiteId = "V6Int_Failover";
        private const string ProtocolSuiteId = "V6Int_OriginProtocol";
        private const string LoggingSuiteId = "V6Int_ConsoleLogging";
        private const string LivenessUnitSuiteId = "V6Unit_Liveness";
        private const string LivenessSuiteId = "V6Int_Liveness";

        private static readonly string[] RequestOnlyHeaders = { "Accept", "Accept-Language", "Accept-Charset", "Host" };

        #endregion

        #region Unit-Suites

        private static TestSuiteDescriptor OriginEntriesSuite()
        {
            string s = EntriesSuiteId;
            JsonSerializerOptions options = new JsonSerializerOptions();
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Mixed", "OriginServers accepts identifiers and objects with weight, priority, and canary", () =>
                {
                    ApiEndpoint ep = JsonSerializer.Deserialize<ApiEndpoint>(
                        "{\"Identifier\":\"e\",\"OriginServers\":[\"primary\",{\"Identifier\":\"standby\",\"Priority\":1,\"Weight\":50,\"CanaryHeader\":\"x-c\",\"CanaryValue\":\"1\"}]}", options)!;
                    Check.Equal("primary,standby", String.Join(",", ep.OriginServers), "identifiers");
                    Check.Equal(2, ep.OriginBindings.Count, "bindings kept because one is customized");
                    OriginBinding standby = ep.OriginBindings[1];
                    Check.Equal(1, standby.Priority, "priority");
                    Check.Equal(50, standby.Weight, "weight");
                    Check.Equal("x-c", standby.CanaryHeader, "canary header");
                    Check.Equal("1", standby.CanaryValue, "canary value");
                    Check.Equal(0, ep.OriginBindings[0].Priority, "string entry defaults");
                }),
                PolicyTestKit.Case(s, "PlainStaysPlain", "Identifier-only lists keep no bindings and are written back as strings", () =>
                {
                    ApiEndpoint ep = JsonSerializer.Deserialize<ApiEndpoint>("{\"Identifier\":\"e\",\"OriginServers\":[\"a\",\"b\"]}", options)!;
                    Check.Equal(0, ep.OriginBindings.Count, "no bindings");
                    string json = JsonSerializer.Serialize(ep, options);
                    Check.Contains(json, "\"OriginServers\":[\"a\",\"b\"]", "plain array written");
                    ep.OriginServers = new List<string> { "c" };
                    Check.Contains(JsonSerializer.Serialize(ep, options), "\"OriginServers\":[\"c\"]", "set in code, written as string");
                }),
                PolicyTestKit.Case(s, "RoundTrip", "Customized entries round-trip as objects; default ones as strings", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint { Identifier = "e" };
                    ep.OriginServerEntries = new List<OriginBinding> { new OriginBinding("a"), new OriginBinding("b") { Priority = 2 } };
                    string json = JsonSerializer.Serialize(ep, options);
                    Check.Contains(json, "\"OriginServers\":[\"a\",{\"Identifier\":\"b\",\"Weight\":100,\"Priority\":2}]", "mixed output");
                    ApiEndpoint back = JsonSerializer.Deserialize<ApiEndpoint>(json, options)!;
                    Check.Equal(2, back.OriginBindings[1].Priority, "priority survives");
                    Check.Equal("a,b", String.Join(",", back.OriginServers), "identifiers survive");
                }),
                PolicyTestKit.Case(s, "Invalid", "An object entry without an Identifier is rejected; null and blank entries are skipped", () =>
                {
                    Check.Throws<JsonException>(() => JsonSerializer.Deserialize<ApiEndpoint>("{\"OriginServers\":[{\"Priority\":1}]}", options), "no identifier");
                    Check.Throws<JsonException>(() => JsonSerializer.Deserialize<ApiEndpoint>("{\"OriginServers\":[1]}", options), "number");
                    ApiEndpoint ep = JsonSerializer.Deserialize<ApiEndpoint>("{\"OriginServers\":[null,\" \",\"a\"]}", options)!;
                    Check.Equal("a", String.Join(",", ep.OriginServers), "skipped");
                    ApiEndpoint none = JsonSerializer.Deserialize<ApiEndpoint>("{\"OriginServers\":null}", options)!;
                    Check.Equal(0, none.OriginServers.Count, "null list");
                }),
                PolicyTestKit.Case(s, "SettingsFile", "A settings file's endpoint carries priority into the runtime bindings", () =>
                {
                    SwitchboardSettings settings = JsonSerializer.Deserialize<SwitchboardSettings>(
                        "{\"Endpoints\":[{\"Identifier\":\"conductor\",\"OriginServers\":[\"conductor-primary\",{\"Identifier\":\"conductor-standby\",\"Priority\":1}]}]}", options)!;
                    ApiEndpoint ep = settings.Endpoints.Single();
                    Check.Equal(1, ep.OriginBindings.Single(b => b.Identifier == "conductor-standby").Priority, "standby priority");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 OriginServers entries (unit)", cases: cases);
        }

        private static TestSuiteDescriptor ProtocolSelectorSuite()
        {
            string s = SelectorSuiteId;
            OriginConnectionSettings C(OriginProtocolEnum p, bool fallback = true) => new OriginConnectionSettings { Protocol = p, ProtocolFallback = fallback };
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "Default is HTTP/1.1 with fallback on", () =>
                {
                    OriginConnectionSettings c = new OriginConnectionSettings();
                    Check.Equal(OriginProtocolEnum.Http11, c.Protocol, "protocol");
                    Check.True(c.ProtocolFallback, "fallback");
                    Check.Equal(HttpVersion.Version11, OriginProtocolSelector.Select(null, true, "HTTP/2").Version, "null settings");
                    Check.Equal(HttpVersion.Version11, OriginProtocolSelector.Select(c, true, "HTTP/2").Version, "Http11 ignores the client");
                }),
                PolicyTestKit.Case(s, "Http2", "HTTP/2: negotiated over https (fallback per setting), prior knowledge over http", () =>
                {
                    (Version v, HttpVersionPolicy p) = OriginProtocolSelector.Select(C(OriginProtocolEnum.Http2), true, null);
                    Check.Equal(HttpVersion.Version20, v, "https version");
                    Check.Equal(HttpVersionPolicy.RequestVersionOrLower, p, "https fallback");
                    Check.Equal(HttpVersionPolicy.RequestVersionExact, OriginProtocolSelector.Select(C(OriginProtocolEnum.Http2, false), true, null).Policy, "https exact");
                    (v, p) = OriginProtocolSelector.Select(C(OriginProtocolEnum.Http2), false, null);
                    Check.Equal(HttpVersion.Version20, v, "h2c version");
                    Check.Equal(HttpVersionPolicy.RequestVersionExact, p, "h2c is always exact");
                }),
                PolicyTestKit.Case(s, "Http3", "HTTP/3 with fallback per setting", () =>
                {
                    Check.Equal(HttpVersion.Version30, OriginProtocolSelector.Select(C(OriginProtocolEnum.Http3), true, null).Version, "version");
                    Check.Equal(HttpVersionPolicy.RequestVersionOrLower, OriginProtocolSelector.Select(C(OriginProtocolEnum.Http3), true, null).Policy, "fallback");
                    Check.Equal(HttpVersionPolicy.RequestVersionExact, OriginProtocolSelector.Select(C(OriginProtocolEnum.Http3, false), true, null).Policy, "exact");
                }),
                PolicyTestKit.Case(s, "MatchClient", "MatchClient follows the client over https and stays on HTTP/1.1 over http", () =>
                {
                    OriginConnectionSettings m = C(OriginProtocolEnum.MatchClient);
                    Check.Equal(HttpVersion.Version20, OriginProtocolSelector.Select(m, true, "HTTP/2").Version, "h2");
                    Check.Equal(HttpVersion.Version30, OriginProtocolSelector.Select(m, true, "HTTP/3.0").Version, "h3");
                    Check.Equal(HttpVersion.Version11, OriginProtocolSelector.Select(m, true, "HTTP/1.0").Version, "1.0 maps to 1.1");
                    Check.Equal(HttpVersion.Version11, OriginProtocolSelector.Select(m, true, null).Version, "unknown");
                    Check.Equal(HttpVersion.Version11, OriginProtocolSelector.Select(m, false, "HTTP/2").Version, "http origin");
                }),
                PolicyTestKit.Case(s, "Labels", "Metric labels for versions", () =>
                {
                    Check.Equal("1.1", OriginProtocolSelector.Label(HttpVersion.Version11), "1.1");
                    Check.Equal("2", OriginProtocolSelector.Label(HttpVersion.Version20), "2");
                    Check.Equal("3", OriginProtocolSelector.Label(HttpVersion.Version30), "3");
                    Check.Equal("unknown", OriginProtocolSelector.Label(null), "null");
                }),
                PolicyTestKit.Case(s, "Validation", "Http3 on an http origin is rejected; JSON uses names", () =>
                {
                    OriginPolicySet set = new OriginPolicySet();
                    set.Connection.Protocol = OriginProtocolEnum.Http3;
                    Check.True(PolicyValidator.ValidateOrigin(set, false).Exists(e => e.Contains("Http3 requires an https origin")), "http rejected");
                    Check.Equal(0, PolicyValidator.ValidateOrigin(set, true).Count, "https ok");
                    Check.Equal(0, PolicyValidator.ValidateOrigin(set).Count, "scheme unknown: skipped");
                    string json = JsonSerializer.Serialize(new OriginConnectionSettings { Protocol = OriginProtocolEnum.MatchClient });
                    Check.Contains(json, "\"Protocol\":\"MatchClient\"", "enum as string");
                    Check.Contains(json, "\"ProtocolFallback\":true", "fallback");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Origin protocol selection (unit)", cases: cases);
        }

        #endregion

        #region Integration-Suites

        private static TestSuiteDescriptor RelaySuite()
        {
            string s = RelaySuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Raw(s, "SseNoDelay", "Each SSE event reaches the client as soon as the origin sends it, first event included", 1, null, async (h, o) =>
                {
                    const int count = 4;
                    const int intervalMs = 400;
                    RawHttpExchange x = await RawHttpExchange.SendAsync(h.ProxyPort, "GET", "/sse/" + count + "/" + intervalMs).ConfigureAwait(false);
                    Check.Equal(200, x.Status, "status");
                    Check.True(x.FramingError == null, "valid chunked framing: " + x.FramingError);
                    Check.True(x.ChunkedComplete, "terminating chunk received");
                    string body = Encoding.UTF8.GetString(x.Body);
                    Check.Equal(RawHttpOrigin.SseBody(count), body, "every event, field, comment, and line break unchanged");

                    int offset = 0;
                    for (int i = 0; i < count; i++)
                    {
                        offset += Encoding.UTF8.GetByteCount(RawHttpOrigin.SseEvent(i));
                        double delay = x.ArrivalOf(offset - 1) - o[0].EventSentAt[i];
                        Check.True(delay < intervalMs / 2.0, "event " + i + " arrived " + delay.ToString("F0") + " ms after it was sent (interval " + intervalMs + " ms)");
                    }
                }),
                Raw(s, "SseStrictClient", "A strict HTTP client reads the whole SSE stream through the gateway", 1, null, async (h, o) =>
                {
                    using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                    using HttpResponseMessage resp = await http.GetAsync(h.Url("/sse/3/50"), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    Check.Equal("text/event-stream", resp.Content.Headers.ContentType?.MediaType, "content type");
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    Check.Equal(RawHttpOrigin.SseBody(3), body, "body");
                }),
                Raw(s, "SseOverHttp2", "SSE to an HTTP/2 client: no Content-Length, every event unchanged", 1, null, async (h, o) =>
                {
                    using HttpClient http = new HttpClient { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact, Timeout = TimeSpan.FromSeconds(20) };
                    using HttpResponseMessage resp = await http.GetAsync(h.Url("/sse/3/50"), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                    Check.True(resp.Content.Headers.ContentLength == null, "no Content-Length (got " + resp.Content.Headers.ContentLength + ")");
                    Check.Equal("text/event-stream", resp.Content.Headers.ContentType?.MediaType, "content type");
                    Check.Equal(RawHttpOrigin.SseBody(3), await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "body");
                }, h2cListener: true),
                Raw(s, "ChunkedOverHttp2", "A chunked binary body to an HTTP/2 client: no Content-Length, bytes identical", 1, null, async (h, o) =>
                {
                    using HttpClient http = new HttpClient { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact, Timeout = TimeSpan.FromSeconds(20) };
                    using HttpResponseMessage resp = await http.GetAsync(h.Url("/bin/9000"), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                    Check.True(resp.Content.Headers.ContentLength == null, "no Content-Length (got " + resp.Content.Headers.ContentLength + ")");
                    byte[] got = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    Check.True(RawHttpOrigin.BinaryBody(9000).AsSpan().SequenceEqual(got), "bytes identical");
                }, h2cListener: true),
                Raw(s, "BinaryExact", "A chunked binary body cut at irregular boundaries is relayed byte for byte", 1, null, async (h, o) =>
                {
                    byte[] expected = RawHttpOrigin.BinaryBody(20000);
                    using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                    byte[] got = await http.GetByteArrayAsync(h.Url("/bin/20000")).ConfigureAwait(false);
                    Check.Equal(expected.Length, got.Length, "length (no added newlines)");
                    Check.True(expected.AsSpan().SequenceEqual(got), "bytes identical");

                    RawHttpExchange x = await RawHttpExchange.SendAsync(h.ProxyPort, "GET", "/bin/5000").ConfigureAwait(false);
                    Check.True(x.FramingError == null && x.ChunkedComplete, "framing: " + x.FramingError);
                    Check.True(RawHttpOrigin.BinaryBody(5000).AsSpan().SequenceEqual(x.Body), "raw client bytes identical");
                }),
                Raw(s, "OneServerHeader", "The origin's Server header is relayed as one raw value", 1, null, async (h, o) =>
                {
                    RawHttpExchange x = await RawHttpExchange.SendAsync(h.ProxyPort, "GET", "/plain").ConfigureAwait(false);
                    Check.Equal(200, x.Status, "status");
                    List<string> server = x.Values("Server");
                    Check.Equal(1, server.Count, "one Server header: " + String.Join(" | ", server));
                    Check.Equal(RawHttpOrigin.ServerHeader, server[0], "raw value");
                }),
                Raw(s, "IdleBeforeFirstByte504", "Headers followed by silence past the idle timeout answer 504 GatewayTimeout (nothing reached the client yet)", 1, ep =>
                {
                    ep.Timeouts.IdleTimeoutMs = 400;
                }, async (h, o) =>
                {
                    System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                    V6Response r = await V6IntKit.GetAsync(h, "/stall").ConfigureAwait(false);
                    sw.Stop();
                    Check.Equal(504, r.Status, "gateway timeout");
                    Check.Contains(r.Body, "GatewayTimeout", "error name");
                    Check.Contains(r.Body, "idle", "idle phase");
                    Check.True(sw.ElapsedMilliseconds < 2500, "timed out near 400ms (" + sw.ElapsedMilliseconds + "ms)");
                }),
                Raw(s, "CacheControlFromOriginOnly", "Cache-Control on proxied responses is exactly what the origin sent (none added)", 1, null, async (h, o) =>
                {
                    RawHttpExchange plain = await RawHttpExchange.SendAsync(h.ProxyPort, "GET", "/plain").ConfigureAwait(false);
                    Check.Equal(0, plain.Values("Cache-Control").Count, "origin sent none: " + String.Join(" | ", plain.Values("Cache-Control")));
                    RawHttpExchange sse = await RawHttpExchange.SendAsync(h.ProxyPort, "GET", "/sse/1/10").ConfigureAwait(false);
                    Check.Equal("no-cache", String.Join(" | ", sse.Values("Cache-Control")), "origin's value, once");
                }),
                Raw(s, "NoRequestHeadersInResponses", "Accept, Accept-Language, Accept-Charset, and Host never appear on proxied, streamed, or error responses", 1, null, async (h, o) =>
                {
                    foreach (string path in new[] { "/plain", "/sse/1/10", "/no-such-route" })
                    {
                        RawHttpExchange x = await RawHttpExchange.SendAsync(h.ProxyPort, "GET", path).ConfigureAwait(false);
                        foreach (string name in RequestOnlyHeaders)
                            Check.Equal(0, x.Values(name).Count, path + " has no " + name + " (status " + x.Status + ")");
                    }
                }),
                // Conductor's HA layout: two origins by priority, MaxRetries 1, retries on 5xx off, a long timeout.
                Raw(s, "ClientDisconnectMidStream", "A client that closes mid-stream cancels the origin request: the origin's next write fails, no failover, origin still healthy", 2, ConductorHa, async (h, o) =>
                {
                    const int intervalMs = 100;
                    double closedAt;
                    using (TcpClient client = new TcpClient())
                    {
                        await client.ConnectAsync(IPAddress.Loopback, h.ProxyPort).ConfigureAwait(false);
                        NetworkStream stream = client.GetStream();
                        byte[] request = Encoding.ASCII.GetBytes("GET /sse/200/" + intervalMs + " HTTP/1.1\r\nHost: localhost\r\nAccept: text/event-stream\r\n\r\n");
                        await stream.WriteAsync(request).ConfigureAwait(false);
                        await ReadUntilAsync(stream, RawHttpOrigin.SseEvent(9), 10000).ConfigureAwait(false);
                        closedAt = RawHttpOrigin.Clock.Elapsed.TotalMilliseconds;
                    }

                    double failedAt = await WaitForAsync(() => o[0].SseWriteFailedAt, 5000).ConfigureAwait(false);
                    Check.True(failedAt > 0, "the origin's write failed (it wrote " + o[0].SseEventsWritten + " of 200 events)");
                    double after = failedAt - closedAt;
                    Check.True(after < 1000, "the origin saw the disconnect " + after.ToString("F0") + " ms after the client closed (events are " + intervalMs + " ms apart)");
                    Check.True(o[0].SseEventsWritten <= 15, "the origin stopped after " + o[0].SseEventsWritten + " events, not 200");
                    Check.Equal(0, o[1].RequestCount, "no failover to the standby");

                    V6Response next = await V6IntKit.GetAsync(h, "/plain").ConfigureAwait(false);
                    Check.Equal(200, next.Status, "next request status");
                    Check.Contains(next.Body, "ok GET /plain", "next request answered");
                    Check.Equal(0, o[1].RequestCount, "the primary still serves (not blamed for the disconnect)");
                }),
                Raw(s, "ClientDisconnectBeforeHeaders", "A client that closes before the origin's headers arrive cancels the origin request: its connection closes, no failover", 2, ConductorHa, async (h, o) =>
                {
                    double closedAt;
                    using (TcpClient client = new TcpClient())
                    {
                        await client.ConnectAsync(IPAddress.Loopback, h.ProxyPort).ConfigureAwait(false);
                        NetworkStream stream = client.GetStream();
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("GET /hold/15000 HTTP/1.1\r\nHost: localhost\r\n\r\n")).ConfigureAwait(false);
                        double deadline = RawHttpOrigin.Clock.Elapsed.TotalMilliseconds + 5000;
                        while (o[0].RequestCount < 1 && RawHttpOrigin.Clock.Elapsed.TotalMilliseconds < deadline) await Task.Delay(20).ConfigureAwait(false);
                        Check.Equal(1, o[0].RequestCount, "the request reached the primary");
                        await Task.Delay(300).ConfigureAwait(false);
                        closedAt = RawHttpOrigin.Clock.Elapsed.TotalMilliseconds;
                    }

                    double originClosedAt = await WaitForAsync(() => o[0].HoldClosedAt, 5000).ConfigureAwait(false);
                    Check.True(originClosedAt > 0, "the origin's connection was closed");
                    double after = originClosedAt - closedAt;
                    Check.True(after < 1000, "the origin saw the disconnect " + after.ToString("F0") + " ms after the client closed");
                    await Task.Delay(300).ConfigureAwait(false);
                    Check.Equal(0, o[1].RequestCount, "no failover to the standby");
                    Check.Equal(1, o[0].RequestCount, "not retried on the primary either");

                    V6Response next = await V6IntKit.GetAsync(h, "/plain").ConfigureAwait(false);
                    Check.Equal(200, next.Status, "next request status");
                    Check.Equal(0, o[1].RequestCount, "the primary still serves (not blamed for the disconnect)");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Streaming relay (integration)", cases: cases);
        }

        private static TestSuiteDescriptor LivenessUnitSuite()
        {
            string s = LivenessUnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Url", "The liveness URL follows the port and TLS, and uses loopback for a listener on every address", () =>
                {
                    Check.Equal("http://127.0.0.1:9000/_sb/health", SwitchboardDaemon.LivenessUrl(new WebserverSettings { Hostname = "*", Port = 9000 }), "any address, custom port");
                    WebserverSettings tls = new WebserverSettings { Hostname = "0.0.0.0", Port = 8443 };
                    tls.Ssl.Enable = true;
                    Check.Equal("https://127.0.0.1:8443/_sb/health", SwitchboardDaemon.LivenessUrl(tls), "TLS");
                    Check.Equal("http://10.1.2.3:8000/_sb/health", SwitchboardDaemon.LivenessUrl(new WebserverSettings { Hostname = "10.1.2.3", Port = 8000 }), "a specific address");
                    Check.Equal("http://[::1]:8000/_sb/health", SwitchboardDaemon.LivenessUrl(new WebserverSettings { Hostname = "::1", Port = 8000 }), "IPv6 bracketed");
                    Check.Equal("http://127.0.0.1:8000/_sb/health", SwitchboardDaemon.LivenessUrl(new WebserverSettings { Hostname = "::", Port = 8000 }), "IPv6 any address");
                }),
                PolicyTestKit.Case(s, "File", "The health check file holds the URL; no path writes nothing; an unwritable path returns false", () =>
                {
                    string path = Path.Combine(Path.GetTempPath(), "sb_health_" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        Check.True(SwitchboardDaemon.WriteHealthcheckFile(path, new WebserverSettings { Hostname = "*", Port = 9000 }, null!), "written");
                        Check.Equal("http://127.0.0.1:9000/_sb/health", File.ReadAllText(path), "content");
                    }
                    finally
                    {
                        File.Delete(path);
                    }
                    Check.False(SwitchboardDaemon.WriteHealthcheckFile(null!, new WebserverSettings(), null!), "no path");
                    Check.False(SwitchboardDaemon.WriteHealthcheckFile(Path.Combine(Path.GetTempPath(), "sb_no_such_dir_" + Guid.NewGuid().ToString("N"), "f"), new WebserverSettings(), null!), "missing directory");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Liveness URL (unit)", cases: cases);
        }

        private static TestSuiteDescriptor LivenessSuite()
        {
            string s = LivenessSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Raw(s, "ManagementOff", "With the management API off and a catch-all route, /_sb/health answers 200 itself (GET and HEAD) and never reaches the origin", 1, ConductorHa, async (h, o) =>
                {
                    V6Response get = await V6IntKit.GetAsync(h, "/_sb/health").ConfigureAwait(false);
                    Check.Equal(200, get.Status, "GET status");
                    Check.Equal("OK", get.Body, "GET body");
                    V6Response head = await V6IntKit.SendAsync(h, System.Net.Http.HttpMethod.Head, "/_sb/health", null, null).ConfigureAwait(false);
                    Check.Equal(200, head.Status, "HEAD status");
                    Check.Equal(0, o[0].RequestCount, "the origin was not called");

                    V6Response other = await V6IntKit.GetAsync(h, "/_sb/v1.0/health").ConfigureAwait(false);
                    Check.Contains(other.Body, "ok GET /_sb/v1.0/health", "the management path goes to the catch-all route (gateway listeners never serve management routes)");
                }),
                Raw(s, "ManagementOn", "With the management API on (authentication required), /_sb/health still answers 200 without credentials", 1, null, async (h, o) =>
                {
                    V6Response live = await V6IntKit.GetAsync(h, "/_sb/health").ConfigureAwait(false);
                    Check.Equal(200, live.Status, "liveness");
                    Check.Equal("OK", live.Body, "liveness body");
                    V6Response mgmtLive = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/health"), System.Net.Http.HttpMethod.Get, null, null).ConfigureAwait(false);
                    Check.Equal(200, mgmtLive.Status, "liveness on the management listener");
                    Check.Equal("OK", mgmtLive.Body, "management liveness body");
                    Check.Equal(401, (await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/v1.0/health"), System.Net.Http.HttpMethod.Get, null, null).ConfigureAwait(false)).Status, "the management health route still requires credentials");
                    Check.Equal(0, o[0].RequestCount, "the origin was not called");
                }, management: true),
                Raw(s, "ManagementAtSb", "A management API based at /_sb does not take over /_sb/health: GET and HEAD answer 200 without credentials", 1, null, async (h, o) =>
                {
                    V6Response live = await V6IntKit.GetAsync(h, "/_sb/health").ConfigureAwait(false);
                    Check.Equal(200, live.Status, "GET");
                    Check.Equal("OK", live.Body, "the liveness route, not the management one");
                    Check.Equal(200, (await V6IntKit.SendAsync(h, System.Net.Http.HttpMethod.Head, "/_sb/health", null, null).ConfigureAwait(false)).Status, "HEAD");
                    V6Response mgmtLive = await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/health"), System.Net.Http.HttpMethod.Get, null, null).ConfigureAwait(false);
                    Check.Equal(200, mgmtLive.Status, "GET on the management listener");
                    Check.Equal("OK", mgmtLive.Body, "the liveness route on the management listener, not the management one");
                    Check.Equal(200, (await V6IntKit.SendUrlAsync(h.ManagementUrl("/_sb/health"), System.Net.Http.HttpMethod.Head, null, null).ConfigureAwait(false)).Status, "HEAD on the management listener");
                    Check.Equal(0, o[0].RequestCount, "the origin was not called");
                }, management: true, configureSettings: st => st.Management.BasePath = "/_sb/"),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Liveness route (integration)", cases: cases);
        }

        private static TestSuiteDescriptor FailoverSuite()
        {
            string s = FailoverSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Raw(s, "PostRetriedWhenNotSent", "A POST is retried on the standby when the primary refused the connection", 2, ep =>
                {
                    ep.MaxRetries = 1;
                }, async (h, o) =>
                {
                    o[0].Stop();
                    for (int i = 0; i < 3; i++)
                    {
                        V6Response r = await V6IntKit.SendAsync(h, System.Net.Http.HttpMethod.Post, "/items", null, "{\"n\":" + i + "}").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "POST " + i + " status");
                        Check.Contains(r.Body, "ok POST /items", "POST " + i + " served by the standby");
                    }
                    Check.Equal(3, o[1].RequestCount, "standby received each POST once");
                }),
                Raw(s, "PostNotRetriedWithoutRetries", "With MaxRetries 0 the same POST fails with 502 (the retry is what saves it)", 2, null, async (h, o) =>
                {
                    o[0].Stop();
                    V6Response r = await V6IntKit.SendAsync(h, System.Net.Http.HttpMethod.Post, "/items", null, "{}").ConfigureAwait(false);
                    Check.Equal(502, r.Status, "status");
                    Check.Equal(0, o[1].RequestCount, "standby untouched");
                }),
                Raw(s, "PostNotRetriedAfterSent", "A POST the origin received is not retried; a GET to the same origin is", 2, ep =>
                {
                    ep.MaxRetries = 1;
                }, async (h, o) =>
                {
                    V6Response post = await V6IntKit.SendAsync(h, System.Net.Http.HttpMethod.Post, "/items", null, "{}").ConfigureAwait(false);
                    Check.Equal(502, post.Status, "POST status");
                    Check.Equal(1, o[0].RequestCount, "primary received the POST");
                    Check.Equal(0, o[1].RequestCount, "POST not replayed on the standby");

                    V6Response get = await V6IntKit.GetAsync(h, "/items").ConfigureAwait(false);
                    Check.Equal(200, get.Status, "GET status");
                    Check.Equal(1, o[1].RequestCount, "GET retried on the standby");
                }, dropPrimary: true),
                Raw(s, "PriorityFromSettingsJson", "Priority set in a settings file sends every request to the primary until it is down", 2, null, async (h, o) =>
                {
                    for (int i = 0; i < 6; i++)
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/items").ConfigureAwait(false);
                        Check.Equal(200, r.Status, "status " + i);
                    }
                    Check.Equal(6, o[0].RequestCount, "primary took every request");
                    Check.Equal(0, o[1].RequestCount, "standby idle");
                }, endpointJson: true),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Failover and priority (integration)", cases: cases);
        }

        private static TestSuiteDescriptor OriginProtocolSuite()
        {
            string s = ProtocolSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                H2(s, "DefaultHttp11", "By default the origin is reached over HTTP/1.1", null, async (h, url) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Contains(r.Body, "HTTP/1.1", "origin saw HTTP/1.1");
                }),
                H2(s, "H2c", "Protocol Http2 on an http origin uses h2c", c => c.Protocol = OriginProtocolEnum.Http2, async (h, url) =>
                {
                    V6Response r = await V6IntKit.GetAsync(h, "/proto").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Contains(r.Body, "HTTP/2", "origin saw HTTP/2");
                }),
                H2(s, "H2cStreams", "A chunked body is relayed unchanged over h2c", c => c.Protocol = OriginProtocolEnum.Http2, async (h, url) =>
                {
                    using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                    string body = await http.GetStringAsync(h.Url("/chunks")).ConfigureAwait(false);
                    Check.Equal("alpha|beta|gamma", body, "chunks concatenated, nothing added");
                }),
                H2(s, "MatchClientOverHttp", "MatchClient stays on HTTP/1.1 for an http origin, even for an HTTP/2 client", c => c.Protocol = OriginProtocolEnum.MatchClient, async (h, url) =>
                {
                    using HttpClient http = new HttpClient { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact };
                    using HttpResponseMessage resp = await http.GetAsync(h.Url("/proto")).ConfigureAwait(false);
                    Check.Equal(HttpVersion.Version20, resp.Version, "client used h2c");
                    Check.Contains(await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "HTTP/1.1", "origin saw HTTP/1.1");
                }, clientH2c: true),
                Raw(s, "H2cToHttp11OriginFails", "Http2 to an origin that only speaks HTTP/1.1: the h2c health check fails and requests get 502 (h2c cannot fall back)", 1, null, async (h, o) =>
                {
                    await Task.Delay(1500).ConfigureAwait(false);
                    V6Response r = await V6IntKit.GetAsync(h, "/plain").ConfigureAwait(false);
                    Check.Equal(502, r.Status, "status");
                    Check.False(h.Settings.Origins.Single(x => x.Identifier == "r1").Healthy, "origin never became healthy");
                }, origin: c => c.Protocol = OriginProtocolEnum.Http2, waitForHealthy: false),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Origin protocol (integration)", cases: cases);
        }

        private static TestSuiteDescriptor LoggingSuite()
        {
            string s = LoggingSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(s, "OnWithoutTerminal", "ConsoleLogging true turns console output on without an interactive terminal (containers, redirected stdout)", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        settings.Logging.ConsoleLogging = true;
                        // Alert only, so the case does not flood the test output.
                        settings.Logging.MinimumSeverity = 4;
                    });
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        Check.True(h.Daemon!.Logging.Settings.EnableConsole, "console logging on (stdout redirected: " + Console.IsOutputRedirected + ")");
                        Check.False(h.Daemon.Logging.Settings.DetectConsole, "terminal check skipped");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),
                new TestCaseDescriptor(s, "ManagementNoCache", "Management API responses still carry Cache-Control: no-cache", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: true);
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        string basePath = h.Settings.Management.BasePath.TrimEnd('/');
                        RawHttpExchange x = await RawHttpExchange.SendAsync(h.ManagementPort, "GET", basePath + "/endpoints").ConfigureAwait(false);
                        Check.Equal("no-cache", String.Join(" | ", x.Values("Cache-Control")), "management response (status " + x.Status + ")");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),
                new TestCaseDescriptor(s, "Off", "ConsoleLogging false keeps console output off", async ct =>
                {
                    ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }, configure: settings => settings.Logging.ConsoleLogging = false);
                    try
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);
                        Check.False(h.Daemon!.Logging.Settings.EnableConsole, "console logging off");
                    }
                    finally
                    {
                        h.Dispose();
                    }
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Console logging (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        // Conductor's HIGH_AVAILABILITY.md endpoint: one retry, no retry on 5xx, a ten-minute timeout, 2 s to connect.
        private static void ConductorHa(ApiEndpoint ep)
        {
            ep.MaxRetries = 1;
            ep.RetryOn5xx = false;
            ep.TimeoutMs = 600000;
            ep.Timeouts.ConnectTimeoutMs = 2000;
        }

        // Read until the text has arrived (or fail after the timeout).
        private static async Task ReadUntilAsync(NetworkStream stream, string text, int timeoutMs)
        {
            using CancellationTokenSource cts = new CancellationTokenSource(timeoutMs);
            StringBuilder received = new StringBuilder();
            byte[] buffer = new byte[8192];
            while (received.ToString().IndexOf(text, StringComparison.Ordinal) < 0)
            {
                int read = await stream.ReadAsync(buffer, cts.Token).ConfigureAwait(false);
                if (read <= 0) throw new InvalidOperationException("the stream ended before \"" + text.Trim() + "\" arrived");
                received.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }
        }

        // Poll a time stamp until it is set (positive) or the timeout passes; returns the last value.
        private static async Task<double> WaitForAsync(Func<double> value, int timeoutMs)
        {
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            while (value() <= 0 && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(10).ConfigureAwait(false);
            return value();
        }

        /// <summary>
        /// A case with raw origins r1..rN bound to endpoint "raw" in priority order (r1 preferred), serving GET and
        /// POST on every path.
        /// </summary>
        private static TestCaseDescriptor Raw(
            string suiteId,
            string caseId,
            string name,
            int origins,
            Action<ApiEndpoint>? mutate,
            Func<ProxyHarness, List<RawHttpOrigin>, Task> body,
            bool dropPrimary = false,
            bool endpointJson = false,
            Action<OriginConnectionSettings>? origin = null,
            bool waitForHealthy = true,
            bool h2cListener = false,
            bool management = false,
            Action<SwitchboardSettings>? configureSettings = null)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    List<RawHttpOrigin> raw = new List<RawHttpOrigin>();
                    ProxyHarness? harness = null;
                    try
                    {
                        for (int i = 0; i < origins; i++) raw.Add(new RawHttpOrigin("r" + (i + 1), dropRequests: dropPrimary && i == 0));
                        harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: management, configure: settings =>
                        {
                            if (h2cListener)
                            {
                                settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                                settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                            }
                            ApiEndpoint ep;
                            if (endpointJson)
                            {
                                // Exactly what an sb.json file would contain.
                                string json = "{\"Identifier\":\"raw\",\"Name\":\"raw\","
                                    + "\"Unauthenticated\":{\"ParameterizedUrls\":{\"GET\":[\"/{*rest}\"],\"POST\":[\"/{*rest}\"]}},"
                                    + "\"OriginServers\":[\"r1\",{\"Identifier\":\"r2\",\"Priority\":1}]}";
                                ep = JsonSerializer.Deserialize<ApiEndpoint>(json)!;
                            }
                            else
                            {
                                ep = V6IntKit.Endpoint("raw", "r1", "/{*rest}");
                                V6IntKit.Routes(ep, "POST", "/{*rest}");
                                List<OriginBinding> bindings = new List<OriginBinding>();
                                for (int i = 0; i < raw.Count; i++) bindings.Add(new OriginBinding(raw[i].Name) { Priority = i });
                                ep.OriginServerEntries = bindings;
                            }
                            mutate?.Invoke(ep);
                            configureSettings?.Invoke(settings);
                            settings.Endpoints.Clear();
                            settings.Endpoints.Add(ep);
                            foreach (RawHttpOrigin r in raw)
                            {
                                OriginServer o = new OriginServer
                                {
                                    Identifier = r.Name,
                                    Name = r.Name,
                                    Hostname = "127.0.0.1",
                                    Port = r.Port,
                                    Ssl = false,
                                    // Long enough that the health checker does not notice a stopped origin during the case.
                                    HealthCheckIntervalMs = 60000,
                                    UnhealthyThreshold = 2,
                                    HealthyThreshold = 1,
                                    MaxParallelRequests = 100,
                                    RateLimitRequestsThreshold = 1000
                                };
                                origin?.Invoke(o.Connection);
                                if (!waitForHealthy) o.HealthCheckIntervalMs = 1000;
                                settings.Origins.Add(o);
                            }
                        }, waitForHealthy: waitForHealthy);
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        await body(harness, raw).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness?.Dispose();
                        foreach (RawHttpOrigin r in raw) r.Dispose();
                    }
                });
        }

        /// <summary>
        /// A case with one Watson origin that speaks HTTP/1.1 and h2c, reporting the protocol it received at
        /// <c>/proto</c> and streaming three chunks at <c>/chunks</c>.
        /// </summary>
        private static TestCaseDescriptor H2(
            string suiteId,
            string caseId,
            string name,
            Action<OriginConnectionSettings>? connection,
            Func<ProxyHarness, string, Task> body,
            bool clientH2c = false)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    int port = TestPorts.Next();
                    WebserverSettings ws = new WebserverSettings { Hostname = "127.0.0.1", Port = port };
                    ws.Protocols.EnableHttp2 = true;
                    ws.Protocols.EnableHttp2Cleartext = true;
                    using Webserver server = new Webserver(ws, async ctx =>
                    {
                        if (ctx.Request.Url.RawWithoutQuery == "/chunks")
                        {
                            ctx.Response.ContentType = "text/plain";
                            ctx.Response.ChunkedTransfer = true;
                            await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("alpha|"), false).ConfigureAwait(false);
                            await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("beta|"), false).ConfigureAwait(false);
                            await ctx.Response.SendChunk(Encoding.UTF8.GetBytes("gamma"), true).ConfigureAwait(false);
                            return;
                        }
                        ctx.Response.ContentType = "text/plain";
                        await ctx.Response.Send(ctx.Request.ProtocolVersion ?? "unknown").ConfigureAwait(false);
                    });
                    server.Start();

                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        if (clientH2c)
                        {
                            settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                            settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                        }
                        ApiEndpoint ep = V6IntKit.Endpoint("h2", "h2origin", "/{*rest}");
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        OriginServer o = new OriginServer
                        {
                            Identifier = "h2origin",
                            Name = "h2origin",
                            Hostname = "127.0.0.1",
                            Port = port,
                            Ssl = false,
                            HealthCheckIntervalMs = 60000,
                            HealthyThreshold = 1,
                            MaxParallelRequests = 100,
                            RateLimitRequestsThreshold = 1000
                        };
                        connection?.Invoke(o.Connection);
                        settings.Origins.Add(o);
                    });
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        await body(harness, "http://127.0.0.1:" + port).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                        try { server.Stop(); } catch (Exception) { }
                    }
                });
        }

        #endregion
    }
}
