namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;

    using Microsoft.IdentityModel.JsonWebTokens;
    using Microsoft.IdentityModel.Tokens;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// The compatibility contract of the 7.1.0 plan (E0.2 in <c>archive/ENHANCEMENTS_FOR_PEPPERX_PLAN.md</c>): a 7.0.1
    /// configuration, with no hook assigned and no setting added after 7.0.1, driven through every endpoint policy area,
    /// WebSocket upgrades, server-sent events, gRPC, and TCP endpoints. Each case compares what the recording origin
    /// received and what the client received with a golden computed from the case's inputs (<see cref="CompatWire"/>
    /// explains the format and the normalization). A change that alters a single header, its order, its case, or a body
    /// byte on a 7.0.1 configuration fails here.
    /// <para>
    /// Normalized, and only these: the values of <c>Date</c>, <c>x-sb-request-id</c>, <c>traceparent</c>, and
    /// <c>tracestate</c> in every message; chunk boundaries (bodies are compared after transfer decoding); and, per case,
    /// the values named in that case: the rate limit wait (<c>RateLimit-Reset</c>, <c>Retry-After</c>, the number in the
    /// 429 body, and that response's <c>Content-Length</c>), cache <c>Age</c>, the affinity cookie value (its attributes
    /// are compared), the <c>Content-Length</c> of a gzip body (the decoded body is compared), and the HTTP/2 response
    /// header order of the gRPC case (sorted by name). Ports, per-run nonces, and the origin a balancer picked are
    /// placeholders filled in from the inputs.
    /// </para>
    /// <para>
    /// Not covered: TLS listeners and TLS origins (V6TlsIntegration and V6OriginTls cover them), HTTP/3, shared stores
    /// (Redis, PepperX), ACME, and the management API (unchanged by design and covered by its own suites).
    /// </para>
    /// Later items rerun this suite unchanged to prove no regression; an item that changes behavior on purpose for a
    /// 7.0.1 configuration needs maintainer approval (decision D1) and updates the golden with the reason.
    /// </summary>
    public static class CompatSuites
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "Compat";

        /// <summary>
        /// The Compat suite.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    new TestSuiteDescriptor(
                        suiteId: SuiteId,
                        displayName: "Compatibility contract: 7.0.1 configuration, byte-identical wire behavior",
                        cases: Cases(),
                        afterSuiteAsync: CompatHarness.ReleaseAsync)
                };
            }
        }

        #endregion

        #region Private-Members

        private const int TimeoutMs = 30000;

        #endregion

        #region Private-Methods

        private static List<TestCaseDescriptor> Cases()
        {
            return new List<TestCaseDescriptor>
            {
                Case("PlainGet", "GET with a query, end-to-end, hop-by-hop, and blocked headers", PlainGetAsync),
                Case("PostContentLength", "POST with a binary Content-Length body arrives byte for byte", PostContentLengthAsync),
                Case("PostChunked", "POST with a chunked body is streamed to the origin chunked", PostChunkedAsync),
                Case("Methods", "PUT, PATCH, and DELETE", MethodsAsync),
                Case("Head", "HEAD answers the origin's headers, its Content-Length, and no body", HeadAsync),
                Case("ChunkedResponse", "A chunked origin response is relayed chunked", ChunkedResponseAsync),
                Case("ServerSentEvents", "Server-sent events are relayed byte for byte", ServerSentEventsAsync),
                Case("WebSocket", "A WebSocket upgrade and one message each way through the tunnel", WebSocketAsync),
                Case("BodyTooLarge", "A body over MaxRequestBodySize is answered 413 without reaching the origin", BodyTooLargeAsync),
                Case("NoEndpoint", "A request that matches no endpoint is answered 400", NoEndpointAsync),
                Case("RewriteUrls", "RewriteUrls changes the path the origin sees and keeps the query", RewriteAsync),
                Case("Hosts", "Hosts: the endpoint serves its host only", HostsAsync),
                Case("MatchConditions", "MatchConditions: a header picks the endpoint", MatchConditionsAsync),
                Case("HeaderRules", "HeaderRules: request and response set, add, and remove", HeaderRulesAsync),
                Case("RateLimit", "RateLimit: headers on allowed requests and 429 past the limit", RateLimitAsync),
                Case("Cors", "Cors: preflight answered by the gateway, actual request decorated", CorsAsync),
                Case("AffinityCookie", "Affinity: the cookie is issued and pins the origin", AffinityAsync),
                Case("ApiKey", "Authentication.ApiKey: the key is stripped; a missing key is 401", ApiKeyAsync),
                Case("Jwt", "Authentication.Jwt: claims are forwarded; a missing token is 401", JwtAsync),
                Case("LegacyCallback", "The AuthenticateAndAuthorize callback: allowed and denied", LegacyCallbackAsync),
                Case("IpFilter", "IpFilter: a denied client is answered 403", IpFilterAsync),
                Case("Maintenance", "Maintenance: status, body, and Retry-After", MaintenanceAsync),
                Case("RetryPolicy", "RetryPolicy: a 503 is retried and the retry is identical", RetryAsync),
                Case("Timeouts", "Timeouts: a response headers timeout is answered 504", TimeoutsAsync),
                Case("Compression", "Compression: gzip on request, decoded body identical", CompressionAsync),
                Case("Cache", "Cache: a miss is stored and the next request is a hit without the origin", CacheAsync),
                Case("PinningRules", "PinningRules: a header pins the request to an origin", PinningAsync),
                Case("History", "History capture leaves the wire unchanged", HistoryAsync),
                Case("Grpc", "gRPC unary over h2c: message, headers, and trailers", GrpcAsync),
                Case("Tcp", "TCP endpoint: bytes relayed both ways unchanged", TcpAsync),
                Case("TcpProxyProtocolV2", "TCP endpoint with PROXY v2: the header the origin sees, then the bytes", TcpProxyV2Async)
            };
        }

        private static TestCaseDescriptor Case(string caseId, string name, Func<CompatHarness, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: SuiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    CompatHarness h = await CompatHarness.GetAsync(ct).ConfigureAwait(false);
                    await body(h, ct).ConfigureAwait(false);
                });
        }

        // ---------------------------------------------------------------- baseline

        private static async Task PlainGetAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "GET", "/c/plain/get/42?b=2&a=1&a=3", null, token,
                "Accept: application/json",
                "User-Agent: compat-client/1.0",
                "X-Custom: one",
                "X-Custom: two",
                "x-blocked-secret: hide-me",
                "Cookie: session=abc; theme=dark",
                "Keep-Alive: timeout=5",
                "Upgrade-Insecure-Requests: 1").ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/plain/get/", token).ConfigureAwait(false);

            CompatWire.AssertHead(CompatGoldens.PlainGetOrigin, request, h.Values, "origin request");
            CompatWire.AssertBytes(Array.Empty<byte>(), request.Body, "origin request body");
            CompatWire.AssertHead(CompatGoldens.PlainGetClient, response, h.Values, "client response");
            CompatWire.AssertBody(CompatRecordingOrigin.DefaultBody("compat-a", "GET", "/c/plain/get/42?b=2&a=1&a=3", 0), response.Body, "client body");
        }

        private static async Task PostContentLengthAsync(CompatHarness h, CancellationToken token)
        {
            byte[] body = new byte[512];
            for (int i = 0; i < body.Length; i++) body[i] = (byte)(i % 256);
            CompatHttpMessage response = await SendAsync(h, "POST", "/c/plain/post-cl", body, token,
                "Content-Type: application/octet-stream",
                "Content-Length: 512").ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/plain/post-cl", token).ConfigureAwait(false);

            CompatWire.AssertHead(CompatGoldens.PostContentLengthOrigin, request, h.Values, "origin request");
            CompatWire.AssertBytes(body, request.Body, "origin request body");
            CompatWire.AssertHead(CompatGoldens.PostContentLengthClient, response, h.Values, "client response");
            CompatWire.AssertBody(CompatRecordingOrigin.DefaultBody("compat-a", "POST", "/c/plain/post-cl", 512), response.Body, "client body");
        }

        private static async Task PostChunkedAsync(CompatHarness h, CancellationToken token)
        {
            byte[] framed = Encoding.ASCII.GetBytes("5\r\nhello\r\n7\r\n, world\r\n1\r\n!\r\n0\r\n\r\n");
            CompatHttpMessage response = await SendAsync(h, "POST", "/c/plain/post-chunked", framed, token,
                "Content-Type: text/plain",
                "Transfer-Encoding: chunked").ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/plain/post-chunked", token).ConfigureAwait(false);

            CompatWire.AssertHead(CompatGoldens.PostChunkedOrigin, request, h.Values, "origin request");
            CompatWire.AssertBody("hello, world!", request.Body, "origin request body (decoded)");
            CompatWire.AssertHead(CompatGoldens.PostChunkedClient, response, h.Values, "client response");
            CompatWire.AssertBody(CompatRecordingOrigin.DefaultBody("compat-a", "POST", "/c/plain/post-chunked", 13), response.Body, "client body");
        }

        private static async Task MethodsAsync(CompatHarness h, CancellationToken token)
        {
            byte[] json = Encoding.UTF8.GetBytes("{\"name\":\"compat\"}");
            CompatHttpMessage put = await SendAsync(h, "PUT", "/c/plain/methods/put", json, token,
                "Content-Type: application/json",
                "Content-Length: " + json.Length).ConfigureAwait(false);
            CompatHttpMessage putRequest = await OneAsync(h.OriginA, "/c/plain/methods/put", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.PutOrigin, putRequest, h.Values, "PUT origin request");
            CompatWire.AssertBytes(json, putRequest.Body, "PUT origin request body");
            CompatWire.AssertHead(CompatGoldens.PutClient, put, h.Values, "PUT client response");

            CompatHttpMessage patch = await SendAsync(h, "PATCH", "/c/plain/methods/patch", json, token,
                "Content-Type: application/merge-patch+json",
                "Content-Length: " + json.Length).ConfigureAwait(false);
            CompatHttpMessage patchRequest = await OneAsync(h.OriginA, "/c/plain/methods/patch", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.PatchOrigin, patchRequest, h.Values, "PATCH origin request");
            CompatWire.AssertBytes(json, patchRequest.Body, "PATCH origin request body");
            CompatWire.AssertHead(CompatGoldens.PatchClient, patch, h.Values, "PATCH client response");

            CompatHttpMessage delete = await SendAsync(h, "DELETE", "/c/plain/methods/delete", null, token).ConfigureAwait(false);
            CompatHttpMessage deleteRequest = await OneAsync(h.OriginA, "/c/plain/methods/delete", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.DeleteOrigin, deleteRequest, h.Values, "DELETE origin request");
            CompatWire.AssertHead(CompatGoldens.DeleteClient, delete, h.Values, "DELETE client response");
            CompatWire.AssertBody(CompatRecordingOrigin.DefaultBody("compat-a", "DELETE", "/c/plain/methods/delete", 0), delete.Body, "DELETE client body");
        }

        private static async Task HeadAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "HEAD", "/c/plain/head", null, token).ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/plain/head", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.HeadOrigin, request, h.Values, "origin request");
            CompatWire.AssertHead(CompatGoldens.HeadClient, response, h.Values, "client response");
            CompatWire.AssertBytes(Array.Empty<byte>(), response.Body, "no body");
        }

        private static async Task ChunkedResponseAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "GET", "/c/plain/stream/chunked", null, token).ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/plain/stream/chunked", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.ChunkedOrigin, request, h.Values, "origin request");
            CompatWire.AssertHead(CompatGoldens.ChunkedClient, response, h.Values, "client response");
            Check.True(response.ChunkedComplete, "chunked framing ended with the zero-length chunk");
            CompatWire.AssertBody(CompatRecordingOrigin.ChunkedBody(), response.Body, "client body (decoded)");
        }

        private static async Task ServerSentEventsAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "GET", "/c/plain/events/sse", null, token,
                "Accept: text/event-stream",
                "Last-Event-ID: 7").ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/plain/events/sse", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.SseOrigin, request, h.Values, "origin request");
            CompatWire.AssertHead(CompatGoldens.SseClient, response, h.Values, "client response");
            Check.True(response.ChunkedComplete, "chunked framing ended with the zero-length chunk");
            CompatWire.AssertBody(CompatRecordingOrigin.SseBody(), response.Body, "event stream (decoded)");
        }

        private static async Task WebSocketAsync(CompatHarness h, CancellationToken token)
        {
            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeoutMs);
            using TcpClient client = new TcpClient { NoDelay = true };
            await client.ConnectAsync("127.0.0.1", h.ProxyPort, cts.Token).ConfigureAwait(false);
            NetworkStream stream = client.GetStream();
            byte[] upgrade = Encoding.ASCII.GetBytes("GET /c/plain/socket/ws?room=1 HTTP/1.1\r\n"
                + "Host: 127.0.0.1:" + h.ProxyPort + "\r\n"
                + "Upgrade: websocket\r\n"
                + "Connection: Upgrade\r\n"
                + "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n"
                + "Sec-WebSocket-Version: 13\r\n"
                + "Sec-WebSocket-Protocol: chat\r\n"
                + "Origin: https://app.example\r\n\r\n");
            await stream.WriteAsync(upgrade, 0, upgrade.Length, cts.Token).ConfigureAwait(false);
            CompatByteReader reader = new CompatByteReader(stream);
            string? head = await reader.ReadHeadAsync(cts.Token).ConfigureAwait(false);
            Check.True(head != null, "a 101 head arrived");
            CompatHttpMessage response = CompatWire.ParseHead(head!);

            byte[] payload = Encoding.UTF8.GetBytes("hello");
            byte[] mask = new byte[] { 0x11, 0x22, 0x33, 0x44 };
            byte[] frame = new byte[6 + payload.Length];
            frame[0] = 0x81;
            frame[1] = (byte)(0x80 | payload.Length);
            Buffer.BlockCopy(mask, 0, frame, 2, 4);
            for (int i = 0; i < payload.Length; i++) frame[6 + i] = (byte)(payload[i] ^ mask[i % 4]);
            await stream.WriteAsync(frame, 0, frame.Length, cts.Token).ConfigureAwait(false);
            byte[] echoed = await reader.ReadExactAsync(2 + 10, cts.Token).ConfigureAwait(false);

            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/plain/socket/ws", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.WebSocketOrigin, request, h.Values, "origin upgrade request");
            CompatWire.AssertHead(CompatGoldens.WebSocketClient, response, h.Values, "client 101 response");
            byte[] expected = new byte[12];
            expected[0] = 0x81;
            expected[1] = 10;
            Buffer.BlockCopy(Encoding.UTF8.GetBytes("echo:hello"), 0, expected, 2, 10);
            CompatWire.AssertBytes(expected, echoed, "origin frame relayed to the client");
        }

        private static async Task BodyTooLargeAsync(CompatHarness h, CancellationToken token)
        {
            byte[] body = Encoding.ASCII.GetBytes("0123456789abcdef0123456789abcdef");
            CompatHttpMessage response = await SendAsync(h, "POST", "/c/limit/upload", body, token,
                "Content-Type: application/octet-stream",
                "Content-Length: 32").ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.BodyTooLargeClient, response, h.Values, "client response");
            CompatWire.AssertBody(CompatGoldens.BodyTooLargeBody, response.Body, "client body");
            await NoneAsync(h.OriginA, "/c/limit/", token).ConfigureAwait(false);
        }

        private static async Task NoEndpointAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "GET", "/c/nowhere/at/all", null, token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.NoEndpointClient, response, h.Values, "client response");
            CompatWire.AssertBody(CompatGoldens.NoEndpointBody, response.Body, "client body");
        }

        // ---------------------------------------------------------------- policies

        private static async Task RewriteAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "GET", "/c/rewrite/users/7?expand=roles", null, token).ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/internal/v2/users/7", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.RewriteOrigin, request, h.Values, "origin request");
            CompatWire.AssertHead(CompatGoldens.RewriteClient, response, h.Values, "client response");
            CompatWire.AssertBody(CompatRecordingOrigin.DefaultBody("compat-a", "GET", "/internal/v2/users/7?expand=roles", 0), response.Body, "client body");
        }

        private static async Task HostsAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendHostAsync(h, "GET", "/c/hosts/one", "compat.example", null, token).ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginB, "/c/hosts/one", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.HostsOrigin, request, h.Values, "origin request");
            CompatWire.AssertHead(CompatGoldens.HostsClient, response, h.Values, "client response");

            CompatHttpMessage other = await SendHostAsync(h, "GET", "/c/hosts/two", "other.example", null, token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.NoEndpointClient, other, h.Values, "other host response");
            CompatWire.AssertBody(CompatGoldens.NoEndpointBody, other.Body, "other host body");
            await NoneAsync(h.OriginB, "/c/hosts/two", token).ConfigureAwait(false);
        }

        private static async Task MatchConditionsAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage blue = await SendAsync(h, "GET", "/c/match/blue", null, token, "X-Tenant: blue").ConfigureAwait(false);
            CompatHttpMessage blueRequest = await OneAsync(h.OriginB, "/c/match/blue", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.MatchBlueOrigin, blueRequest, h.Values, "conditioned origin request");
            CompatWire.AssertHead(CompatGoldens.MatchBlueClient, blue, h.Values, "conditioned client response");

            CompatHttpMessage plain = await SendAsync(h, "GET", "/c/match/plain", null, token, "X-Tenant: red").ConfigureAwait(false);
            CompatHttpMessage plainRequest = await OneAsync(h.OriginA, "/c/match/plain", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.MatchDefaultOrigin, plainRequest, h.Values, "default origin request");
            CompatWire.AssertHead(CompatGoldens.MatchDefaultClient, plain, h.Values, "default client response");
        }

        private static async Task HeaderRulesAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "GET", "/c/headers/rules", null, token,
                "X-Remove-Me: secret",
                "X-Multi: first",
                "X-Added: from-client").ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/headers/rules", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.HeaderRulesOrigin, request, h.Values, "origin request");
            CompatWire.AssertHead(CompatGoldens.HeaderRulesClient, response, h.Values, "client response");
        }

        private static async Task RateLimitAsync(CompatHarness h, CancellationToken token)
        {
            string key = Nonce();
            Dictionary<string, string> values = With(h, "key", key);
            CompatHttpMessage first = await SendAsync(h, "GET", "/c/ratelimit/" + key + "/1", null, token, "X-Client-Key: " + key).ConfigureAwait(false);
            CompatHttpMessage firstRequest = await OneAsync(h.OriginA, "/c/ratelimit/" + key + "/1", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.RateLimitOrigin, firstRequest, values, "origin request");
            CompatWire.AssertHead(CompatGoldens.RateLimitFirstClient, first, values, "first client response", "RateLimit-Reset");

            CompatHttpMessage second = await SendAsync(h, "GET", "/c/ratelimit/" + key + "/2", null, token, "X-Client-Key: " + key).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.RateLimitSecondClient, second, values, "second client response", "RateLimit-Reset");

            CompatHttpMessage third = await SendAsync(h, "GET", "/c/ratelimit/" + key + "/3", null, token, "X-Client-Key: " + key).ConfigureAwait(false);
            // The wait until the window ends is in Retry-After, RateLimit-Reset, and the body text (whose length changes
            // with the number of digits), so those values and the Content-Length are masked.
            CompatWire.AssertHead(CompatGoldens.RateLimitRejectedClient, third, values, "rejected client response", "RateLimit-Reset", "Retry-After", "Content-Length");
            string rejected = Regex.Replace(Encoding.UTF8.GetString(third.Body), "retry after [0-9]+ second", "retry after " + CompatWire.Masked + " second");
            CompatWire.AssertBody(CompatGoldens.RateLimitRejectedBody, Encoding.UTF8.GetBytes(rejected), "rejected body");
            await NoneAsync(h.OriginA, "/c/ratelimit/" + key + "/3", token).ConfigureAwait(false);
        }

        private static async Task CorsAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage preflight = await SendAsync(h, "OPTIONS", "/c/cors/data", null, token,
                "Origin: https://app.example",
                "Access-Control-Request-Method: GET",
                "Access-Control-Request-Headers: X-Custom").ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.CorsPreflightClient, preflight, h.Values, "preflight response");
            CompatWire.AssertBytes(Array.Empty<byte>(), preflight.Body, "preflight body");
            await NoneAsync(h.OriginA, "/c/cors/data", token).ConfigureAwait(false);

            CompatHttpMessage actual = await SendAsync(h, "GET", "/c/cors/data", null, token,
                "Origin: https://app.example",
                "X-Custom: yes").ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/cors/data", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.CorsOrigin, request, h.Values, "origin request");
            CompatWire.AssertHead(CompatGoldens.CorsClient, actual, h.Values, "client response");
        }

        private static async Task AffinityAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage first = await SendAsync(h, "GET", "/c/affinity/first", null, token).ConfigureAwait(false);
            string? cookie = first.Header("Set-Cookie");
            Check.True(cookie != null && cookie.StartsWith("sb_compat=", StringComparison.Ordinal), "affinity cookie issued: " + cookie);
            string origin = first.Header("x-sb-origin-id") ?? "";
            CompatWire.AssertHead(CompatGoldens.AffinityFirstClient, first, With(h, "origin", origin), "first client response", "Set-Cookie");
            Check.Equal(CompatGoldens.AffinityCookieAttributes, cookie!.Substring(cookie.IndexOf(';')), "cookie attributes");

            string pair = cookie.Substring(0, cookie.IndexOf(';'));
            for (int i = 0; i < 4; i++)
            {
                CompatHttpMessage pinned = await SendAsync(h, "GET", "/c/affinity/again-" + i, null, token, "Cookie: " + pair).ConfigureAwait(false);
                CompatWire.AssertHead(CompatGoldens.AffinityPinnedClient, pinned, With(h, "origin", origin), "pinned client response " + i);
            }
            CompatRecordingOrigin pinnedOrigin = origin == "compat-a" ? h.OriginA : h.OriginB;
            List<CompatHttpMessage> requests = await pinnedOrigin.WaitForAsync("/c/affinity/again-", 4, TimeoutMs, token).ConfigureAwait(false);
            Check.True(requests.Count >= 4, "every pinned request reached " + origin);
            CompatWire.AssertHead(CompatGoldens.AffinityPinnedOrigin, requests[requests.Count - 1], With(h, "originPort", pinnedOrigin.Port.ToString(), "cookie", pair), "pinned origin request");
        }

        private static async Task ApiKeyAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage allowed = await SendAsync(h, "GET", "/c/apikey/ok", null, token, "X-Api-Key: " + CompatHarness.ApiKey).ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/apikey/ok", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.ApiKeyOrigin, request, h.Values, "origin request");
            CompatWire.AssertHead(CompatGoldens.ApiKeyClient, allowed, h.Values, "client response");

            CompatHttpMessage denied = await SendAsync(h, "GET", "/c/apikey/denied", null, token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.ApiKeyDeniedClient, denied, h.Values, "denied client response");
            CompatWire.AssertBody(CompatGoldens.ApiKeyDeniedBody, denied.Body, "denied body");
            await NoneAsync(h.OriginA, "/c/apikey/denied", token).ConfigureAwait(false);
        }

        private static async Task JwtAsync(CompatHarness h, CancellationToken token)
        {
            string jwt = Token("alice");
            Dictionary<string, string> values = With(h, "jwt", jwt);
            CompatHttpMessage allowed = await SendAsync(h, "GET", "/c/jwt/ok", null, token, "Authorization: Bearer " + jwt).ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/jwt/ok", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.JwtOrigin, request, values, "origin request");
            CompatWire.AssertHead(CompatGoldens.JwtClient, allowed, values, "client response");

            CompatHttpMessage denied = await SendAsync(h, "GET", "/c/jwt/denied", null, token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.JwtDeniedClient, denied, values, "denied client response");
            CompatWire.AssertBody(CompatGoldens.JwtDeniedBody, denied.Body, "denied body");
            await NoneAsync(h.OriginA, "/c/jwt/denied", token).ConfigureAwait(false);
        }

        private static async Task LegacyCallbackAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage allowed = await SendAsync(h, "GET", "/c/legacy/ok", null, token, "Authorization: Basic Y29tcGF0OmNvbXBhdA==").ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/legacy/ok", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.LegacyOrigin, request, h.Values, "origin request");
            CompatWire.AssertHead(CompatGoldens.LegacyClient, allowed, h.Values, "client response");

            CompatHttpMessage denied = await SendAsync(h, "GET", "/c/legacy/denied", null, token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.LegacyDeniedClient, denied, h.Values, "denied client response");
            CompatWire.AssertBody(CompatGoldens.LegacyDeniedBody, denied.Body, "denied body");
            await NoneAsync(h.OriginA, "/c/legacy/denied", token).ConfigureAwait(false);
        }

        private static async Task IpFilterAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "GET", "/c/ipfilter/blocked", null, token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.IpFilterClient, response, h.Values, "client response");
            CompatWire.AssertBody(CompatGoldens.IpFilterBody, response.Body, "client body");
            await NoneAsync(h.OriginA, "/c/ipfilter/", token).ConfigureAwait(false);
        }

        private static async Task MaintenanceAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "GET", "/c/maintenance/any", null, token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.MaintenanceClient, response, h.Values, "client response");
            CompatWire.AssertBody("down for maintenance", response.Body, "client body");
            await NoneAsync(h.OriginA, "/c/maintenance/", token).ConfigureAwait(false);
        }

        private static async Task RetryAsync(CompatHarness h, CancellationToken token)
        {
            string nonce = Nonce();
            string path = "/c/retry/" + nonce + "/fail-once";
            CompatHttpMessage response = await SendAsync(h, "GET", path, null, token, "X-Custom: retry").ConfigureAwait(false);

            // The first attempt gets 503 from one origin; the retry goes to the other, which answers.
            string retryOrigin = response.Header("x-sb-origin-id") ?? "";
            CompatRecordingOrigin second = retryOrigin == "compat-a" ? h.OriginA : h.OriginB;
            CompatRecordingOrigin first = retryOrigin == "compat-a" ? h.OriginB : h.OriginA;
            CompatHttpMessage firstRequest = await OneAsync(first, path, token).ConfigureAwait(false);
            CompatHttpMessage retryRequest = await OneAsync(second, path, token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.RetryOrigin, firstRequest, With(h, "nonce", nonce, "originPort", first.Port.ToString()), "first attempt");
            CompatWire.AssertHead(CompatGoldens.RetryOrigin, retryRequest, With(h, "nonce", nonce, "originPort", second.Port.ToString()), "retry");
            CompatWire.AssertHead(CompatGoldens.RetryClient, response, With(h, "nonce", nonce, "origin", retryOrigin), "client response");
            CompatWire.AssertBody(CompatRecordingOrigin.DefaultBody(retryOrigin, "GET", path, 0), response.Body, "client body");
        }

        private static async Task TimeoutsAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "GET", "/c/timeouts/slow", null, token).ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/timeouts/slow", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.TimeoutsOrigin, request, h.Values, "origin request");
            CompatWire.AssertHead(CompatGoldens.TimeoutsClient, response, h.Values, "client response");
            CompatWire.AssertBody(CompatGoldens.TimeoutsBody, response.Body, "client body");
        }

        private static async Task CompressionAsync(CompatHarness h, CancellationToken token)
        {
            CompatHttpMessage response = await SendAsync(h, "GET", "/c/compression/big", null, token, "Accept-Encoding: gzip").ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/compression/big", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.CompressionOrigin, request, h.Values, "origin request");
            // The compressed length depends on the compressor, not on Switchboard's wire contract; the decoded body is exact.
            CompatWire.AssertHead(CompatGoldens.CompressionClient, response, h.Values, "client response", "Content-Length");
            using MemoryStream compressed = new MemoryStream(response.Body);
            using GZipStream gzip = new GZipStream(compressed, CompressionMode.Decompress);
            using MemoryStream plain = new MemoryStream();
            await gzip.CopyToAsync(plain, token).ConfigureAwait(false);
            CompatWire.AssertBody(CompatRecordingOrigin.BigBody(), plain.ToArray(), "client body (gunzipped)");
        }

        private static async Task CacheAsync(CompatHarness h, CancellationToken token)
        {
            string nonce = Nonce();
            Dictionary<string, string> values = With(h, "nonce", nonce);
            string path = "/c/cache/" + nonce + "/cacheable";
            CompatHttpMessage miss = await SendAsync(h, "GET", path, null, token).ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, path, token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.CacheOrigin, request, values, "origin request");
            CompatWire.AssertHead(CompatGoldens.CacheMissClient, miss, values, "miss response");
            string body = CompatRecordingOrigin.DefaultBody("compat-a", "GET", path, 0);
            CompatWire.AssertBody(body, miss.Body, "miss body");

            CompatHttpMessage hit = await SendAsync(h, "GET", path, null, token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.CacheHitClient, hit, values, "hit response", "Age");
            CompatWire.AssertBody(body, hit.Body, "hit body");
            await Task.Delay(250, token).ConfigureAwait(false);
            Check.Equal(1, h.OriginA.Recorded(path).Count, "the hit did not reach the origin");
        }

        private static async Task PinningAsync(CompatHarness h, CancellationToken token)
        {
            for (int i = 0; i < 3; i++)
            {
                CompatHttpMessage response = await SendAsync(h, "GET", "/c/pinning/pinned-" + i, null, token, "X-Pin: b").ConfigureAwait(false);
                CompatWire.AssertHead(CompatGoldens.PinningClient, response, h.Values, "pinned client response " + i);
            }
            List<CompatHttpMessage> requests = await h.OriginB.WaitForAsync("/c/pinning/pinned-", 3, TimeoutMs, token).ConfigureAwait(false);
            Check.Equal(3, requests.Count, "every pinned request reached compat-b");
            CompatWire.AssertHead(CompatGoldens.PinningOrigin, requests[2], h.Values, "pinned origin request");
            Check.Equal(0, h.OriginA.Recorded("/c/pinning/pinned-").Count, "compat-a saw none");
        }

        private static async Task HistoryAsync(CompatHarness h, CancellationToken token)
        {
            byte[] json = Encoding.UTF8.GetBytes("{\"capture\":true}");
            CompatHttpMessage response = await SendAsync(h, "POST", "/c/history/capture", json, token,
                "Content-Type: application/json",
                "Content-Length: " + json.Length).ConfigureAwait(false);
            CompatHttpMessage request = await OneAsync(h.OriginA, "/c/history/capture", token).ConfigureAwait(false);
            CompatWire.AssertHead(CompatGoldens.HistoryOrigin, request, h.Values, "origin request");
            CompatWire.AssertBytes(json, request.Body, "origin request body");
            CompatWire.AssertHead(CompatGoldens.HistoryClient, response, h.Values, "client response");
        }

        // ---------------------------------------------------------------- gRPC and TCP

        private static async Task GrpcAsync(CompatHarness h, CancellationToken token)
        {
            byte[] message = GrpcTestOrigin.Frame(Encoding.UTF8.GetBytes("compat"));
            using HttpClient http = new HttpClient { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact };
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + h.H2Port + "/test.Echo/Unary");
            req.Version = HttpVersion.Version20;
            req.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            req.Headers.TryAddWithoutValidation("te", "trailers");
            req.Content = new ByteArrayContent(message);
            req.Content.Headers.TryAddWithoutValidation("Content-Type", "application/grpc");
            using HttpResponseMessage resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            byte[] body = await resp.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);

            // HTTP/2 carries headers in HPACK blocks, so the order is the one HttpClient reports; names are lowercase.
            CompatHttpMessage seen = new CompatHttpMessage { StartLine = "HTTP/2 " + (int)resp.StatusCode };
            foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.Headers.Concat(resp.Content.Headers).OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                foreach (string value in kvp.Value) seen.Headers.Add(new KeyValuePair<string, string>(kvp.Key.ToLowerInvariant(), value));
            }
            CompatWire.AssertHead(CompatGoldens.GrpcClient, seen, h.Values, "client response headers (sorted by name)");
            CompatWire.AssertBytes(message, body, "reply message");

            CompatHttpMessage trailers = new CompatHttpMessage { StartLine = "trailers" };
            foreach (KeyValuePair<string, IEnumerable<string>> kvp in resp.TrailingHeaders.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                foreach (string value in kvp.Value) trailers.Headers.Add(new KeyValuePair<string, string>(kvp.Key.ToLowerInvariant(), value));
            }
            // x-saw-te and x-saw-host are what the gRPC origin received: te: trailers and its own authority.
            CompatWire.AssertHead(CompatGoldens.GrpcTrailers, trailers, h.Values, "client trailers (sorted by name)");
        }

        private static async Task TcpAsync(CompatHarness h, CancellationToken token)
        {
            byte[] payload = TcpPayload();
            int before = h.TcpRecords.Count;
            byte[] reply = await TcpExchangeAsync(h.TcpPort, payload, null, token).ConfigureAwait(false);
            CompatWire.AssertBytes(Echo(payload), reply, "client received");
            byte[] recorded = await TcpRecordAsync(h.TcpRecords, before, token).ConfigureAwait(false);
            CompatWire.AssertBytes(payload, recorded, "origin received");
        }

        private static async Task TcpProxyV2Async(CompatHarness h, CancellationToken token)
        {
            byte[] payload = TcpPayload();
            int before = h.TcpPp2Records.Count;
            IPEndPoint[] local = new IPEndPoint[1];
            byte[] reply = await TcpExchangeAsync(h.TcpPp2Port, payload, local, token).ConfigureAwait(false);
            byte[] recorded = await TcpRecordAsync(h.TcpPp2Records, before, token).ConfigureAwait(false);

            // PROXY v2 (HAProxy spec section 2.2): signature, version 2 command PROXY, TCP over IPv4, length, source and
            // destination address and port, then the 0xE0 TLV with the listener Id. Built here by hand from the inputs.
            byte[] tlvValue = Encoding.UTF8.GetBytes(CompatHarness.TcpPp2ListenerId);
            int length = 12 + 3 + tlvValue.Length;
            List<byte> header = new List<byte> { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A, 0x21, 0x11, (byte)(length >> 8), (byte)(length & 0xFF) };
            header.AddRange(new byte[] { 127, 0, 0, 1, 127, 0, 0, 1 });
            header.Add((byte)(local[0].Port >> 8));
            header.Add((byte)(local[0].Port & 0xFF));
            header.Add((byte)(h.TcpPp2Port >> 8));
            header.Add((byte)(h.TcpPp2Port & 0xFF));
            header.Add(0xE0);
            header.Add((byte)(tlvValue.Length >> 8));
            header.Add((byte)(tlvValue.Length & 0xFF));
            header.AddRange(tlvValue);
            header.AddRange(payload);
            CompatWire.AssertBytes(header.ToArray(), recorded, "origin received (PROXY v2 header, then the bytes)");

            // The origin echoes everything it read, the PROXY header included.
            CompatWire.AssertBytes(Echo(header.ToArray()), reply, "client received");
        }

        // ---------------------------------------------------------------- helpers

        private static Task<CompatHttpMessage> SendAsync(CompatHarness h, string method, string target, byte[]? body, CancellationToken token, params string[] headerLines)
        {
            return SendHostAsync(h, method, target, "127.0.0.1:" + h.ProxyPort, body, token, headerLines);
        }

        private static Task<CompatHttpMessage> SendHostAsync(CompatHarness h, string method, string target, string host, byte[]? body, CancellationToken token, params string[] headerLines)
        {
            byte[] request = CompatRawClient.Build(method, target, host, headerLines, body);
            return CompatRawClient.SendAsync(h.ProxyPort, method, request, TimeoutMs, token);
        }

        private static async Task<CompatHttpMessage> OneAsync(CompatRecordingOrigin origin, string targetPrefix, CancellationToken token)
        {
            List<CompatHttpMessage> found = await origin.WaitForAsync(targetPrefix, 1, TimeoutMs, token).ConfigureAwait(false);
            Check.Equal(1, found.Count, origin.Name + " requests for " + targetPrefix);
            return found[0];
        }

        private static async Task NoneAsync(CompatRecordingOrigin origin, string targetPrefix, CancellationToken token)
        {
            await Task.Delay(100, token).ConfigureAwait(false);
            Check.Equal(0, origin.Recorded(targetPrefix).Count, origin.Name + " requests for " + targetPrefix);
        }

        private static Dictionary<string, string> With(CompatHarness h, params string[] pairs)
        {
            Dictionary<string, string> values = new Dictionary<string, string>(h.Values);
            for (int i = 0; i + 1 < pairs.Length; i += 2) values[pairs[i]] = pairs[i + 1];
            return values;
        }

        private static string Nonce()
        {
            return Guid.NewGuid().ToString("N").Substring(0, 12);
        }

        private static string Token(string subject)
        {
            JsonWebTokenHandler handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };
            SecurityTokenDescriptor descriptor = new SecurityTokenDescriptor
            {
                Claims = new Dictionary<string, object> { { "sub", subject } },
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(CompatHarness.JwtSecret)), SecurityAlgorithms.HmacSha256),
                Expires = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            };
            return handler.CreateToken(descriptor);
        }

        private static byte[] TcpPayload()
        {
            byte[] payload = new byte[4096];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)((i * 7 + 3) % 256);
            return payload;
        }

        private static byte[] Echo(byte[] payload)
        {
            byte[] prefix = Encoding.ASCII.GetBytes("echo:");
            byte[] all = new byte[prefix.Length + payload.Length];
            Buffer.BlockCopy(prefix, 0, all, 0, prefix.Length);
            Buffer.BlockCopy(payload, 0, all, prefix.Length, payload.Length);
            return all;
        }

        private static async Task<byte[]> TcpExchangeAsync(int port, byte[] payload, IPEndPoint[]? local, CancellationToken token)
        {
            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeoutMs);
            using Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), cts.Token).ConfigureAwait(false);
            if (local != null) local[0] = (IPEndPoint)socket.LocalEndPoint!;
            int sent = 0;
            while (sent < payload.Length) sent += await socket.SendAsync(new ArraySegment<byte>(payload, sent, payload.Length - sent), SocketFlags.None, cts.Token).ConfigureAwait(false);
            socket.Shutdown(SocketShutdown.Send);
            List<byte> received = new List<byte>();
            byte[] buffer = new byte[65536];
            while (true)
            {
                int read = await socket.ReceiveAsync(buffer, SocketFlags.None, cts.Token).ConfigureAwait(false);
                if (read == 0) break;
                for (int i = 0; i < read; i++) received.Add(buffer[i]);
            }
            return received.ToArray();
        }

        private static async Task<byte[]> TcpRecordAsync(ConcurrentQueue<byte[]> records, int before, CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(TimeoutMs);
            while (records.Count <= before && DateTime.UtcNow < deadline) await Task.Delay(25, token).ConfigureAwait(false);
            Check.True(records.Count > before, "the origin recorded the connection");
            return records.ToArray()[before];
        }

        #endregion
    }
}
