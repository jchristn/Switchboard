#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.1.0 follow-ups to 7.0.1 behavior found by the Compat suite. Fixed: a proxied <c>HEAD</c> answers the origin's
    /// <c>Content-Length</c> (RFC 9110 section 9.3.2) instead of 0. Confirmed, no change needed: gateway responses over
    /// HTTP/2 carry no CORS headers unless a <see cref="CorsPolicy"/> is enabled, as over HTTP/1.1; the headers the Compat
    /// gRPC golden shows are the test gRPC origin's own, relayed.
    /// </summary>
    public static class V71FixesSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V71Unit_Fixes";
        private const string IntSuiteId = "V71Int_Fixes";
        private const string RecordingOriginId = "fx-rec";
        private const string App = "https://app.example";

        #endregion

        #region Unit-Suites

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            return new TestSuiteDescriptor(s, "7.1 fixes: unit", new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "HeadIsNeverCompressed", "A HEAD response is never compressed, so it keeps the origin's identity Content-Length", () =>
                {
                    CompressionPolicy policy = new CompressionPolicy { Enabled = true };
                    CompressionDecision head = ResponseCompressor.Decide(policy, "HEAD", 200, "text/plain", new System.Collections.Specialized.NameValueCollection(), "gzip", false, false, 4096);
                    Check.True(head.Encoding == null, "no encoding for HEAD");
                    Check.False(head.AddVary, "no Vary for HEAD");
                    CompressionDecision get = ResponseCompressor.Decide(policy, "GET", 200, "text/plain", new System.Collections.Specialized.NameValueCollection(), "gzip", false, false, 4096);
                    Check.True(get.Encoding != null, "the same GET is compressed");
                }),

                PolicyTestKit.Case(s, "HeadLengthStreamShape", "The no-body stream a HEAD is sent with reports the length, position 0, and seekable (what the HTTP/2 and HTTP/3 responses need to keep the length)", () =>
                {
                    using KnownLengthRelayStream noBody = new KnownLengthRelayStream(System.IO.Stream.Null, 4096, null, 0, CancellationToken.None);
                    Check.True(noBody.CanRead, "readable");
                    Check.True(noBody.CanSeek, "seekable");
                    Check.Equal(4096L, noBody.Length, "length");
                    Check.Equal(0L, noBody.Position, "position");
                })
            });
        }

        #endregion

        #region Integration-Suites

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            int bigLength = Encoding.UTF8.GetByteCount(CompatRecordingOrigin.BigBody());
            return new TestSuiteDescriptor(s, "7.1 fixes: integration", new List<TestCaseDescriptor>
            {
                // ------------------------------------------------------------ CORS over HTTP/2

                Case(s, "Http2NoCorsWithoutPolicy", "Without a CORS policy, a buffered and a streamed gateway response over HTTP/2 carry no Access-Control-* headers, like HTTP/1.1", null, async (h, rec, ct) =>
                {
                    foreach (string path in new[] { "/fx/big", "/fx/stream/chunked" })
                    {
                        foreach (Version version in new[] { HttpVersion.Version11, HttpVersion.Version20 })
                        {
                            using HttpClient http = Client(version);
                            using HttpRequestMessage req = Request(HttpMethod.Get, h.Url(path), http);
                            req.Headers.TryAddWithoutValidation("Origin", App);
                            using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                            await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                            Check.Equal(200, (int)resp.StatusCode, "status of " + path + " over " + version);
                            Check.Equal(version, resp.Version, "protocol");
                            Check.Equal("", String.Join(", ", CorsHeaders(resp)), "no Access-Control-* headers on " + path + " over HTTP/" + version);
                        }
                    }
                }),

                GrpcCase(s, "GrpcNoCorsFromGateway", "gRPC over h2c from an origin that sends no CORS headers: the client gets none (the gateway adds none)", false, async (h, origin, ct) =>
                {
                    using HttpResponseMessage resp = await GrpcUnaryAsync(h.Url("/test.Echo/Unary"), ct).ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal("", String.Join(", ", CorsHeaders(resp)), "no Access-Control-* headers");
                }),

                GrpcCase(s, "GrpcOriginCorsRelayed", "gRPC over h2c from an origin that sends the web server's stock CORS headers: the client gets exactly the origin's (relayed like any origin header when no policy is enabled)", true, async (h, origin, ct) =>
                {
                    using HttpResponseMessage direct = await GrpcUnaryAsync("http://127.0.0.1:" + origin.Port + "/test.Echo/Unary", ct).ConfigureAwait(false);
                    string atOrigin = String.Join(", ", CorsHeaders(direct));
                    Check.True(atOrigin.Contains("access-control-allow-origin: *", StringComparison.Ordinal), "the origin itself sends the stock headers: " + atOrigin);
                    using HttpResponseMessage resp = await GrpcUnaryAsync(h.Url("/test.Echo/Unary"), ct).ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal(atOrigin, String.Join(", ", CorsHeaders(resp)), "the origin's CORS headers, unchanged");
                }),

                Case(s, "Http2NoCorsOnGatewayError", "Without a CORS policy, a gateway error (400, no endpoint) over HTTP/2 carries no Access-Control-* headers", null, async (h, rec, ct) =>
                {
                    using HttpClient http = Client(HttpVersion.Version20);
                    using HttpResponseMessage resp = await http.GetAsync(h.Url("/no-such-endpoint"), ct).ConfigureAwait(false);
                    Check.Equal(400, (int)resp.StatusCode, "status");
                    Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                    Check.Equal("", String.Join(", ", CorsHeaders(resp)), "no Access-Control-* headers");
                }),

                Case(s, "Http2NoCorsOnLiveness", "Without a CORS policy, the liveness route over HTTP/2 carries no Access-Control-* headers", null, async (h, rec, ct) =>
                {
                    using HttpClient http = Client(HttpVersion.Version20);
                    using HttpResponseMessage resp = await http.GetAsync(h.Url(Constants.LivenessPath), ct).ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal("", String.Join(", ", CorsHeaders(resp)), "no Access-Control-* headers");
                }),

                Case(s, "Http2CorsPolicyExactHeaders", "With a CORS policy, HTTP/2 carries exactly the policy's Access-Control-* headers, the same as HTTP/1.1", settings =>
                {
                    settings.Cors = new CorsPolicy
                    {
                        Enabled = true,
                        AllowedOrigins = new List<string> { App },
                        AllowCredentials = true,
                        ExposedHeaders = new List<string> { "X-Origin-Name" }
                    };
                }, async (h, rec, ct) =>
                {
                    string? http11 = null;
                    foreach (Version version in new[] { HttpVersion.Version11, HttpVersion.Version20 })
                    {
                        using HttpClient http = Client(version);
                        using HttpRequestMessage req = Request(HttpMethod.Get, h.Url("/fx/big"), http);
                        req.Headers.TryAddWithoutValidation("Origin", App);
                        using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "status over " + version);
                        string cors = String.Join(", ", CorsHeaders(resp));
                        Check.Equal("access-control-allow-credentials: true, access-control-allow-origin: " + App + ", access-control-expose-headers: X-Origin-Name",
                            cors, "policy headers over HTTP/" + version);
                        if (http11 == null) http11 = cors;
                        else Check.Equal(http11, cors, "HTTP/2 and HTTP/1.1 carry the same CORS headers");
                    }
                }),

                Case(s, "Http2CorsPreflight", "With a CORS policy, a preflight over HTTP/2 is answered 204 with exactly the policy's headers", settings =>
                {
                    settings.Cors = new CorsPolicy
                    {
                        Enabled = true,
                        AllowedOrigins = new List<string> { App },
                        AllowedMethods = new List<string> { "GET" },
                        AllowedHeaders = new List<string> { "X-Custom" },
                        MaxAgeSeconds = 600
                    };
                }, async (h, rec, ct) =>
                {
                    using HttpClient http = Client(HttpVersion.Version20);
                    using HttpRequestMessage req = Request(HttpMethod.Options, h.Url("/fx/big"), http);
                    req.Headers.TryAddWithoutValidation("Origin", App);
                    req.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "GET");
                    req.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "X-Custom");
                    using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                    Check.Equal(204, (int)resp.StatusCode, "status");
                    Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                    Check.Equal("access-control-allow-headers: X-Custom, access-control-allow-methods: GET, access-control-allow-origin: " + App + ", access-control-max-age: 600",
                        String.Join(", ", CorsHeaders(resp)), "policy headers only");
                }),

                Case(s, "ManagementKeepsPermissiveCors", "The management listener keeps its documented Access-Control-Allow-Origin: *", null, async (h, rec, ct) =>
                {
                    using HttpClient http = Client(HttpVersion.Version11);
                    using HttpResponseMessage resp = await http.GetAsync(h.ManagementUrl("/openapi.json"), ct).ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal("*", Header(resp, "Access-Control-Allow-Origin"), "permissive ACAO on the management listener");
                }, enableManagement: true),

                // ------------------------------------------------------------ HEAD Content-Length

                Case(s, "HeadContentLengthHttp11", "A proxied HEAD over HTTP/1.1 answers the origin's Content-Length and no body", null, async (h, rec, ct) =>
                {
                    byte[] request = CompatRawClient.Build("HEAD", "/fx/big", "127.0.0.1:" + h.ProxyPort, new List<string>(), null);
                    CompatHttpMessage resp = await CompatRawClient.SendAsync(h.ProxyPort, "HEAD", request, 30000, ct).ConfigureAwait(false);
                    Check.True(resp.StartLine.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "status line: " + resp.StartLine);
                    Check.Equal(bigLength.ToString(CultureInfo.InvariantCulture), resp.Header("Content-Length"), "Content-Length of the GET body");
                    Check.Equal(0, resp.Body.Length, "no body");
                    Check.Equal(null, resp.Header("Transfer-Encoding"), "not chunked");

                    // The connection stays usable: a GET on the same listener still gets the whole body.
                    using HttpClient http = Client(HttpVersion.Version11);
                    using HttpResponseMessage get = await http.GetAsync(h.Url("/fx/big"), ct).ConfigureAwait(false);
                    byte[] body = await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    Check.Equal(bigLength, body.Length, "GET body length");
                }),

                Case(s, "HeadContentLengthKeepAlive", "After a proxied HEAD with a Content-Length, the same HTTP/1.1 connection serves the next request", null, async (h, rec, ct) =>
                {
                    using HttpClient http = Client(HttpVersion.Version11);
                    for (int i = 0; i < 3; i++)
                    {
                        using HttpRequestMessage head = Request(HttpMethod.Head, h.Url("/fx/big"), http);
                        using HttpResponseMessage hr = await http.SendAsync(head, ct).ConfigureAwait(false);
                        Check.Equal(200, (int)hr.StatusCode, "HEAD status " + i);
                        Check.Equal((long?)bigLength, hr.Content.Headers.ContentLength, "HEAD Content-Length " + i);
                        using HttpResponseMessage get = await http.GetAsync(h.Url("/fx/big"), ct).ConfigureAwait(false);
                        string body = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(CompatRecordingOrigin.BigBody(), body, "GET body after HEAD " + i);
                    }
                }),

                Case(s, "HeadContentLengthHttp2", "A proxied HEAD over HTTP/2 answers the origin's content-length and no body", null, async (h, rec, ct) =>
                {
                    using HttpClient http = Client(HttpVersion.Version20);
                    using HttpRequestMessage req = Request(HttpMethod.Head, h.Url("/fx/big"), http);
                    using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                    Check.Equal((long?)bigLength, resp.Content.Headers.ContentLength, "content-length of the GET body");
                    byte[] body = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    Check.Equal(0, body.Length, "no body");
                }),

                Case(s, "HeadWithCompression", "With Compression enabled and Accept-Encoding: gzip, HEAD is not compressed and answers the origin's identity Content-Length", settings =>
                {
                    Endpoint(settings).Compression = new CompressionPolicy { Enabled = true };
                }, async (h, rec, ct) =>
                {
                    foreach (Version version in new[] { HttpVersion.Version11, HttpVersion.Version20 })
                    {
                        using HttpClient http = Client(version);
                        using HttpRequestMessage req = Request(HttpMethod.Head, h.Url("/fx/big"), http);
                        req.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
                        using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "status over " + version);
                        Check.Equal((long?)bigLength, resp.Content.Headers.ContentLength, "identity Content-Length over " + version);
                        Check.Equal(null, Header(resp, "Content-Encoding"), "no Content-Encoding over " + version);
                    }

                    // The GET with the same Accept-Encoding is compressed (the documented difference).
                    using HttpClient h11 = Client(HttpVersion.Version11);
                    using HttpRequestMessage getReq = Request(HttpMethod.Get, h.Url("/fx/big"), h11);
                    getReq.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
                    using HttpResponseMessage getResp = await h11.SendAsync(getReq, ct).ConfigureAwait(false);
                    Check.Equal("gzip", Header(getResp, "Content-Encoding"), "the GET is compressed");
                }),

                Case(s, "HeadFromCache", "A HEAD answered from a GET's cache entry carries the entry's Content-Length over HTTP/1.1 and HTTP/2", settings =>
                {
                    Endpoint(settings).Cache = new CachePolicy { Enabled = true, DefaultTtlSeconds = 60 };
                }, async (h, rec, ct) =>
                {
                    using HttpClient h11 = Client(HttpVersion.Version11);
                    using HttpResponseMessage get = await h11.GetAsync(h.Url("/fx/cacheable"), ct).ConfigureAwait(false);
                    byte[] getBody = await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    Check.Equal("MISS", Header(get, Constants.CacheStatusHeader), "GET is a miss");

                    foreach (Version version in new[] { HttpVersion.Version11, HttpVersion.Version20 })
                    {
                        using HttpClient http = Client(version);
                        using HttpRequestMessage req = Request(HttpMethod.Head, h.Url("/fx/cacheable"), http);
                        using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "status over " + version);
                        Check.Equal("HIT", Header(resp, Constants.CacheStatusHeader), "HEAD is a hit over " + version);
                        Check.Equal((long?)getBody.Length, resp.Content.Headers.ContentLength, "Content-Length of the stored GET body over " + version);
                    }
                    Check.Equal(1, rec.Recorded("/fx/cacheable").Count, "the origin was reached once");
                }),

                Case(s, "HeadMissNotStored", "A HEAD cache miss answers the origin's Content-Length and is not stored as a GET entry", settings =>
                {
                    Endpoint(settings).Cache = new CachePolicy { Enabled = true, DefaultTtlSeconds = 60 };
                }, async (h, rec, ct) =>
                {
                    using HttpClient http = Client(HttpVersion.Version11);
                    using HttpRequestMessage req = Request(HttpMethod.Head, h.Url("/fx/cacheable-head"), http);
                    using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                    Check.Equal("MISS", Header(resp, Constants.CacheStatusHeader), "HEAD is a miss");
                    long expected = Encoding.UTF8.GetByteCount(CompatRecordingOrigin.DefaultBody(RecordingOriginId, "HEAD", "/fx/cacheable-head", 0));
                    Check.Equal((long?)expected, resp.Content.Headers.ContentLength, "origin's Content-Length");

                    using HttpResponseMessage get = await http.GetAsync(h.Url("/fx/cacheable-head"), ct).ConfigureAwait(false);
                    string body = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal("MISS", Header(get, Constants.CacheStatusHeader), "the GET after a HEAD is a miss");
                    Check.Equal(CompatRecordingOrigin.DefaultBody(RecordingOriginId, "GET", "/fx/cacheable-head", 0), body, "GET body is the origin's");
                })
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Action<SwitchboardSettings>? configure,
            Func<ProxyHarness, CompatRecordingOrigin, CancellationToken, Task> body, bool enableManagement = false)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                using CompatRecordingOrigin rec = new CompatRecordingOrigin(RecordingOriginId);
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, enableManagement: enableManagement, configure: settings =>
                {
                    settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                    settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                    settings.Origins.Add(new OriginServer
                    {
                        Identifier = RecordingOriginId,
                        Name = RecordingOriginId,
                        Hostname = "127.0.0.1",
                        Port = rec.Port,
                        Ssl = false,
                        HealthCheckIntervalMs = 1000,
                        HealthyThreshold = 1,
                        UnhealthyThreshold = 5
                    });
                    ApiEndpoint ep = V6IntKit.Endpoint("fx", RecordingOriginId, "/fx/{*rest}");
                    V6IntKit.Routes(ep, "HEAD", "/fx/{*rest}");
                    settings.Endpoints.Add(ep);
                    configure?.Invoke(settings);
                });
                try
                {
                    await harness.StartAsync(ct).ConfigureAwait(false);
                    await body(harness, rec, ct).ConfigureAwait(false);
                }
                finally
                {
                    harness.Dispose();
                }
            });
        }

        private static TestCaseDescriptor GrpcCase(string suiteId, string caseId, string displayName, bool stockCorsHeaders,
            Func<ProxyHarness, GrpcTestOrigin, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                using GrpcTestOrigin grpc = new GrpcTestOrigin(stockCorsHeaders);
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                {
                    settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                    settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                    OriginServer origin = new OriginServer
                    {
                        Identifier = "fx-grpc",
                        Name = "fx-grpc",
                        Hostname = "127.0.0.1",
                        Port = grpc.Port,
                        Ssl = false,
                        HealthCheckIntervalMs = 1000,
                        HealthyThreshold = 1,
                        UnhealthyThreshold = 5
                    };
                    origin.Connection.Protocol = OriginProtocolEnum.Http2;
                    settings.Origins.Add(origin);
                    ApiEndpoint ep = V6IntKit.Endpoint("fx-grpc", "fx-grpc");
                    V6IntKit.Routes(ep, "POST", "/test.Echo/{*rest}");
                    settings.Endpoints.Add(ep);
                });
                try
                {
                    await harness.StartAsync(ct).ConfigureAwait(false);
                    await body(harness, grpc, ct).ConfigureAwait(false);
                }
                finally
                {
                    harness.Dispose();
                }
            });
        }

        private static async Task<HttpResponseMessage> GrpcUnaryAsync(string url, CancellationToken ct)
        {
            using HttpClient http = Client(HttpVersion.Version20);
            using HttpRequestMessage req = Request(HttpMethod.Post, url, http);
            req.Headers.TryAddWithoutValidation("te", "trailers");
            req.Content = new ByteArrayContent(GrpcTestOrigin.Frame(Encoding.UTF8.GetBytes("fx")));
            req.Content.Headers.TryAddWithoutValidation("Content-Type", "application/grpc");
            HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return resp;
        }

        private static ApiEndpoint Endpoint(SwitchboardSettings settings)
        {
            return settings.Endpoints.First(e => e.Identifier == "fx");
        }

        // A request message does not take the client's default version, so it is copied here.
        private static HttpRequestMessage Request(HttpMethod method, string url, HttpClient http)
        {
            return new HttpRequestMessage(method, url)
            {
                Version = http.DefaultRequestVersion,
                VersionPolicy = http.DefaultVersionPolicy
            };
        }

        private static HttpClient Client(Version version)
        {
            SocketsHttpHandler handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None
            };
            HttpClient http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestVersion = version;
            http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
            return http;
        }

        private static string? Header(HttpResponseMessage resp, string name)
        {
            if (resp.Headers.TryGetValues(name, out IEnumerable<string>? values)) return String.Join(",", values);
            if (resp.Content.Headers.TryGetValues(name, out IEnumerable<string>? cvalues)) return String.Join(",", cvalues);
            return null;
        }

        // Every Access-Control-* response header as "name: value", names lower case, sorted by name.
        private static List<string> CorsHeaders(HttpResponseMessage resp)
        {
            List<string> found = new List<string>();
            foreach (KeyValuePair<string, System.Net.Http.Headers.HeaderStringValues> kvp in resp.Headers.NonValidated)
            {
                if (kvp.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase))
                    found.Add(kvp.Key.ToLowerInvariant() + ": " + String.Join(",", kvp.Value));
            }
            found.Sort(StringComparer.Ordinal);
            return found;
        }

        #endregion
    }
}
