#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using SampleGateway;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.1.0 E11: the sample gateway (<c>src/SampleGateway</c>) whose code <c>docs/EMBEDDING.md</c> quotes. The unit
    /// suite covers its pure parts (token table, name mapping, options); the integration suite runs the whole sample
    /// in process against its built-in origins, with real clients (HttpClient, ClientWebSocket, a TCP socket), and
    /// checks every feature the guide and the sample README describe. <c>scripts/check-embedding-guide.py</c> checks
    /// that the guide's code blocks are the sample's code.
    /// </summary>
    public static class V71EmbeddingGuideSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites (network-free).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitId = "V71Unit_EmbeddingGuide";
        private const string IntId = "V71Int_EmbeddingGuide";
        private const string AcmeToken = "acme-token";

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(UnitId, "7.1 embedding guide sample (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(UnitId, "TokenTable", "The token table resolves tenants, suspension, and project names both ways", () =>
                {
                    Tenant? acme = TenantDirectory.FindByToken(AcmeToken);
                    Check.True(acme != null && acme.Id == "acme" && !acme.Suspended, "acme");
                    Check.True(TenantDirectory.FindByToken("globex-token")!.Suspended, "globex is suspended");
                    Check.True(TenantDirectory.FindByToken("nope") == null, "unknown token");
                    Check.True(TenantDirectory.FindByToken(null) == null, "no token");
                    Check.Equal("p-7f3a91", acme!.ToInternal("images"), "public to internal");
                    Check.Equal("images", acme.ToPublic("p-7f3a91"), "internal to public");
                    Check.True(acme.ToInternal("p-1b9e55") == null, "another tenant's internal name is not a public name");
                    Check.True(acme.ToPublic("p-1b9e55") == null, "another tenant's internal name never maps");
                }),

                PolicyTestKit.Case(UnitId, "BearerToken", "BearerToken reads Authorization: Bearer and nothing else", () =>
                {
                    Check.Equal("abc", TenantDirectory.BearerToken(PolicyTestKit.Nvc("Authorization", "Bearer abc")), "bearer");
                    Check.Equal("abc", TenantDirectory.BearerToken(PolicyTestKit.Nvc("Authorization", "bearer  abc ")), "case and spaces");
                    Check.True(TenantDirectory.BearerToken(PolicyTestKit.Nvc("Authorization", "Basic abc")) == null, "basic");
                    Check.True(TenantDirectory.BearerToken(PolicyTestKit.Nvc("Authorization", "Bearer ")) == null, "empty");
                    Check.True(TenantDirectory.BearerToken(null) == null, "no headers");
                }),

                PolicyTestKit.Case(UnitId, "RenameValues", "RenameValues maps string values at any depth and leaves names and other values", () =>
                {
                    JsonNode node = JsonNode.Parse("{\"project\":\"p-7f3a91\",\"items\":[{\"project\":\"p-7f3a91\",\"n\":1},\"p-7f3a91\"],\"p-7f3a91\":true}")!;
                    int count = JsonNames.RenameValues(node, v => v == "p-7f3a91" ? "images" : null);
                    Check.Equal(3, count, "values renamed");
                    Check.Equal("{\"project\":\"images\",\"items\":[{\"project\":\"images\",\"n\":1},\"images\"],\"p-7f3a91\":true}", node.ToJsonString(), "result");
                    Check.True(JsonNames.TryParse("not json") == null && JsonNames.TryParse(null) == null, "TryParse returns null for non-JSON");
                }),

                PolicyTestKit.Case(UnitId, "RenameProperty", "RenameProperty renames and maps one field, and changes nothing when the value has no mapping", () =>
                {
                    JsonObject obj = (JsonObject)JsonNode.Parse("{\"project\":\"images\",\"text\":\"hi\"}")!;
                    Check.True(JsonNames.RenameProperty(obj, "project", "projectId", v => v == "images" ? "p-7f3a91" : null), "renamed");
                    Check.Equal("{\"text\":\"hi\",\"projectId\":\"p-7f3a91\"}", obj.ToJsonString(), "renamed object");

                    JsonObject same = (JsonObject)JsonNode.Parse("{\"project\":\"images\",\"q\":1}")!;
                    Check.True(JsonNames.RenameProperty(same, "project", "project", v => "p-7f3a91"), "mapped in place");
                    Check.Equal("{\"project\":\"p-7f3a91\",\"q\":1}", same.ToJsonString(), "order kept when the name is unchanged");

                    JsonObject unknown = (JsonObject)JsonNode.Parse("{\"project\":\"other\"}")!;
                    Check.False(JsonNames.RenameProperty(unknown, "project", "projectId", v => null), "no mapping");
                    Check.Equal("{\"project\":\"other\"}", unknown.ToJsonString(), "unchanged");
                    Check.False(JsonNames.RenameProperty((JsonObject)JsonNode.Parse("{\"project\":1}")!, "project", "x", v => "y"), "not a string");
                }),

                PolicyTestKit.Case(UnitId, "Options", "SampleGatewayOptions uses four consecutive ports and rejects bad ones", () =>
                {
                    SampleGatewayOptions defaults = new SampleGatewayOptions();
                    Check.Equal(8100, defaults.GatewayHttpPort, "default HTTP");
                    Check.Equal(8103, defaults.OriginTcpPort, "default TCP origin");
                    SampleGatewayOptions custom = SampleGatewayOptions.FromBasePort(20000);
                    Check.Equal(20001, custom.GatewayTcpPort, "gateway TCP");
                    Check.Equal(20002, custom.OriginHttpPort, "origin HTTP");
                    Check.Throws<ArgumentOutOfRangeException>(() => SampleGatewayOptions.FromBasePort(65533), "base port too high");
                    Check.Throws<ArgumentOutOfRangeException>(() => new SampleGatewayOptions { GatewayHttpPort = 0 }, "port 0");
                })
            });
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            return new TestSuiteDescriptor(IntId, "7.1 embedding guide sample (integration)", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(IntId, "DecisionAnswers", "The decision hook answers 401 (no or unknown token, with WWW-Authenticate), 403 (suspended), and 404 (unknown project); unmatched paths outside /admin/ get Switchboard's 400",
                    executeAsync: DecisionAnswersAsync),
                new TestCaseDescriptor(IntId, "PathRewriteAndJsonTransform", "The origin receives the internal path without the token and the client sees only public names",
                    executeAsync: PathRewriteAndJsonTransformAsync),
                new TestCaseDescriptor(IntId, "BodyRewrite", "A JSON search body is rewritten for the origin and the answer mapped back; a body over the limit gets 413 from the hook",
                    executeAsync: BodyRewriteAsync),
                new TestCaseDescriptor(IntId, "EventStream", "Server-sent events reach the client with public names and without the ping events",
                    executeAsync: EventStreamAsync),
                new TestCaseDescriptor(IntId, "ContentTypeFeed", "7.2.0 SB-2: the feed route asks for ByContentType; NDJSON goes through the chunk transform line by line and JSON through the response transform, both with public names",
                    executeAsync: ContentTypeFeedAsync),
                new TestCaseDescriptor(IntId, "WebSocketInterceptor", "The interceptor renames project and projectId both ways, answers an unknown project itself, and the admin route closes the tenant's socket with 4001",
                    executeAsync: WebSocketInterceptorAsync),
                new TestCaseDescriptor(IntId, "TcpPasswordGate", "The TCP handler refuses a wrong password line and relays to the echo origin after AUTH",
                    executeAsync: TcpPasswordGateAsync),
                new TestCaseDescriptor(IntId, "CompletionCounters", "The completion callbacks count requests, refusals, bytes, and TCP sessions per tenant, and anonymous refusals separately",
                    executeAsync: CompletionCountersAsync),
                new TestCaseDescriptor(IntId, "AdminDrain", "The admin routes need the admin token, list origins, and drain and undrain through daemon.Origins",
                    executeAsync: AdminDrainAsync),
                new TestCaseDescriptor(IntId, "BlobDigestFilter", "7.3.0 SB-12: a blob upload whose body matches X-Content-SHA256 reaches the origin whole, small or streamed; a mismatch is refused with 400 and the origin records nothing; a missing digest is refused by the hook",
                    executeAsync: BlobDigestFilterAsync)
            });
        }

        private static async Task WithGatewayAsync(Func<SampleGatewayHost, DemoHttpOrigin, HttpClient, CancellationToken, Task> body, CancellationToken ct)
        {
            SampleGatewayOptions options = new SampleGatewayOptions
            {
                GatewayHttpPort = TestPorts.Next(),
                GatewayTcpPort = TestPorts.Next(),
                OriginHttpPort = TestPorts.Next(),
                OriginTcpPort = TestPorts.Next(),
                ConsoleLogging = false
            };

            using (DemoHttpOrigin httpOrigin = new DemoHttpOrigin(options.OriginHttpPort))
            using (DemoTcpEchoOrigin tcpOrigin = new DemoTcpEchoOrigin(options.OriginTcpPort))
            using (SampleGatewayHost gateway = new SampleGatewayHost(options))
            using (HttpClient http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) })
            {
                httpOrigin.Start();
                tcpOrigin.Start();
                await gateway.StartAsync(ct).ConfigureAwait(false);
                http.BaseAddress = new Uri("http://127.0.0.1:" + options.GatewayHttpPort);
                Check.True(await gateway.WaitForHealthyOriginsAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false), "both origins become healthy");

                await body(gateway, httpOrigin, http, ct).ConfigureAwait(false);
                await gateway.StopAsync(ct).ConfigureAwait(false);
            }
        }

        private static HttpRequestMessage Request(HttpMethod method, string path, string? token, string? json = null)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return request;
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string path, string? token, CancellationToken ct, string? json = null)
        {
            using (HttpRequestMessage request = Request(method, path, token, json))
            {
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task<string> BodyAsync(HttpResponseMessage response, CancellationToken ct)
        {
            using (response)
            {
                return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
        }

        private static Task DecisionAnswersAsync(CancellationToken ct)
        {
            return WithGatewayAsync(async (gateway, origin, http, token) =>
            {
                using (HttpResponseMessage none = await SendAsync(http, HttpMethod.Get, "/v1/projects/images", null, token).ConfigureAwait(false))
                {
                    Check.Equal(HttpStatusCode.Unauthorized, none.StatusCode, "no token");
                    Check.True(none.Headers.WwwAuthenticate.ToString() == "Bearer", "WWW-Authenticate: Bearer");
                    Check.Contains(await none.Content.ReadAsStringAsync(token).ConfigureAwait(false), "missing or unknown token", "401 body");
                }

                Check.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, HttpMethod.Get, "/v1/projects/images", "wrong", token).ConfigureAwait(false)).StatusCode, "unknown token");

                HttpResponseMessage suspended = await SendAsync(http, HttpMethod.Get, "/v1/projects/images", "globex-token", token).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.Forbidden, suspended.StatusCode, "suspended tenant");
                Check.Contains(await BodyAsync(suspended, token).ConfigureAwait(false), "tenant suspended", "403 body");

                HttpResponseMessage missing = await SendAsync(http, HttpMethod.Get, "/v1/projects/p-1b9e55", AcmeToken, token).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.NotFound, missing.StatusCode, "another tenant's internal name is not a project of acme");
                Check.Contains(await BodyAsync(missing, token).ConfigureAwait(false), "no such project", "404 body");

                Check.Equal(HttpStatusCode.BadRequest, (await SendAsync(http, HttpMethod.Get, "/not-a-route", AcmeToken, token).ConfigureAwait(false)).StatusCode, "unmatched path outside /admin/");
                Check.Equal(0, origin.Received.Count, "nothing reached the origin");
            }, ct);
        }

        private static Task PathRewriteAndJsonTransformAsync(CancellationToken ct)
        {
            return WithGatewayAsync(async (gateway, origin, http, token) =>
            {
                HttpResponseMessage response = await SendAsync(http, HttpMethod.Get, "/v1/projects/images", AcmeToken, token).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, response.StatusCode, "status");
                long? length = response.Content.Headers.ContentLength;
                string body = await BodyAsync(response, token).ConfigureAwait(false);

                Check.Equal("GET /projects/p-7f3a91 for acme", origin.Received.Single(), "the origin got the internal path and X-Tenant-Id");
                Check.Equal("{\"project\":\"images\",\"items\":[{\"name\":\"cat.png\",\"project\":\"images\"},{\"name\":\"dog.png\",\"project\":\"images\"}]}", body, "client body");
                Check.Equal((long)Encoding.UTF8.GetByteCount(body), length ?? -1, "Content-Length matches the transformed body");

                HttpResponseMessage initech = await SendAsync(http, HttpMethod.Get, "/v1/projects/images", "initech-token", token).ConfigureAwait(false);
                string initechBody = await BodyAsync(initech, token).ConfigureAwait(false);
                Check.Contains(origin.Received.Last(), "/projects/p-1b9e55", "the same public name maps to initech's project");
                Check.False(initechBody.Contains("p-1b9e55", StringComparison.Ordinal), "no internal name reaches initech");
            }, ct);
        }

        private static Task BodyRewriteAsync(CancellationToken ct)
        {
            return WithGatewayAsync(async (gateway, origin, http, token) =>
            {
                HttpResponseMessage response = await SendAsync(http, HttpMethod.Post, "/v1/search", AcmeToken, token, "{\"project\":\"images\",\"query\":\"cats\"}").ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, response.StatusCode, "status");
                string body = await BodyAsync(response, token).ConfigureAwait(false);
                Check.Equal("POST /search for acme, body {\"project\":\"p-7f3a91\",\"query\":\"cats\"}", origin.Received.Single(), "the origin got the rewritten body");
                Check.Equal("{\"project\":\"images\",\"query\":\"cats\",\"results\":[\"cat.png\",\"cat-2.png\"]}", body, "the answer is mapped back");

                HttpResponseMessage unknown = await SendAsync(http, HttpMethod.Post, "/v1/search", AcmeToken, token, "{\"project\":\"music\"}").ConfigureAwait(false);
                Check.Equal(HttpStatusCode.NotFound, unknown.StatusCode, "unknown project in the body");
                unknown.Dispose();

                HttpResponseMessage notJson = await SendAsync(http, HttpMethod.Post, "/v1/search", AcmeToken, token, "[1,2]").ConfigureAwait(false);
                Check.Equal(HttpStatusCode.BadRequest, notJson.StatusCode, "not a JSON object");
                notJson.Dispose();

                string big = "{\"project\":\"images\",\"query\":\"" + new string('x', 70 * 1024) + "\"}";
                HttpResponseMessage tooLarge = await SendAsync(http, HttpMethod.Post, "/v1/search", AcmeToken, token, big).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode, "over DecisionBodyLimitBytes");
                tooLarge.Dispose();
                Check.Equal(1, origin.Received.Count, "only the first search reached the origin");
            }, ct);
        }

        private static Task EventStreamAsync(CancellationToken ct)
        {
            return WithGatewayAsync(async (gateway, origin, http, token) =>
            {
                HttpResponseMessage response = await SendAsync(http, HttpMethod.Get, "/v1/projects/images/events", AcmeToken, token).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, response.StatusCode, "status");
                string body = (await BodyAsync(response, token).ConfigureAwait(false)).Replace("\r\n", "\n");

                Check.False(body.Contains("ping", StringComparison.Ordinal) || body.Contains("keep-alive", StringComparison.Ordinal), "ping events dropped");
                Check.False(body.Contains("p-7f3a91", StringComparison.Ordinal), "no internal name");
                for (int i = 1; i <= 3; i++) Check.Contains(body, "data: {\"project\":\"images\",\"seq\":" + i + "}", "update " + i);
                Check.Contains(body, "event: done", "the last event");
                Check.Contains(origin.Received.Single(), "/projects/p-7f3a91/events", "origin path");
            }, ct);
        }

        private static Task ContentTypeFeedAsync(CancellationToken ct)
        {
            return WithGatewayAsync(async (gateway, origin, http, token) =>
            {
                HttpResponseMessage ndjson = await SendAsync(http, HttpMethod.Get, "/v1/projects/images/feed", AcmeToken, token).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, ndjson.StatusCode, "NDJSON status");
                Check.Equal("application/x-ndjson", ndjson.Content.Headers.ContentType?.MediaType, "NDJSON content type");
                string lines = await BodyAsync(ndjson, token).ConfigureAwait(false);
                string expected = "";
                for (int i = 1; i <= 3; i++) expected += "{\"project\":\"images\",\"seq\":" + i + "}\n";
                Check.Equal(expected, lines, "every NDJSON record with the public name, records split across origin chunks");

                HttpResponseMessage json = await SendAsync(http, HttpMethod.Get, "/v1/projects/images/feed?format=json", AcmeToken, token).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, json.StatusCode, "JSON status");
                Check.True(json.Content.Headers.ContentLength.HasValue, "buffered JSON has a Content-Length");
                string document = await BodyAsync(json, token).ConfigureAwait(false);
                Check.False(document.Contains("p-7f3a91", StringComparison.Ordinal), "no internal name in the JSON body");
                Check.Contains(document, "\"project\":\"images\"", "public name in the JSON body");

                Check.Equal(2, origin.Received.Count, "both requests reached the origin");
                Check.Contains(origin.Received[0], "/projects/p-7f3a91/feed", "origin path");
            }, ct);
        }

        private static Task WebSocketInterceptorAsync(CancellationToken ct)
        {
            return WithGatewayAsync(async (gateway, origin, http, token) =>
            {
                Uri uri = new Uri("ws://127.0.0.1:" + gateway.Options.GatewayHttpPort + "/v1/projects/images/socket");

                using (ClientWebSocket refused = new ClientWebSocket())
                {
                    await Check.ThrowsAsync<WebSocketException>(() => refused.ConnectAsync(uri, token), "no token: the upgrade is refused").ConfigureAwait(false);
                }

                using (ClientWebSocket socket = new ClientWebSocket())
                {
                    socket.Options.SetRequestHeader("Authorization", "Bearer " + AcmeToken);
                    await socket.ConnectAsync(uri, token).ConfigureAwait(false);

                    Check.Equal("{\"event\":\"welcome\",\"project\":\"images\"}", await ReceiveTextAsync(socket, token).ConfigureAwait(false), "origin-initiated message renamed");

                    await SendTextAsync(socket, "{\"project\":\"images\",\"text\":\"hi\"}", token).ConfigureAwait(false);
                    Check.Equal("{\"text\":\"hi\",\"echoedBy\":\"origin\",\"project\":\"images\"}", await ReceiveTextAsync(socket, token).ConfigureAwait(false), "echo renamed back");
                    Check.Contains(origin.Received.Last(), "{\"text\":\"hi\",\"projectId\":\"p-7f3a91\"}", "the origin saw projectId with the internal name");

                    await SendTextAsync(socket, "{\"project\":\"music\"}", token).ConfigureAwait(false);
                    Check.Equal("{\"error\":\"unknown project\"}", await ReceiveTextAsync(socket, token).ConfigureAwait(false), "answered by the interceptor");

                    // Keep reading, as a real client does, so the close handshake can complete.
                    Task<WebSocketReceiveResult> closing = socket.ReceiveAsync(new ArraySegment<byte>(new byte[1024]), token);
                    HttpResponseMessage disconnect = await SendAsync(http, HttpMethod.Post, "/admin/tenants/acme/disconnect", AdminRoutes.AdminToken, token).ConfigureAwait(false);
                    Check.Contains(await BodyAsync(disconnect, token).ConfigureAwait(false), "\"closed\": 1", "one socket closed");

                    WebSocketReceiveResult end = await closing.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
                    Check.Equal(WebSocketMessageType.Close, end.MessageType, "close frame");
                    Check.Equal(4001, (int)(end.CloseStatus ?? 0), "close code from the admin route");
                }

                Check.False(origin.Received.Any(l => l.Contains("access_token", StringComparison.Ordinal) || l.Contains("\"project\":\"music\"", StringComparison.Ordinal)), "the origin never saw the refused message");
            }, ct);
        }

        private static Task TcpPasswordGateAsync(CancellationToken ct)
        {
            return WithGatewayAsync(async (gateway, origin, http, token) =>
            {
                string refused = await TcpExchangeAsync(gateway.Options.GatewayTcpPort, "AUTH nope\r\n", token).ConfigureAwait(false);
                Check.Equal("AUTH required\r\n-ERR invalid token\r\n", refused, "wrong password line");

                string suspended = await TcpExchangeAsync(gateway.Options.GatewayTcpPort, "AUTH globex-token\r\n", token).ConfigureAwait(false);
                Check.Contains(suspended, "-ERR", "suspended tenant");

                string relayed = await TcpExchangeAsync(gateway.Options.GatewayTcpPort, "AUTH acme-token\r\nhello over tcp\r\n", token).ConfigureAwait(false);
                Check.Equal("AUTH required\r\n+OK\r\nhello over tcp\r\n", relayed, "password line consumed, the rest echoed by the origin");
            }, ct);
        }

        private static Task CompletionCountersAsync(CancellationToken ct)
        {
            return WithGatewayAsync(async (gateway, origin, http, token) =>
            {
                (await SendAsync(http, HttpMethod.Get, "/v1/projects/images", AcmeToken, token).ConfigureAwait(false)).Dispose();
                (await SendAsync(http, HttpMethod.Post, "/v1/search", AcmeToken, token, "{\"project\":\"videos\",\"query\":\"x\"}").ConfigureAwait(false)).Dispose();
                (await SendAsync(http, HttpMethod.Get, "/v1/projects/nope", AcmeToken, token).ConfigureAwait(false)).Dispose();
                (await SendAsync(http, HttpMethod.Get, "/v1/projects/images", "globex-token", token).ConfigureAwait(false)).Dispose();
                (await SendAsync(http, HttpMethod.Get, "/v1/projects/images", null, token).ConfigureAwait(false)).Dispose();
                await TcpExchangeAsync(gateway.Options.GatewayTcpPort, "AUTH acme-token\r\nping\r\n", token).ConfigureAwait(false);
                await TcpExchangeAsync(gateway.Options.GatewayTcpPort, "AUTH nope\r\n", token).ConfigureAwait(false);

                await WaitForAsync(() =>
                    gateway.Usage.Get("acme")?.Requests == 3 && gateway.Usage.Get("acme")?.TcpSessions == 1
                    && gateway.Usage.Get("globex")?.Requests == 1 && gateway.Usage.Get(UsageMeter.Anonymous)?.Requests == 1
                    && gateway.Usage.Get(UsageMeter.Anonymous)?.TcpSessions == 1, token,
                    () => String.Join("; ", gateway.Usage.Snapshot().Select(p => p.Key + " " + p.Value.Requests + "/" + p.Value.Refused + "/" + p.Value.TcpSessions))).ConfigureAwait(false);

                TenantUsage acme = gateway.Usage.Get("acme")!;
                Check.Equal(1L, acme.Refused, "acme's 404");
                Check.True(acme.BytesIn > 0 && acme.BytesOut > 0, "acme bytes");
                Check.True(acme.TcpBytes > 0, "acme TCP bytes");
                Check.Equal(1L, gateway.Usage.Get("globex")!.Refused, "the 403 counts against globex (State on Respond)");
                Check.Equal(1L, gateway.Usage.Get(UsageMeter.Anonymous)!.Refused, "the 401 counts as anonymous");

                HttpResponseMessage usage = await SendAsync(http, HttpMethod.Get, "/admin/usage", AdminRoutes.AdminToken, token).ConfigureAwait(false);
                Check.Contains(await BodyAsync(usage, token).ConfigureAwait(false), "\"acme\"", "GET /admin/usage reports the counters");
            }, ct);
        }

        private static Task BlobDigestFilterAsync(CancellationToken ct)
        {
            return WithGatewayAsync(async (gateway, origin, http, token) =>
            {
                foreach (int size in new[] { 1000, 3 * 1024 * 1024 })
                {
                    byte[] blob = new byte[size];
                    new Random(size).NextBytes(blob);
                    string digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(blob)).ToLowerInvariant();

                    using (HttpRequestMessage good = Request(HttpMethod.Put, "/v1/projects/images/blobs/cat-" + size + ".png", AcmeToken))
                    {
                        good.Content = new ByteArrayContent(blob);
                        good.Headers.TryAddWithoutValidation(BlobDigestFilter.DigestHeader, digest);
                        using HttpResponseMessage response = await http.SendAsync(good, token).ConfigureAwait(false);
                        Check.Equal(HttpStatusCode.OK, response.StatusCode, "matching digest, " + size + " bytes");
                        Check.Contains(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false), "\"bytes\":" + size, "the origin got every byte");
                    }
                    Check.True(origin.Received.Any(l => l == "PUT /projects/p-7f3a91/blobs/cat-" + size + ".png for acme, " + size + " bytes"), "recorded with the internal name");

                    blob[size / 2] ^= 0xFF;
                    using (HttpRequestMessage bad = Request(HttpMethod.Put, "/v1/projects/images/blobs/bad-" + size + ".png", AcmeToken))
                    {
                        bad.Content = new ByteArrayContent(blob);
                        bad.Headers.TryAddWithoutValidation(BlobDigestFilter.DigestHeader, digest);
                        using HttpResponseMessage response = await http.SendAsync(bad, token).ConfigureAwait(false);
                        Check.Equal(HttpStatusCode.BadRequest, response.StatusCode, "mismatch, " + size + " bytes");
                        Check.Contains(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false), "does not match X-Content-SHA256", "the filter's body");
                    }
                    await Task.Delay(200, token).ConfigureAwait(false);
                    Check.False(origin.Received.Any(l => l.Contains("/blobs/bad-" + size)), "the origin recorded no mismatched upload");
                }

                using (HttpRequestMessage none = Request(HttpMethod.Put, "/v1/projects/images/blobs/x.png", AcmeToken))
                {
                    none.Content = new ByteArrayContent(new byte[10]);
                    using HttpResponseMessage response = await http.SendAsync(none, token).ConfigureAwait(false);
                    Check.Equal(HttpStatusCode.BadRequest, response.StatusCode, "no digest");
                }
            }, ct);
        }

        private static Task AdminDrainAsync(CancellationToken ct)
        {
            return WithGatewayAsync(async (gateway, origin, http, token) =>
            {
                Check.Equal(HttpStatusCode.Unauthorized, (await SendAsync(http, HttpMethod.Get, "/admin/origins", AcmeToken, token).ConfigureAwait(false)).StatusCode, "a tenant token is not the admin token");

                string list = await BodyAsync(await SendAsync(http, HttpMethod.Get, "/admin/origins", AdminRoutes.AdminToken, token).ConfigureAwait(false), token).ConfigureAwait(false);
                Check.Contains(list, SampleGatewayHost.ApiOriginId, "origin list");
                Check.Contains(list, SampleGatewayHost.TcpOriginId, "TCP origin listed");

                string drained = await BodyAsync(await SendAsync(http, HttpMethod.Post, "/admin/origins/" + SampleGatewayHost.ApiOriginId + "/drain", AdminRoutes.AdminToken, token).ConfigureAwait(false), token).ConfigureAwait(false);
                Check.Contains(drained, "\"Draining\": true", "drained");
                Check.Contains(drained, "\"Idle\": true", "idle after the wait");
                Check.True(gateway.Daemon!.Origins.List().Single(o => o.Identifier == SampleGatewayHost.ApiOriginId).Drain.Draining, "daemon.Origins agrees");

                HttpResponseMessage whileDrained = await SendAsync(http, HttpMethod.Get, "/v1/projects/images", AcmeToken, token).ConfigureAwait(false);
                Check.True((int)whileDrained.StatusCode >= 500, "the only origin is drained: no new request reaches it");
                whileDrained.Dispose();

                string undrained = await BodyAsync(await SendAsync(http, HttpMethod.Post, "/admin/origins/" + SampleGatewayHost.ApiOriginId + "/undrain", AdminRoutes.AdminToken, token).ConfigureAwait(false), token).ConfigureAwait(false);
                Check.Contains(undrained, "\"Draining\": false", "undrained");
                Check.Equal(HttpStatusCode.OK, (await SendAsync(http, HttpMethod.Get, "/v1/projects/images", AcmeToken, token).ConfigureAwait(false)).StatusCode, "traffic again");

                Check.Equal(HttpStatusCode.NotFound, (await SendAsync(http, HttpMethod.Post, "/admin/origins/nope/drain", AdminRoutes.AdminToken, token).ConfigureAwait(false)).StatusCode, "unknown origin");
            }, ct);
        }

        private static async Task<string> TcpExchangeAsync(int port, string send, CancellationToken ct)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (TcpClient client = new TcpClient())
            {
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                await client.ConnectAsync(IPAddress.Loopback, port, limit.Token).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();

                string expected = send.Contains("acme-token", StringComparison.Ordinal) ? send.Substring(send.IndexOf('\n') + 1) : "";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(send), limit.Token).ConfigureAwait(false);

                // Read until the server closes (refused) or the echo of everything after the password line arrived.
                StringBuilder received = new StringBuilder();
                byte[] buffer = new byte[4096];
                while (true)
                {
                    string text = received.ToString();
                    if (expected.Length > 0 && text.Contains("+OK\r\n", StringComparison.Ordinal) && text.EndsWith(expected, StringComparison.Ordinal)) break;

                    int read = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    received.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }

                return received.ToString();
            }
        }

        private static async Task SendTextAsync(ClientWebSocket socket, string text, CancellationToken ct)
        {
            await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }

        private static async Task<string> ReceiveTextAsync(ClientWebSocket socket, CancellationToken ct)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                byte[] buffer = new byte[16384];
                StringBuilder text = new StringBuilder();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), limit.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("closed: " + result.CloseStatus + " " + result.CloseStatusDescription);
                    text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                }
                while (!result.EndOfMessage);
                return text.ToString();
            }
        }

        private static async Task WaitForAsync(Func<bool> condition, CancellationToken ct, Func<string>? describe = null)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met within 15 seconds" + (describe == null ? "" : ": " + describe()));
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
