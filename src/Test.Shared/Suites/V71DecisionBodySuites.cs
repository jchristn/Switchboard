namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v7.1.0 plan item E4: bounded request body access in the decision hook (<c>Hooks.DecisionBodyLimitBytes</c>,
    /// <c>Hooks.DecisionBodyRoutes</c>, <see cref="GatewayDecisionContext.Body"/>, <see cref="GatewayDecision.ReplaceBody"/>).
    /// </summary>
    public static class V71DecisionBodySuites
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

        private const string UnitSuiteId = "V71Unit_DecisionBody";
        private const string IntSuiteId = "V71Int_DecisionBody";
        private const string Handler = "body-gate";
        private const long MiB = 1024 * 1024;
        private const long GiB = 1024 * MiB;

        #endregion

        #region Unit

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "RouteTableMatching", "RouteMatcher.MatchesAny matches endpoint route syntax, ignores method case, and never matches invalid patterns", () =>
                {
                    Dictionary<string, List<string>> routes = new Dictionary<string, List<string>>
                    {
                        ["post"] = new List<string> { "/rpc", "/v1/{tenant}/batch", "/files/{*rest}" },
                        ["PUT"] = new List<string> { "/bad/{*a}/x" }
                    };
                    Check.True(RouteMatcher.MatchesAny(routes, "POST", "/rpc"), "literal, method case ignored");
                    Check.True(RouteMatcher.MatchesAny(routes, "POST", "/v1/acme/batch"), "parameter");
                    Check.True(RouteMatcher.MatchesAny(routes, "POST", "/files/a/b/c"), "catch-all");
                    Check.False(RouteMatcher.MatchesAny(routes, "POST", "/rpc/extra"), "no prefix match");
                    Check.False(RouteMatcher.MatchesAny(routes, "GET", "/rpc"), "other method");
                    Check.False(RouteMatcher.MatchesAny(routes, "PUT", "/bad/q/x"), "invalid pattern never matches");
                    Check.False(RouteMatcher.MatchesAny(new Dictionary<string, List<string>>(), "POST", "/rpc"), "empty table");
                    Check.False(RouteMatcher.MatchesAny(null!, "POST", "/rpc"), "null table");
                }),

                PolicyTestKit.Case(s, "ReplaceBodyDecision", "ReplaceBody sets the body and content type, null is an empty body, and a content type with line breaks fails validation", () =>
                {
                    GatewayDecision d = GatewayDecision.Continue().ReplaceBody(Encoding.UTF8.GetBytes("{}"), "application/json");
                    Check.Equal(2, d.ReplacementBody!.Length, "body");
                    Check.Equal("application/json", d.ReplacementContentType, "content type");
                    Check.Equal(0, d.Validate().Count, "valid");
                    GatewayDecision empty = GatewayDecision.Continue().ReplaceBody(null!);
                    Check.Equal(0, empty.ReplacementBody!.Length, "null is empty");
                    Check.True(empty.ReplacementContentType == null, "content type kept");
                    Check.True(GatewayDecision.Continue().ReplaceBody(new byte[1], "text/plain\r\nX-Evil: 1").Validate().Count > 0, "line break refused");
                }),

                PolicyTestKit.Case(s, "BodyStateDefaults", "A context built by a host has no body by default, and Body serializes as Base64", () =>
                {
                    GatewayDecisionContext c = new GatewayDecisionContext();
                    Check.Equal(GatewayBodyStateEnum.None, c.BodyState, "None");
                    Check.True(c.Body.IsEmpty, "empty body");
                    GatewayDecisionContext withBody = new GatewayDecisionContext { BodyState = GatewayBodyStateEnum.Buffered, Body = Encoding.UTF8.GetBytes("hi") };
                    string json = System.Text.Json.JsonSerializer.Serialize(withBody);
                    Check.Contains(json, "\"Buffered\"", "state as a string");
                    Check.Contains(json, Convert.ToBase64String(Encoding.UTF8.GetBytes("hi")), "Base64 body");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.1 decision hook request bodies (unit)", cases: cases);
        }

        #endregion

        #region Integration

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "AcceptanceJsonRewriteWithConcurrentGiB",
                    "Acceptance: the hook reads a JSON body and rewrites an identifier in it, the origin receives the rewritten body, while a concurrent 1 GiB upload on the same endpoint streams with flat memory",
                    ep =>
                    {
                        ep.MaxRequestBodySize = 0;
                        ep.Hooks.DecisionBodyLimitBytes = 64 * 1024;
                        ep.Hooks.DecisionBodyRoutes["POST"] = new List<string> { "/echo/rpc" };
                    },
                    async (h, origins, seen) =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            seen.Enqueue(Seen.From(c));
                            GatewayDecision d = GatewayDecision.Continue();
                            if (c.BodyState == GatewayBodyStateEnum.Buffered)
                            {
                                string json = Encoding.UTF8.GetString(c.Body.Span);
                                d.ReplaceBody(Encoding.UTF8.GetBytes(json.Replace("\"images\"", "\"p-0abc123def456\"", StringComparison.Ordinal)), "application/json");
                            }
                            return Task.FromResult(d);
                        };

                        // Settle the heap first so the baseline is not inflated by garbage from setup.
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                        long baseline = GC.GetTotalMemory(false);
                        long peak = baseline;
                        using CancellationTokenSource sampling = new CancellationTokenSource();
                        Task sampler = Task.Run(async () =>
                        {
                            while (!sampling.IsCancellationRequested)
                            {
                                long now = GC.GetTotalMemory(false);
                                if (now > Interlocked.Read(ref peak)) Interlocked.Exchange(ref peak, now);
                                try { await Task.Delay(25, sampling.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
                            }
                        });

                        using HttpClient http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                        Task<HttpResponseMessage> upload = http.PostAsync(h.Url("/upload/big"), new PatternContent(GiB, chunked: false));

                        int rewrites = 0;
                        string sent = "{\"project\":\"images\",\"action\":\"list\"}";
                        string expected = "{\"project\":\"p-0abc123def456\",\"action\":\"list\"}";
                        Stopwatch sw = Stopwatch.StartNew();
                        while ((!upload.IsCompleted || rewrites < 5) && sw.Elapsed < TimeSpan.FromMinutes(4))
                        {
                            using StringContent content = new StringContent(sent, Encoding.UTF8, "application/json");
                            using HttpResponseMessage resp = await http.PostAsync(h.Url("/echo/rpc"), content).ConfigureAwait(false);
                            Check.Equal(200, (int)resp.StatusCode, "rewrite status");
                            Check.Equal(expected, await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "the origin received the rewritten body");
                            Check.Equal(Encoding.UTF8.GetByteCount(expected).ToString(CultureInfo.InvariantCulture), Header(resp, "X-Got-Content-Length"), "Content-Length of the rewritten body");
                            Check.Equal("application/json", Header(resp, "X-Got-Content-Type"), "content type from the decision");
                            rewrites++;
                        }

                        using HttpResponseMessage big = await upload.ConfigureAwait(false);
                        sampling.Cancel();
                        await sampler.ConfigureAwait(false);
                        Check.Equal(200, (int)big.StatusCode, "upload status");
                        Check.Equal("received " + GiB + " ok", await big.Content.ReadAsStringAsync().ConfigureAwait(false), "the origin received all of the upload, unchanged");
                        Check.True(rewrites >= 5, "rewrites ran alongside the upload (" + rewrites + ")");

                        Seen? uploadSeen = seen.FirstOrDefault(x => x.Path == "/upload/big");
                        Check.True(uploadSeen != null, "the hook saw the upload");
                        Check.Equal(GatewayBodyStateEnum.Streamed, uploadSeen!.State, "the upload route is not buffered");
                        Check.Equal(0, uploadSeen.Body.Length, "no body handed to the hook");
                        Check.True(seen.Where(x => x.Path == "/echo/rpc").All(x => x.State == GatewayBodyStateEnum.Buffered), "the RPC route is buffered");

                        // A buffered 1 GiB body would add 1 GiB to the managed heap; a streamed one adds buffers only.
                        long growth = Interlocked.Read(ref peak) - baseline;
                        Check.True(growth < 256 * MiB, "memory stayed flat during the 1 GiB upload (peak growth " + (growth / MiB) + " MiB)");
                    }),

                Rig(s, "LimitBoundaries", "Bodies of the limit minus one and the limit are buffered and shown byte for byte; the limit plus one is TooLarge and still reaches the origin",
                    ep => ep.Hooks.DecisionBodyLimitBytes = 4096,
                    async (h, origins, seen) =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = Recorder(seen);
                        foreach (int size in new[] { 4095, 4096, 4097 })
                        {
                            byte[] body = Pattern(size);
                            Echo echo = await PostAsync(h, "/echo/b" + size, body).ConfigureAwait(false);
                            Check.Equal(200, echo.Status, "status " + size);
                            Check.True(Same(body, echo.Body), "origin received the body unchanged (" + size + ")");
                            Seen x = seen.Single(v => v.Path == "/echo/b" + size);
                            if (size <= 4096)
                            {
                                Check.Equal(GatewayBodyStateEnum.Buffered, x.State, "buffered at " + size);
                                Check.True(Same(body, x.Body), "the hook saw the body (" + size + ")");
                            }
                            else
                            {
                                Check.Equal(GatewayBodyStateEnum.TooLarge, x.State, "too large at " + size);
                                Check.Equal(0, x.Body.Length, "no body for a too-large request");
                            }
                            Check.Equal((long)size, x.ContentLength, "declared length");
                        }
                    }),

                Rig(s, "ChunkedIsStreamed", "A chunked body reports Streamed with no body and is relayed; replacing it fails closed with 500 before the origin",
                    ep => ep.Hooks.DecisionBodyLimitBytes = 1 * MiB,
                    async (h, origins, seen) =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            seen.Enqueue(Seen.From(c));
                            GatewayDecision d = GatewayDecision.Continue();
                            if (c.Headers.Get("x-replace") != null) d.ReplaceBody(new byte[] { 1 });
                            return Task.FromResult(d);
                        };
                        using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
                        using HttpResponseMessage ok = await http.PostAsync(h.Url("/echo/chunked"), new PatternContent(3000, chunked: true)).ConfigureAwait(false);
                        Check.Equal(200, (int)ok.StatusCode, "relayed");
                        Check.True(Same(Pattern(3000), await ok.Content.ReadAsByteArrayAsync().ConfigureAwait(false)), "body relayed unchanged");
                        Seen x = seen.Single(v => v.Path == "/echo/chunked");
                        Check.Equal(GatewayBodyStateEnum.Streamed, x.State, "chunked is Streamed");
                        Check.Equal(-1L, x.ContentLength, "no declared length");

                        int before = origins[0].CompletedUploads;
                        using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, h.Url("/echo/replace")) { Content = new PatternContent(3000, chunked: true) };
                        req.Headers.TryAddWithoutValidation("x-replace", "1");
                        using HttpResponseMessage failed = await http.SendAsync(req).ConfigureAwait(false);
                        Check.Equal(500, (int)failed.StatusCode, "replacing a streamed body fails closed");
                        Check.Equal(before, origins[0].CompletedUploads, "the origin was not contacted");
                    }),

                Rig(s, "RoutesSelectBodies", "Only routes in DecisionBodyRoutes are buffered (methods match without regard to case); other routes report Streamed and keep streaming",
                    ep =>
                    {
                        ep.Hooks.DecisionBodyLimitBytes = 1 * MiB;
                        ep.Hooks.DecisionBodyRoutes["post"] = new List<string> { "/echo/rpc", "/echo/v1/{tenant}/batch" };
                    },
                    async (h, origins, seen) =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = Recorder(seen);
                        byte[] body = Pattern(2000);
                        foreach (string path in new[] { "/echo/rpc", "/echo/v1/acme/batch", "/echo/other" })
                        {
                            Echo echo = await PostAsync(h, path, body).ConfigureAwait(false);
                            Check.True(Same(body, echo.Body), "relayed " + path);
                        }
                        Echo put = await SendAsync(h, HttpMethod.Put, "/echo/rpc", body, null).ConfigureAwait(false);
                        Check.True(Same(body, put.Body), "relayed PUT");
                        List<Seen> all = seen.ToList();
                        Check.Equal(GatewayBodyStateEnum.Buffered, all[0].State, "POST /echo/rpc buffered");
                        Check.Equal(GatewayBodyStateEnum.Buffered, all[1].State, "parameterized route buffered");
                        Check.Equal(GatewayBodyStateEnum.Streamed, all[2].State, "other route streamed");
                        Check.Equal(GatewayBodyStateEnum.Streamed, all[3].State, "other method streamed");
                    }),

                Rig(s, "ReplacedBodySurvivesRetry", "A buffered body over the 1 MiB streaming threshold is retried, and the replacement arrives byte for byte with its Content-Length on the retried origin",
                    ep =>
                    {
                        ep.Hooks.DecisionBodyLimitBytes = 8 * MiB;
                        ep.MaxRetries = 1;
                        ep.RetryOn5xx = true;
                    },
                    async (h, origins, seen) =>
                    {
                        byte[] replacement = Pattern((int)(2 * MiB) + 7);
                        replacement[0] ^= 0xFF;
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            seen.Enqueue(Seen.From(c, keepBody: false));
                            return Task.FromResult(GatewayDecision.Continue().ReplaceBody(replacement, "application/x-replaced"));
                        };
                        Echo echo = await SendAsync(h, HttpMethod.Put, "/echo/retry", Pattern((int)(3 * MiB)), "application/octet-stream").ConfigureAwait(false);
                        Check.Equal(200, echo.Status, "served after a retry");
                        Check.Equal("o2", echo.Origin, "the second origin answered");
                        Check.True(origins[0].RequestCount >= 1, "the first origin was tried");
                        Check.True(Same(replacement, echo.Body), "replacement arrived byte for byte");
                        Check.Equal(replacement.Length.ToString(CultureInfo.InvariantCulture), echo.GotContentLength, "Content-Length rewritten");
                        Check.Equal("application/x-replaced", echo.GotContentType, "content type from the decision");
                        Check.Equal(GatewayBodyStateEnum.Buffered, seen.Single().State, "a 3 MiB body under the limit is buffered");
                    }, origins: 2, failFirst: true),

                Rig(s, "CompressedBodies", "With DecompressRequests the hook sees the decoded body and the replacement is sent without Content-Encoding; without it the hook sees the encoded bytes; an undecodable body is answered 400 before the hook",
                    ep =>
                    {
                        ep.Hooks.DecisionBodyLimitBytes = 1 * MiB;
                        ep.Compression.DecompressRequests = true;
                    },
                    async (h, origins, seen) =>
                    {
                        string plain = "{\"name\":\"images\"}";
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            seen.Enqueue(Seen.From(c));
                            GatewayDecision d = GatewayDecision.Continue();
                            if (c.Headers.Get("x-replace") != null) d.ReplaceBody(Encoding.UTF8.GetBytes("{\"name\":\"p-1\"}"));
                            return Task.FromResult(d);
                        };

                        Echo kept = await SendAsync(h, HttpMethod.Post, "/echo/kept", Gzip(plain), "application/json", "Content-Encoding", "gzip").ConfigureAwait(false);
                        Check.Equal(plain, Encoding.UTF8.GetString(kept.Body), "decoded body forwarded");
                        Check.Equal("-", kept.GotContentEncoding, "no Content-Encoding");
                        Check.Equal(plain, Encoding.UTF8.GetString(seen.Last().Body), "the hook saw the decoded body");
                        Check.Equal(GatewayBodyStateEnum.Buffered, seen.Last().State, "buffered");

                        Echo replaced = await SendAsync(h, HttpMethod.Post, "/echo/replaced", Gzip(plain), "application/json", "Content-Encoding", "gzip", "x-replace", "1").ConfigureAwait(false);
                        Check.Equal("{\"name\":\"p-1\"}", Encoding.UTF8.GetString(replaced.Body), "replacement forwarded");
                        Check.Equal("-", replaced.GotContentEncoding, "replacement sent without Content-Encoding");
                        Check.Equal("14", replaced.GotContentLength, "replacement Content-Length");
                        Check.Equal("application/json", replaced.GotContentType, "client content type kept");

                        int calls = seen.Count;
                        Echo bad = await SendAsync(h, HttpMethod.Post, "/echo/bad", Encoding.UTF8.GetBytes("not gzip at all"), "application/json", "Content-Encoding", "gzip").ConfigureAwait(false);
                        Check.Equal(400, bad.Status, "undecodable body");
                        Check.Equal(calls, seen.Count, "the hook was not called");
                    }),

                Rig(s, "EncodedBodyWithoutDecompression", "Without DecompressRequests the hook sees the encoded bytes and the client's Content-Encoding is kept",
                    ep => ep.Hooks.DecisionBodyLimitBytes = 1 * MiB,
                    async (h, origins, seen) =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = Recorder(seen);
                        byte[] gz = Gzip("{\"name\":\"images\"}");
                        Echo raw = await SendAsync(h, HttpMethod.Post, "/echo/raw", gz, "application/json", "Content-Encoding", "gzip").ConfigureAwait(false);
                        Check.Equal(GatewayBodyStateEnum.Buffered, seen.Single().State, "buffered");
                        Check.True(Same(gz, seen.Single().Body), "the hook saw the encoded bytes");
                        Check.True(Same(gz, raw.Body), "encoded body forwarded");
                        Check.Equal("gzip", raw.GotContentEncoding, "Content-Encoding kept");
                    }),

                Rig(s, "MaxRequestBodySizeStillApplies", "A body over MaxRequestBodySize is never read for the hook (TooLarge) and is still answered 413 before the origin; a smaller one is buffered",
                    ep =>
                    {
                        ep.Hooks.DecisionBodyLimitBytes = 8192;
                        ep.MaxRequestBodySize = 2000;
                    },
                    async (h, origins, seen) =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = Recorder(seen);
                        Echo small = await PostAsync(h, "/echo/small", Pattern(1500)).ConfigureAwait(false);
                        Check.Equal(200, small.Status, "within limits");
                        Check.Equal(GatewayBodyStateEnum.Buffered, seen.Last().State, "buffered");
                        int completed = origins[0].CompletedUploads;
                        Echo large = await PostAsync(h, "/echo/large", Pattern(4000)).ConfigureAwait(false);
                        Check.Equal(413, large.Status, "413 as before");
                        Check.Equal(GatewayBodyStateEnum.TooLarge, seen.Last().State, "the hook saw TooLarge");
                        Check.Equal(completed, origins[0].CompletedUploads, "the origin was not contacted");
                    }),

                Rig(s, "Http2Bodies", "Over HTTP/2 a body pre-routing already read is shown without a second read, and a body over 1 MiB under the limit is read once, shown, and replaced",
                    ep => ep.Hooks.DecisionBodyLimitBytes = 4 * MiB,
                    async (h, origins, seen) =>
                    {
                        byte[] replacement = Pattern(1234);
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            seen.Enqueue(Seen.From(c));
                            GatewayDecision d = GatewayDecision.Continue();
                            if (c.Headers.Get("x-replace") != null) d.ReplaceBody(replacement);
                            return Task.FromResult(d);
                        };
                        using HttpClient http2 = new HttpClient
                        {
                            DefaultRequestVersion = HttpVersion.Version20,
                            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
                            Timeout = TimeSpan.FromSeconds(60)
                        };

                        byte[] small = Pattern(5000);
                        using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, h.Url("/echo/h2small")) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact, Content = new ByteArrayContent(small) })
                        using (HttpResponseMessage resp = await http2.SendAsync(req).ConfigureAwait(false))
                        {
                            Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                            Check.True(Same(small, await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false)), "small body relayed");
                        }
                        Check.Equal(GatewayBodyStateEnum.Buffered, seen.Last().State, "small body buffered");
                        Check.True(Same(small, seen.Last().Body), "the hook saw the small body");

                        byte[] large = Pattern((int)(2 * MiB));
                        using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, h.Url("/echo/h2large")) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact, Content = new ByteArrayContent(large) })
                        using (HttpResponseMessage resp = await http2.SendAsync(req).ConfigureAwait(false))
                        {
                            Check.True(Same(large, await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false)), "2 MiB body relayed unchanged");
                        }
                        Check.Equal(GatewayBodyStateEnum.Buffered, seen.Last().State, "2 MiB body buffered");
                        Check.True(Same(large, seen.Last().Body), "the hook saw the 2 MiB body");

                        using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, h.Url("/echo/h2replace")) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact, Content = new ByteArrayContent(large) })
                        {
                            req.Headers.TryAddWithoutValidation("x-replace", "1");
                            using HttpResponseMessage resp = await http2.SendAsync(req).ConfigureAwait(false);
                            Check.True(Same(replacement, await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false)), "replacement relayed");
                            Check.Equal("1234", Header(resp, "X-Got-Content-Length"), "replacement Content-Length");
                        }
                    }, h2c: true),

                Rig(s, "HistoryCapture", "History records a buffered body under the endpoint's capture settings, as received (not the replacement); CaptureBodies false keeps it out",
                    ep =>
                    {
                        ep.Hooks.DecisionBodyLimitBytes = 64 * 1024;
                        ep.CaptureRequestBody = true;
                    },
                    async (h, origins, seen) =>
                    {
                        h.Daemon!.Callbacks.DecideRequest = (c, t) =>
                        {
                            string caller = c.Headers.Get("x-caller") ?? "none";
                            GatewayDecision d = GatewayDecision.Continue().AddHistoryTag("caller", caller).ReplaceBody(Encoding.UTF8.GetBytes("{\"replaced\":true}"), "application/json");
                            if (caller == "private") d.CaptureBodies = false;
                            return Task.FromResult(d);
                        };
                        foreach (string caller in new[] { "public", "private" })
                        {
                            Echo echo = await SendAsync(h, HttpMethod.Post, "/echo/h", Encoding.UTF8.GetBytes("{\"secret\":\"" + caller + "\"}"), "application/json", "x-caller", caller).ConfigureAwait(false);
                            Check.Equal("{\"replaced\":true}", Encoding.UTF8.GetString(echo.Body), "replacement forwarded for " + caller);
                        }
                        Check.True(await HistoryService(h).FlushAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false), "flushed");
                        Switchboard.Core.Client.SwitchboardClient client = h.Daemon.Client;
                        RequestHistory pub = (await client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Tags = new Dictionary<string, string?> { ["caller"] = "public" } }).ConfigureAwait(false)).Objects.Single();
                        Check.Equal("{\"secret\":\"public\"}", pub.RequestBody, "body as received");
                        RequestHistory priv = (await client.RequestHistory.EnumerateAsync(new RequestHistoryEnumerationQuery { Tags = new Dictionary<string, string?> { ["caller"] = "private" } }).ConfigureAwait(false)).Objects.Single();
                        Check.True(priv.RequestBody == null, "CaptureBodies false keeps the body out");
                    }, history: true),

                GrpcCase(s, "GrpcIsStreamed", "A gRPC call reports Streamed with no body even when the endpoint buffers bodies, and completes")
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v7.1 decision hook request bodies (integration)", cases: cases);
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor Rig(
            string suiteId,
            string caseId,
            string name,
            Action<ApiEndpoint> mutate,
            Func<ProxyHarness, List<LargeBodyOrigin>, ConcurrentQueue<Seen>, Task> body,
            int origins = 1,
            bool failFirst = false,
            bool h2c = false,
            bool history = false)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, executeAsync: async ct =>
            {
                List<LargeBodyOrigin> list = new List<LargeBodyOrigin>();
                ProxyHarness? harness = null;
                try
                {
                    for (int i = 0; i < origins; i++) list.Add(new LargeBodyOrigin("o" + (i + 1), failFirst && i == 0 ? 503 : 0));
                    harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        if (h2c)
                        {
                            settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                            settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                        }
                        if (history) settings.RequestHistory.Enable = true;
                        ApiEndpoint ep = V6IntKit.Endpoint("body", list[0].Name, "/{*rest}");
                        V6IntKit.Routes(ep, "PUT", "/{*rest}");
                        V6IntKit.Routes(ep, "POST", "/{*rest}");
                        List<OriginBinding> bindings = new List<OriginBinding>();
                        for (int i = 0; i < list.Count; i++) bindings.Add(new OriginBinding(list[i].Name) { Priority = i });
                        ep.OriginServerEntries = bindings;
                        ep.Hooks.DecisionHandler = Handler;
                        mutate(ep);
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        foreach (LargeBodyOrigin origin in list) settings.Origins.Add(OriginFor(origin.Name, origin.Port));
                    });
                    await harness.StartAsync(ct).ConfigureAwait(false);
                    await body(harness, list, new ConcurrentQueue<Seen>()).ConfigureAwait(false);
                }
                finally
                {
                    harness?.Dispose();
                    foreach (LargeBodyOrigin o in list) o.Dispose();
                }
            });
        }

        private static TestCaseDescriptor GrpcCase(string suiteId, string caseId, string name)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, executeAsync: async ct =>
            {
                GrpcTestOrigin origin = new GrpcTestOrigin();
                ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                {
                    settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                    settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                    ApiEndpoint ep = V6IntKit.Endpoint("grpc", "grpc-origin", "/");
                    V6IntKit.Routes(ep, "POST", "/{*rest}");
                    ep.Hooks.DecisionHandler = Handler;
                    ep.Hooks.DecisionBodyLimitBytes = 1 * MiB;
                    settings.Endpoints.Clear();
                    settings.Endpoints.Add(ep);
                    OriginServer o = OriginFor("grpc-origin", origin.Port);
                    o.Connection.Protocol = OriginProtocolEnum.Http2;
                    settings.Origins.Add(o);
                });
                try
                {
                    await harness.StartAsync(ct).ConfigureAwait(false);
                    ConcurrentQueue<Seen> seen = new ConcurrentQueue<Seen>();
                    harness.Daemon!.Callbacks.DecideRequest = Recorder(seen);
                    using HttpClient http = new HttpClient { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact, Timeout = TimeSpan.FromSeconds(30) };
                    using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, harness.Url("/test.Echo/Unary")) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
                    req.Content = new ByteArrayContent(GrpcTestOrigin.Frame(Encoding.UTF8.GetBytes("hello")));
                    req.Content.Headers.TryAddWithoutValidation("Content-Type", "application/grpc");
                    req.Headers.TryAddWithoutValidation("TE", "trailers");
                    using HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false);
                    byte[] reply = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal("0", resp.TrailingHeaders.TryGetValues("grpc-status", out IEnumerable<string>? st) ? st.First() : "(none)", "grpc-status OK");
                    Check.True(reply.Length > 5 && Encoding.UTF8.GetString(reply, 5, reply.Length - 5) == "hello", "echoed");
                    Seen x = seen.Single();
                    Check.True(x.IsGrpc, "IsGrpc");
                    Check.Equal(GatewayBodyStateEnum.Streamed, x.State, "gRPC is always Streamed");
                    Check.Equal(0, x.Body.Length, "no body");
                }
                finally
                {
                    harness.Dispose();
                    origin.Dispose();
                }
            });
        }

        private static OriginServer OriginFor(string name, int port)
        {
            return new OriginServer
            {
                Identifier = name,
                Name = name,
                Hostname = "127.0.0.1",
                Port = port,
                Ssl = false,
                HealthCheckIntervalMs = 60000,
                UnhealthyThreshold = 2,
                HealthyThreshold = 1,
                MaxParallelRequests = 100,
                RateLimitRequestsThreshold = 1000
            };
        }

        private static Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>> Recorder(ConcurrentQueue<Seen> seen)
        {
            return (c, t) =>
            {
                seen.Enqueue(Seen.From(c));
                return Task.FromResult(GatewayDecision.Continue());
            };
        }

        private static bool Same(byte[] expected, byte[] actual)
        {
            return expected.AsSpan().SequenceEqual(actual);
        }

        private static byte[] Pattern(int size)
        {
            byte[] data = new byte[size];
            LargeBodyOrigin.FillPattern(data, size, 0);
            return data;
        }

        private static byte[] Gzip(string text)
        {
            using MemoryStream output = new MemoryStream();
            using (GZipStream gz = new GZipStream(output, CompressionLevel.Fastest, true))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                gz.Write(bytes, 0, bytes.Length);
            }
            return output.ToArray();
        }

        private static readonly HttpClient _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        private static Task<Echo> PostAsync(ProxyHarness h, string path, byte[] body)
        {
            return SendAsync(h, HttpMethod.Post, path, body, "application/octet-stream");
        }

        private static async Task<Echo> SendAsync(ProxyHarness h, HttpMethod method, string path, byte[] body, string? contentType, params string[] headers)
        {
            using HttpRequestMessage req = new HttpRequestMessage(method, h.Url(path)) { Content = new ByteArrayContent(body) };
            if (contentType != null) req.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            for (int i = 0; i + 1 < headers.Length; i += 2)
            {
                if (!req.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]))
                    req.Content.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
            }
            using HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false);
            return new Echo
            {
                Status = (int)resp.StatusCode,
                Body = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false),
                Origin = Header(resp, "X-Origin"),
                GotContentLength = Header(resp, "X-Got-Content-Length"),
                GotContentType = Header(resp, "X-Got-Content-Type"),
                GotContentEncoding = Header(resp, "X-Got-Content-Encoding")
            };
        }

        private static string? Header(HttpResponseMessage resp, string name)
        {
            if (resp.Headers.TryGetValues(name, out IEnumerable<string>? values)) return String.Join(",", values);
            if (resp.Content.Headers.TryGetValues(name, out IEnumerable<string>? content)) return String.Join(",", content);
            return null;
        }

        private static RequestHistoryCaptureService HistoryService(ProxyHarness h)
        {
            System.Reflection.FieldInfo? field = typeof(SwitchboardDaemon).GetField("_RequestHistoryService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            RequestHistoryCaptureService? svc = field?.GetValue(h.Daemon) as RequestHistoryCaptureService;
            if (svc == null) throw new InvalidOperationException("Request history service not running.");
            return svc;
        }

        /// <summary>
        /// What the hook saw for one request, copied while the hook ran.
        /// </summary>
        private sealed class Seen
        {
            public string Path { get; set; } = "";

            public GatewayBodyStateEnum State { get; set; }

            public byte[] Body { get; set; } = Array.Empty<byte>();

            public long ContentLength { get; set; }

            public bool IsGrpc { get; set; }

            public static Seen From(GatewayDecisionContext c, bool keepBody = true)
            {
                return new Seen
                {
                    Path = c.Path,
                    State = c.BodyState,
                    Body = keepBody ? c.Body.ToArray() : Array.Empty<byte>(),
                    ContentLength = c.ContentLength,
                    IsGrpc = c.IsGrpc
                };
            }
        }

        private sealed class Echo
        {
            public int Status { get; set; }

            public byte[] Body { get; set; } = Array.Empty<byte>();

            public string? Origin { get; set; }

            public string? GotContentLength { get; set; }

            public string? GotContentType { get; set; }

            public string? GotContentEncoding { get; set; }
        }

        /// <summary>
        /// Request content that writes the <see cref="LargeBodyOrigin"/> pattern without holding it in memory, with a
        /// Content-Length or chunked.
        /// </summary>
        private sealed class PatternContent : HttpContent
        {
            private readonly long _Length;
            private readonly bool _Chunked;

            public PatternContent(long length, bool chunked)
            {
                _Length = length;
                _Chunked = chunked;
                Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            }

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                byte[] buffer = new byte[65536];
                long written = 0;
                while (written < _Length)
                {
                    int len = (int)Math.Min(buffer.Length, _Length - written);
                    LargeBodyOrigin.FillPattern(buffer, len, written);
                    await stream.WriteAsync(buffer.AsMemory(0, len)).ConfigureAwait(false);
                    written += len;
                }
                await stream.FlushAsync().ConfigureAwait(false);
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _Chunked ? -1 : _Length;
                return !_Chunked;
            }
        }

        #endregion
    }
}
