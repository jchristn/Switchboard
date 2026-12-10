#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.2.2 SB-10: content headers on a request with no body. Through 7.2.1 the gateway attached content headers only
    /// to a request body, so a body-less <c>PUT</c> (an object-store copy that replaces metadata, for example) reached
    /// the origin without the <c>Content-Type</c>, <c>Content-Language</c>, <c>Content-Disposition</c>, or
    /// <c>Content-MD5</c> the client sent. Now an empty body carries them. Requests with no content header are
    /// unchanged; <c>TRACE</c> never gets content.
    /// </summary>
    public static class V72EmptyBodyHeadersSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite() };

        #endregion

        #region Private-Members

        private const string IntId = "V72Int_EmptyBodyHeaders";
        private static readonly string[] _BodyMethods = new[] { "PUT", "POST", "PATCH", "DELETE" };

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor IntegrationSuite()
        {
            return new TestSuiteDescriptor(IntId, "7.2.2 content headers on requests with no body (integration, " + TestDatabaseProvider.Name + ")", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(IntId, "PutContentTypeForwarded",
                    "A PUT with Content-Type and Content-Length: 0 reaches the origin with the Content-Type exactly as sent (failed through 7.2.1)",
                    PutContentTypeForwardedAsync),
                new TestCaseDescriptor(IntId, "MethodsAndFraming",
                    "PUT, POST, PATCH, and DELETE, with Content-Length: 0 and with no Content-Length, forward Content-Type, Content-Language, and Content-Disposition",
                    MethodsAndFramingAsync),
                new TestCaseDescriptor(IntId, "CopyStyle",
                    "A copy-style PUT (copy source, REPLACE directive, new Content-Type, no body) forwards all three headers",
                    CopyStyleAsync),
                new TestCaseDescriptor(IntId, "OtherContentHeaderOnly",
                    "A body-less PUT with Content-MD5 and no Content-Type forwards Content-MD5 and gains no Content-Type",
                    OtherContentHeaderOnlyAsync),
                new TestCaseDescriptor(IntId, "NoContentHeadersUnchanged",
                    "A body-less request with no content header reaches the origin with no Content-Type and no new framing on GET",
                    NoContentHeadersUnchangedAsync),
                new TestCaseDescriptor(IntId, "GetWithContentType",
                    "A GET with Content-Type and no body forwards the header and is sent with Content-Length: 0",
                    GetWithContentTypeAsync),
                new TestCaseDescriptor(IntId, "HeadAndTrace",
                    "HEAD with Content-Type forwards it; TRACE gets no content header and still reaches the origin",
                    HeadAndTraceAsync),
                new TestCaseDescriptor(IntId, "BodyUnchanged",
                    "A PUT with a body still sends the body and its Content-Type",
                    BodyUnchangedAsync),
                new TestCaseDescriptor(IntId, "Http2Client",
                    "A body-less PUT with Content-Type over HTTP/2 from the client reaches the HTTP/1.1 origin with it",
                    Http2ClientAsync)
            });
        }

        private static async Task PutContentTypeForwardedAsync(CancellationToken token)
        {
            await RunAsync(async (h, origin) =>
            {
                CompatHttpMessage seen = await SendAsync(h, origin, "PUT", "/r/put-ct", new[] { "Content-Type: text/plain; charset=utf-8", "Content-Length: 0" }, null, token).ConfigureAwait(false);
                Check.Equal("text/plain; charset=utf-8", seen.Header("Content-Type"), "Content-Type at the origin");
                Check.Equal(0, seen.Body.Length, "no body");
            }, token).ConfigureAwait(false);
        }

        private static async Task MethodsAndFramingAsync(CancellationToken token)
        {
            await RunAsync(async (h, origin) =>
            {
                int n = 0;
                foreach (string method in _BodyMethods)
                {
                    foreach (bool withLength in new[] { true, false })
                    {
                        List<string> lines = new List<string>
                        {
                            "Content-Type: Application/Vnd.Test+JSON; Charset=UTF-8; x=\"1\"",
                            "Content-Language: de",
                            "Content-Disposition: attachment; filename=\"a.txt\""
                        };
                        if (withLength) lines.Add("Content-Length: 0");
                        string label = method + (withLength ? " Content-Length: 0" : " no Content-Length");
                        CompatHttpMessage seen = await SendAsync(h, origin, method, "/r/m" + (n++), lines, null, token).ConfigureAwait(false);
                        Check.Equal("Application/Vnd.Test+JSON; Charset=UTF-8; x=\"1\"", seen.Header("Content-Type"), label + " Content-Type");
                        Check.Equal("de", seen.Header("Content-Language"), label + " Content-Language");
                        Check.Equal("attachment; filename=\"a.txt\"", seen.Header("Content-Disposition"), label + " Content-Disposition");
                        Check.Equal(0, seen.Body.Length, label + " no body");
                    }
                }
            }, token).ConfigureAwait(false);
        }

        private static async Task CopyStyleAsync(CancellationToken token)
        {
            await RunAsync(async (h, origin) =>
            {
                CompatHttpMessage seen = await SendAsync(h, origin, "PUT", "/r/copy", new[]
                {
                    "x-copy-source: /b/src",
                    "x-metadata-directive: REPLACE",
                    "Content-Type: image/png"
                }, null, token).ConfigureAwait(false);
                Check.Equal("/b/src", seen.Header("x-copy-source"), "copy source");
                Check.Equal("REPLACE", seen.Header("x-metadata-directive"), "directive");
                Check.Equal("image/png", seen.Header("Content-Type"), "new Content-Type");
            }, token).ConfigureAwait(false);
        }

        private static async Task OtherContentHeaderOnlyAsync(CancellationToken token)
        {
            await RunAsync(async (h, origin) =>
            {
                CompatHttpMessage seen = await SendAsync(h, origin, "PUT", "/r/md5", new[] { "Content-MD5: 1B2M2Y8AsgTpgAmY7PhCfg==", "Content-Length: 0" }, null, token).ConfigureAwait(false);
                Check.Equal("1B2M2Y8AsgTpgAmY7PhCfg==", seen.Header("Content-MD5"), "Content-MD5");
                Check.True(seen.Header("Content-Type") == null, "no Content-Type added (got " + seen.Header("Content-Type") + ")");
            }, token).ConfigureAwait(false);
        }

        private static async Task NoContentHeadersUnchangedAsync(CancellationToken token)
        {
            await RunAsync(async (h, origin) =>
            {
                foreach (string method in _BodyMethods)
                {
                    CompatHttpMessage seen = await SendAsync(h, origin, method, "/r/plain-" + method.ToLowerInvariant(), new[] { "Content-Length: 0" }, null, token).ConfigureAwait(false);
                    Check.True(seen.Header("Content-Type") == null, method + " no Content-Type (got " + seen.Header("Content-Type") + ")");
                }
                CompatHttpMessage get = await SendAsync(h, origin, "GET", "/r/plain-get", Array.Empty<string>(), null, token).ConfigureAwait(false);
                Check.True(get.Header("Content-Type") == null, "GET no Content-Type");
                Check.True(get.Header("Content-Length") == null, "GET no Content-Length (got " + get.Header("Content-Length") + ")");
                Check.True(get.Header("Transfer-Encoding") == null, "GET not chunked");
            }, token).ConfigureAwait(false);
        }

        private static async Task GetWithContentTypeAsync(CancellationToken token)
        {
            await RunAsync(async (h, origin) =>
            {
                CompatHttpMessage seen = await SendAsync(h, origin, "GET", "/r/get-ct", new[] { "Content-Type: application/json" }, null, token).ConfigureAwait(false);
                Check.Equal("application/json", seen.Header("Content-Type"), "Content-Type");
                Check.Equal("0", seen.Header("Content-Length"), "framing: Content-Length: 0");
                Check.Equal(0, seen.Body.Length, "no body");
            }, token).ConfigureAwait(false);
        }

        private static async Task HeadAndTraceAsync(CancellationToken token)
        {
            await RunAsync(async (h, origin) =>
            {
                CompatHttpMessage head = await SendAsync(h, origin, "HEAD", "/r/head-ct", new[] { "Content-Type: text/plain" }, null, token).ConfigureAwait(false);
                Check.Equal("text/plain", head.Header("Content-Type"), "HEAD Content-Type");

                CompatHttpMessage trace = await SendAsync(h, origin, "TRACE", "/r/trace-ct", new[] { "Content-Type: text/plain" }, null, token).ConfigureAwait(false);
                Check.True(trace.Header("Content-Type") == null, "TRACE carries no content header");
                // .NET already sent TRACE with Content-Length: 0 through 7.2.1; that framing is unchanged.
                Check.Equal(0, trace.Body.Length, "TRACE has no body");
            }, token).ConfigureAwait(false);
        }

        private static async Task BodyUnchangedAsync(CancellationToken token)
        {
            await RunAsync(async (h, origin) =>
            {
                byte[] body = Encoding.UTF8.GetBytes("hello");
                CompatHttpMessage seen = await SendAsync(h, origin, "PUT", "/r/with-body", new[] { "Content-Type: text/plain", "Content-Language: en", "Content-Length: 5" }, body, token).ConfigureAwait(false);
                Check.Equal("text/plain", seen.Header("Content-Type"), "Content-Type");
                Check.Equal("en", seen.Header("Content-Language"), "Content-Language");
                Check.Equal("hello", Encoding.UTF8.GetString(seen.Body), "body");
            }, token).ConfigureAwait(false);
        }

        private static async Task Http2ClientAsync(CancellationToken token)
        {
            await RunAsync(async (h, origin) =>
            {
                using HttpClient http = new HttpClient();
                using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, h.Url("/r/h2-put"));
                req.Version = HttpVersion.Version20;
                req.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
                req.Content = new ByteArrayContent(Array.Empty<byte>());
                req.Content.Headers.TryAddWithoutValidation("Content-Type", "image/webp");
                req.Content.Headers.TryAddWithoutValidation("Content-Language", "fr");
                using HttpResponseMessage resp = await http.SendAsync(req, token).ConfigureAwait(false);
                Check.Equal(2, resp.Version.Major, "HTTP/2 to the gateway");
                Check.Equal(200, (int)resp.StatusCode, "status");
                List<CompatHttpMessage> seen = await origin.WaitForAsync("/r/h2-put", 1, 5000, token).ConfigureAwait(false);
                Check.Equal(1, seen.Count, "origin saw the request");
                Check.Equal("image/webp", seen[0].Header("Content-Type"), "Content-Type");
                Check.Equal("fr", seen[0].Header("Content-Language"), "Content-Language");
            }, token).ConfigureAwait(false);
        }

        private static async Task<CompatHttpMessage> SendAsync(ProxyHarness h, CompatRecordingOrigin origin, string method, string target, IEnumerable<string> lines, byte[]? body, CancellationToken token)
        {
            byte[] request = CompatRawClient.Build(method, target, "127.0.0.1:" + h.ProxyPort, lines, body);
            CompatHttpMessage resp = await CompatRawClient.SendAsync(h.ProxyPort, method, request, 15000, token).ConfigureAwait(false);
            Check.Equal(200, resp.Status, method + " " + target + " status (" + Encoding.UTF8.GetString(resp.Body) + ")");
            List<CompatHttpMessage> seen = await origin.WaitForAsync(target, 1, 5000, token).ConfigureAwait(false);
            Check.Equal(1, seen.Count, method + " " + target + " reached the origin once");
            return seen[0];
        }

        private static async Task RunAsync(Func<ProxyHarness, CompatRecordingOrigin, Task> body, CancellationToken token)
        {
            using CompatRecordingOrigin origin = new CompatRecordingOrigin("rec");
            ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
            {
                settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                ApiEndpoint ep = V6IntKit.Endpoint("empty-body", "rec", "/r/{*rest}");
                foreach (string method in new[] { "PUT", "POST", "PATCH", "DELETE", "HEAD", "TRACE" }) V6IntKit.Routes(ep, method, "/r/{*rest}");
                settings.Endpoints.Clear();
                settings.Endpoints.Add(ep);
                settings.Origins.Add(new OriginServer
                {
                    Identifier = "rec",
                    Name = "rec",
                    Hostname = "127.0.0.1",
                    Port = origin.Port,
                    HealthCheckIntervalMs = 1000,
                    HealthyThreshold = 1
                });
            }, waitForHealthy: false);
            try
            {
                await harness.StartAsync(token).ConfigureAwait(false);
                OriginServer live = harness.Settings.Origins.Single(o => o.Identifier == "rec");
                Check.True(await V6IntKit.WaitUntilAsync(() => live.Healthy, 10000).ConfigureAwait(false), "origin healthy");
                await body(harness, origin).ConfigureAwait(false);
            }
            finally
            {
                harness.Dispose();
            }
        }

        #endregion
    }
}
