namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Response compression (<see cref="CompressionPolicy"/>): network-free unit suites for negotiation,
    /// eligibility, header handling, the compressors, the policy model, and validation; and integration suites
    /// that send real traffic through the gateway to the test origin's <c>/compress/</c> routes and decode the
    /// raw response bytes.
    /// </summary>
    public static class V6CompressionSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit
        {
            get
            {
                return new List<TestSuiteDescriptor> { NegotiationSuite(), CompressorSuite(), PolicySuite() };
            }
        }

        /// <summary>
        /// Suites that boot a gateway and origins.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get
            {
                return new List<TestSuiteDescriptor> { GatewaySuite(), ManagementSuite() };
            }
        }

        #endregion

        #region Private-Members

        private const string NegotiationSuiteId = "V6Unit_CompressionNegotiation";
        private const string CompressorSuiteId = "V6Unit_Compressors";
        private const string PolicySuiteId = "V6Unit_CompressionPolicy";
        private const string GatewaySuiteId = "V6Int_Compression";
        private const string ManagementSuiteId = "V6Int_CompressionManagement";

        private static readonly CompressionEncodingEnum[] BrGzip = { CompressionEncodingEnum.Brotli, CompressionEncodingEnum.Gzip };
        private static readonly CompressionEncodingEnum[] All3 = { CompressionEncodingEnum.Brotli, CompressionEncodingEnum.Gzip, CompressionEncodingEnum.Deflate };

        private static readonly HttpClient _Http = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = false,
            UseCookies = false
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        #endregion

        #region Unit-Suites

        private static TestSuiteDescriptor NegotiationSuite()
        {
            string s = NegotiationSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "NoHeader", "A missing or empty Accept-Encoding chooses no encoding", () =>
                {
                    Check.True(ResponseCompressor.Negotiate(null, BrGzip) == null, "null");
                    Check.True(ResponseCompressor.Negotiate("", BrGzip) == null, "empty");
                    Check.True(ResponseCompressor.Negotiate("  ", BrGzip) == null, "blank");
                }),
                PolicyTestKit.Case(s, "ServerOrderBreaksTies", "With equal quality the endpoint's order wins", () =>
                {
                    Check.Equal(CompressionEncodingEnum.Brotli, ResponseCompressor.Negotiate("gzip, deflate, br", BrGzip), "br first in policy");
                    Check.Equal(CompressionEncodingEnum.Gzip, ResponseCompressor.Negotiate("br, gzip", new[] { CompressionEncodingEnum.Gzip, CompressionEncodingEnum.Brotli }), "gzip first in policy");
                }),
                PolicyTestKit.Case(s, "QualityWins", "A higher client quality beats the endpoint's order", () =>
                {
                    Check.Equal(CompressionEncodingEnum.Gzip, ResponseCompressor.Negotiate("br;q=0.5, gzip", BrGzip), "gzip q=1 over br q=0.5");
                    Check.Equal(CompressionEncodingEnum.Gzip, ResponseCompressor.Negotiate("br; q=0.2 , gzip;q=0.9", BrGzip), "spaces around parameters");
                }),
                PolicyTestKit.Case(s, "QualityZeroExcludes", "q=0 refuses an encoding", () =>
                {
                    Check.Equal(CompressionEncodingEnum.Gzip, ResponseCompressor.Negotiate("br;q=0, gzip", BrGzip), "br refused");
                    Check.True(ResponseCompressor.Negotiate("br;q=0, gzip;q=0", BrGzip) == null, "both refused");
                    Check.True(ResponseCompressor.Negotiate("*;q=0", BrGzip) == null, "star refused");
                }),
                PolicyTestKit.Case(s, "Wildcard", "* covers encodings that are not named", () =>
                {
                    Check.Equal(CompressionEncodingEnum.Brotli, ResponseCompressor.Negotiate("*", BrGzip), "star");
                    Check.Equal(CompressionEncodingEnum.Gzip, ResponseCompressor.Negotiate("br;q=0, *", BrGzip), "named refusal beats star");
                }),
                PolicyTestKit.Case(s, "AliasesAndCase", "x-gzip is gzip; tokens are case-insensitive; unknown tokens are ignored", () =>
                {
                    Check.Equal(CompressionEncodingEnum.Gzip, ResponseCompressor.Negotiate("x-gzip", BrGzip), "x-gzip");
                    Check.Equal(CompressionEncodingEnum.Brotli, ResponseCompressor.Negotiate("BR", BrGzip), "upper case");
                    Check.True(ResponseCompressor.Negotiate("zstd, compress, identity", BrGzip) == null, "nothing offered");
                    Check.Equal(CompressionEncodingEnum.Deflate, ResponseCompressor.Negotiate("deflate", All3), "deflate");
                    Check.True(ResponseCompressor.Negotiate("deflate", BrGzip) == null, "deflate not offered");
                }),
                PolicyTestKit.Case(s, "Tokens", "Content-coding tokens", () =>
                {
                    Check.Equal("br", ResponseCompressor.Token(CompressionEncodingEnum.Brotli), "br");
                    Check.Equal("gzip", ResponseCompressor.Token(CompressionEncodingEnum.Gzip), "gzip");
                    Check.Equal("deflate", ResponseCompressor.Token(CompressionEncodingEnum.Deflate), "deflate");
                }),
                PolicyTestKit.Case(s, "ContentTypes", "Content type matching: exact, type/*, +suffix, parameters, case", () =>
                {
                    List<string> p = new List<string>(CompressionPolicy.DefaultContentTypes);
                    Check.True(ResponseCompressor.MatchesContentType("application/json", p), "json");
                    Check.True(ResponseCompressor.MatchesContentType("Application/JSON; charset=utf-8", p), "parameters and case");
                    Check.True(ResponseCompressor.MatchesContentType("text/html", p), "text/*");
                    Check.True(ResponseCompressor.MatchesContentType("application/problem+json", p), "+json suffix");
                    Check.True(ResponseCompressor.MatchesContentType("application/atom+xml", p), "+xml suffix");
                    Check.True(ResponseCompressor.MatchesContentType("image/svg+xml", p), "svg");
                    Check.False(ResponseCompressor.MatchesContentType("image/png", p), "png");
                    Check.False(ResponseCompressor.MatchesContentType("application/octet-stream", p), "octet-stream");
                    Check.False(ResponseCompressor.MatchesContentType("application/zip", p), "zip");
                    Check.False(ResponseCompressor.MatchesContentType(null, p), "missing");
                    Check.False(ResponseCompressor.MatchesContentType("json", p), "no slash");
                    Check.True(ResponseCompressor.MatchesContentType("image/png", new[] { "*/*" }), "*/*");
                    Check.False(ResponseCompressor.MatchesContentType("application/jsonx", new[] { "application/json" }), "no prefix match");
                }),
                PolicyTestKit.Case(s, "DecideDisabled", "A disabled or null policy compresses nothing and reports no reason or Vary", () =>
                {
                    CompressionDecision d = Decide(new CompressionPolicy(), "gzip");
                    Check.True(d.Encoding == null && d.SkipReason == null && !d.AddVary, "disabled");
                    CompressionDecision n = ResponseCompressor.Decide(null, "GET", 200, "application/json", null, "gzip", false, false, 5000);
                    Check.True(n.Encoding == null && n.SkipReason == null && !n.AddVary, "null");
                }),
                PolicyTestKit.Case(s, "DecideCompresses", "An eligible response is compressed with Vary", () =>
                {
                    CompressionDecision d = Decide(On(), "gzip, br");
                    Check.Equal(CompressionEncodingEnum.Brotli, d.Encoding, "encoding");
                    Check.True(d.AddVary && d.SkipReason == null, "vary, no reason");
                }),
                PolicyTestKit.Case(s, "DecideSkipReasons", "Every skip reason, and whether Vary is added", () =>
                {
                    CompressionPolicy p = On();
                    Reason(Decide(p, null), TelemetryLabels.CompressionSkip.NotAccepted, true, "no accept-encoding");
                    Reason(Decide(p, "gzip", bodyLength: 100), TelemetryLabels.CompressionSkip.TooSmall, true, "too small");
                    Reason(Decide(p, "gzip", contentType: "image/png"), TelemetryLabels.CompressionSkip.ContentType, false, "content type");
                    Reason(Decide(p, "gzip", headers: H("Content-Encoding", "gzip")), TelemetryLabels.CompressionSkip.AlreadyEncoded, false, "already encoded");
                    Reason(Decide(p, "gzip", headers: H("Cache-Control", "public, No-Transform")), TelemetryLabels.CompressionSkip.NoTransform, false, "no-transform");
                    Reason(Decide(p, "gzip", status: 206), TelemetryLabels.CompressionSkip.Range, false, "206");
                    Reason(Decide(p, "gzip", headers: H("Content-Range", "bytes 0-9/20")), TelemetryLabels.CompressionSkip.Range, false, "content-range");
                    Reason(Decide(p, "gzip", status: 204), TelemetryLabels.CompressionSkip.NoBody, false, "204");
                    Reason(Decide(p, "gzip", status: 304), TelemetryLabels.CompressionSkip.NoBody, false, "304");
                    Reason(Decide(p, "gzip", method: "HEAD"), TelemetryLabels.CompressionSkip.NoBody, false, "HEAD");
                    Reason(Decide(p, "gzip", sse: true), TelemetryLabels.CompressionSkip.EventStream, false, "sse flag");
                    Reason(Decide(p, "gzip", contentType: "text/event-stream"), TelemetryLabels.CompressionSkip.EventStream, false, "event-stream type");
                    p.CompressStreaming = false;
                    Reason(Decide(p, "gzip", streaming: true), TelemetryLabels.CompressionSkip.Streaming, true, "streaming off");
                }),
                PolicyTestKit.Case(s, "DecideIdentityEncodingAllowed", "Content-Encoding: identity from the origin does not block compression", () =>
                {
                    Check.Equal(CompressionEncodingEnum.Gzip, Decide(On(), "gzip", headers: H("Content-Encoding", "identity")).Encoding, "identity");
                }),
                PolicyTestKit.Case(s, "DecideStreamingIgnoresSize", "A streamed response has no size, so MinSizeBytes does not apply", () =>
                {
                    Check.Equal(CompressionEncodingEnum.Gzip, Decide(On(), "gzip", streaming: true, bodyLength: 0).Encoding, "streamed");
                }),
                PolicyTestKit.Case(s, "Vary", "AddVary sets, merges, keeps * and does not duplicate", () =>
                {
                    NameValueCollection a = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
                    ResponseCompressor.AddVary(a);
                    Check.Equal("Accept-Encoding", a.Get("Vary"), "set");
                    NameValueCollection b = H("Vary", "Origin");
                    ResponseCompressor.AddVary(b);
                    Check.Equal("Origin, Accept-Encoding", b.Get("Vary"), "merged");
                    NameValueCollection c = H("Vary", "origin, accept-encoding");
                    ResponseCompressor.AddVary(c);
                    Check.Equal("origin, accept-encoding", c.Get("Vary"), "already present");
                    NameValueCollection d = H("Vary", "*");
                    ResponseCompressor.AddVary(d);
                    Check.Equal("*", d.Get("Vary"), "star kept");
                }),
                PolicyTestKit.Case(s, "EncodingHeaders", "Applying an encoding sets Content-Encoding, drops Content-Length, weakens a strong ETag", () =>
                {
                    NameValueCollection h = H("Content-Length", "4096");
                    h.Set("ETag", "\"abc\"");
                    ResponseCompressor.ApplyEncodingHeaders(h, CompressionEncodingEnum.Brotli);
                    Check.Equal("br", h.Get("Content-Encoding"), "content-encoding");
                    Check.True(h.Get("Content-Length") == null, "content-length removed");
                    Check.Equal("W/\"abc\"", h.Get("ETag"), "weakened");
                    NameValueCollection w = H("ETag", "W/\"abc\"");
                    ResponseCompressor.ApplyEncodingHeaders(w, CompressionEncodingEnum.Gzip);
                    Check.Equal("W/\"abc\"", w.Get("ETag"), "weak stays weak");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Compression Negotiation (unit)", cases: cases);
        }

        private static TestSuiteDescriptor CompressorSuite()
        {
            string s = CompressorSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (CompressionEncodingEnum e in All3)
            {
                CompressionEncodingEnum enc = e;
                cases.Add(PolicyTestKit.Case(s, "Buffered" + enc, "Buffered " + enc + " round-trips at every level and shrinks repetitive JSON", () =>
                {
                    byte[] original = Encoding.UTF8.GetBytes(OriginHost.CompressibleBody(8192));
                    foreach (CompressionLevelEnum level in Enum.GetValues<CompressionLevelEnum>())
                    {
                        byte[] packed = ResponseCompressor.Compress(original, enc, level);
                        Check.True(packed.Length < original.Length / 3, enc + " " + level + " ratio: " + packed.Length + "/" + original.Length);
                        Check.True(original.SequenceEqual(Decode(Token(enc), packed)), enc + " " + level + " round trip");
                    }
                    Check.True(Decode(Token(enc), ResponseCompressor.Compress(null, enc, CompressionLevelEnum.Fastest)).Length == 0, "empty body");
                }));
                cases.Add(PolicyTestKit.Case(s, "Streaming" + enc, "Streamed " + enc + " emits bytes for every chunk (flushed) and round-trips", () =>
                {
                    string[] chunks = { "first line\n", "second line\n", "", "third line\n" };
                    using (StreamingCompressor sc = new StreamingCompressor(enc, CompressionLevelEnum.Fastest))
                    using (MemoryStream all = new MemoryStream())
                    {
                        foreach (string c in chunks)
                        {
                            byte[] outBytes = sc.Write(Encoding.UTF8.GetBytes(c));
                            if (c.Length > 0) Check.True(outBytes.Length > 0, enc + " flushed output for '" + c.Trim() + "'");
                            all.Write(outBytes, 0, outBytes.Length);
                        }
                        byte[] tail = sc.Finish();
                        all.Write(tail, 0, tail.Length);
                        Check.Equal(String.Concat(chunks), Encoding.UTF8.GetString(Decode(Token(enc), all.ToArray())), enc + " round trip");
                        Check.Equal((long)Encoding.UTF8.GetByteCount(String.Concat(chunks)), sc.BytesIn, "bytes in");
                        Check.Equal(all.Length, sc.BytesOut, "bytes out");
                        Check.Throws<ObjectDisposedException>(() => sc.Write(new byte[] { 1 }), "write after finish");
                        Check.Throws<ObjectDisposedException>(() => sc.Finish(), "finish twice");
                    }
                }));
            }
            cases.Add(PolicyTestKit.Case(s, "StreamingEmpty", "A stream with no chunks still produces a valid, empty compressed body", () =>
            {
                foreach (CompressionEncodingEnum enc in All3)
                {
                    using (StreamingCompressor sc = new StreamingCompressor(enc, CompressionLevelEnum.Optimal))
                    {
                        byte[] bytes = sc.Finish();
                        Check.Equal(0, Decode(Token(enc), bytes).Length, enc + " empty");
                    }
                }
            }));
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Compressors (unit)", cases: cases);
        }

        private static TestSuiteDescriptor PolicySuite()
        {
            string s = PolicySuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Defaults", "Defaults: disabled, Brotli then gzip, Fastest, 1 KiB, standard types, streaming on", () =>
                {
                    CompressionPolicy p = new CompressionPolicy();
                    Check.False(p.Enabled, "Enabled");
                    Check.Equal("Brotli|Gzip", String.Join("|", p.Encodings), "Encodings");
                    Check.Equal(CompressionLevelEnum.Fastest, p.Level, "Level");
                    Check.Equal(1024, p.MinSizeBytes, "MinSizeBytes");
                    Check.Equal(String.Join("|", CompressionPolicy.DefaultContentTypes), String.Join("|", p.ContentTypes), "ContentTypes");
                    Check.True(p.CompressStreaming, "CompressStreaming");
                    Check.False(ReferenceEquals(p.ContentTypes, new CompressionPolicy().ContentTypes), "instances do not share lists");
                }),
                PolicyTestKit.Case(s, "ClampAndCoalesce", "MinSizeBytes clamps; null and empty Encodings restore the default; duplicates removed; null types restore the default", () =>
                {
                    CompressionPolicy p = new CompressionPolicy { MinSizeBytes = -5 };
                    Check.Equal(0, p.MinSizeBytes, "min clamp");
                    p.MinSizeBytes = Int32.MaxValue;
                    Check.Equal(10485760, p.MinSizeBytes, "max clamp");
                    p.Encodings = null!;
                    Check.Equal("Brotli|Gzip", String.Join("|", p.Encodings), "null encodings");
                    p.Encodings = new List<CompressionEncodingEnum>();
                    Check.Equal("Brotli|Gzip", String.Join("|", p.Encodings), "empty encodings");
                    p.Encodings = new List<CompressionEncodingEnum> { CompressionEncodingEnum.Gzip, CompressionEncodingEnum.Gzip, CompressionEncodingEnum.Deflate };
                    Check.Equal("Gzip|Deflate", String.Join("|", p.Encodings), "dedupe");
                    p.ContentTypes = null!;
                    Check.Equal(CompressionPolicy.DefaultContentTypes.Count, p.ContentTypes.Count, "null types");
                }),
                PolicyTestKit.Case(s, "Json", "JSON uses enum names and round-trips", () =>
                {
                    CompressionPolicy p = new CompressionPolicy { Enabled = true, Level = CompressionLevelEnum.Optimal, Encodings = new List<CompressionEncodingEnum> { CompressionEncodingEnum.Deflate } };
                    string json = JsonSerializer.Serialize(p);
                    Check.Contains(json, "\"Deflate\"", "encoding name");
                    Check.Contains(json, "\"Optimal\"", "level name");
                    CompressionPolicy back = JsonSerializer.Deserialize<CompressionPolicy>(json)!;
                    Check.True(back.Enabled && back.Level == CompressionLevelEnum.Optimal && back.Encodings.Single() == CompressionEncodingEnum.Deflate, "round trip");
                    CompressionPolicy fromText = JsonSerializer.Deserialize<CompressionPolicy>("{\"Enabled\":true,\"Encodings\":[\"Gzip\"],\"Level\":\"SmallestSize\"}")!;
                    Check.True(fromText.Enabled && fromText.Encodings.Single() == CompressionEncodingEnum.Gzip && fromText.Level == CompressionLevelEnum.SmallestSize, "parsed from names");
                }),
                PolicyTestKit.Case(s, "ValidatorAccepts", "The default policy and valid patterns pass validation", () =>
                {
                    ApiEndpointConfig e = new ApiEndpointConfig("c");
                    e.Compression = new CompressionPolicy { Enabled = true, ContentTypes = new List<string> { "text/*", "application/*+json", "application/json", "*/*" } };
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(e).Count, "valid: " + String.Join("; ", PolicyValidator.ValidateEndpoint(e)));
                }),
                PolicyTestKit.Case(s, "ValidatorRejects", "Bad patterns, an empty list while enabled, and too many entries are rejected", () =>
                {
                    foreach (string bad in new[] { "json", "text/", "/json", "text/html/x", "*/json", "text/ht ml", "application/*+", "app*/json" })
                    {
                        ApiEndpointConfig e = new ApiEndpointConfig("c");
                        e.Compression.ContentTypes = new List<string> { bad };
                        List<string> errors = PolicyValidator.ValidateEndpoint(e);
                        Check.True(errors.Any(x => x.Contains("Compression content type")), "rejects '" + bad + "'");
                    }
                    ApiEndpointConfig empty = new ApiEndpointConfig("c");
                    empty.Compression = new CompressionPolicy { Enabled = true, ContentTypes = new List<string>() };
                    Check.True(PolicyValidator.ValidateEndpoint(empty).Any(x => x.Contains("ContentTypes is empty")), "empty while enabled");
                    ApiEndpointConfig emptyOff = new ApiEndpointConfig("c");
                    emptyOff.Compression = new CompressionPolicy { Enabled = false, ContentTypes = new List<string>() };
                    Check.Equal(0, PolicyValidator.ValidateEndpoint(emptyOff).Count, "empty while disabled is fine");
                    ApiEndpointConfig many = new ApiEndpointConfig("c");
                    many.Compression.ContentTypes = Enumerable.Range(0, PolicyValidator.MaxCompressionContentTypes + 1).Select(i => "text/t" + i).ToList();
                    Check.True(PolicyValidator.ValidateEndpoint(many).Any(x => x.Contains("Compression.ContentTypes")), "too many");
                }),
                PolicyTestKit.Case(s, "SchemaPublished", "CompressionPolicy is published as an OpenAPI component schema", () =>
                {
                    Check.True(PolicySchemaBuilder.PolicyTypes.Contains(typeof(CompressionPolicy)), "listed");
                    Dictionary<string, object> schemas = new Dictionary<string, object>();
                    PolicySchemaBuilder.AddPolicySchemas(schemas);
                    Check.True(schemas.ContainsKey("CompressionPolicy"), "component present");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Compression Policy (unit)", cases: cases);
        }

        #endregion

        #region Integration-Suites

        private static TestSuiteDescriptor GatewaySuite()
        {
            string s = GatewaySuiteId;
            string body4k = OriginHost.CompressibleBody(4096);
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Gw(s, "Gzip", "gzip: Content-Encoding, Vary, smaller body that decodes to the origin's", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json", "gzip").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal("gzip", r.Header("Content-Encoding"), "content-encoding");
                    Check.Contains(r.Header("Vary") ?? "", "Accept-Encoding", "vary");
                    Check.True(r.Body.Length < 4096 / 3, "compressed size " + r.Body.Length);
                    Check.Equal(body4k, Encoding.UTF8.GetString(Decode("gzip", r.Body)), "decoded body");
                    Check.Equal(r.Body.Length.ToString(), r.Header("Content-Length") ?? r.Body.Length.ToString(), "content-length matches compressed body");
                }),
                Gw(s, "BrotliPreferred", "Brotli is chosen when the client accepts both (endpoint order)", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json", "gzip, deflate, br").ConfigureAwait(false);
                    Check.Equal("br", r.Header("Content-Encoding"), "content-encoding");
                    Check.Equal(body4k, Encoding.UTF8.GetString(Decode("br", r.Body)), "decoded body");
                }),
                Gw(s, "ClientQuality", "The client's q-values beat the endpoint order", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json", "br;q=0.1, gzip").ConfigureAwait(false);
                    Check.Equal("gzip", r.Header("Content-Encoding"), "content-encoding");
                }),
                Gw(s, "Deflate", "deflate is used when offered and it is the only one accepted", p => p.Encodings = new List<CompressionEncodingEnum> { CompressionEncodingEnum.Gzip, CompressionEncodingEnum.Deflate }, async h =>
                {
                    Raw r = await Get(h, "/compress/json", "deflate").ConfigureAwait(false);
                    Check.Equal("deflate", r.Header("Content-Encoding"), "content-encoding");
                    Check.Equal(body4k, Encoding.UTF8.GetString(Decode("deflate", r.Body)), "decoded body");
                }),
                Gw(s, "NotAccepted", "No Accept-Encoding: identity body, Vary still sent", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json", null).ConfigureAwait(false);
                    Check.True(r.Header("Content-Encoding") == null, "no content-encoding");
                    Check.Contains(r.Header("Vary") ?? "", "Accept-Encoding", "vary");
                    Check.Equal(body4k, r.Text, "body");
                }),
                Gw(s, "TooSmall", "A body under MinSizeBytes is sent as is", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json?size=200", "gzip").ConfigureAwait(false);
                    Check.True(r.Header("Content-Encoding") == null, "no content-encoding");
                    Check.Equal(OriginHost.CompressibleBody(200), r.Text, "body");
                }),
                Gw(s, "ContentTypeExcluded", "A content type outside the list is untouched and gets no Vary", null, async h =>
                {
                    Raw r = await Get(h, "/compress/blob?type=application/octet-stream", "gzip").ConfigureAwait(false);
                    Check.True(r.Header("Content-Encoding") == null, "no content-encoding");
                    Check.True(r.Header("Vary") == null || !r.Header("Vary")!.Contains("Accept-Encoding"), "no vary");
                }),
                Gw(s, "AlreadyEncoded", "An origin-encoded response is relayed once, not compressed again", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json?encoded=1", "gzip, br").ConfigureAwait(false);
                    Check.Equal("gzip", r.Header("Content-Encoding"), "origin's encoding kept");
                    Check.Equal(body4k, Encoding.UTF8.GetString(Decode("gzip", r.Body)), "decodes once");
                }),
                Gw(s, "NoTransform", "Cache-Control: no-transform is respected", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json?notransform=1", "gzip").ConfigureAwait(false);
                    Check.True(r.Header("Content-Encoding") == null, "no content-encoding");
                    Check.Equal(body4k, r.Text, "body");
                }),
                Gw(s, "PartialContent", "A response with Content-Range is not compressed", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json?range=1&status=206", "gzip").ConfigureAwait(false);
                    Check.Equal(206, r.Status, "status");
                    Check.Contains(r.Header("Content-Range") ?? "", "bytes 0-", "origin Content-Range relayed");
                    Check.True(r.Header("Content-Encoding") == null, "no content-encoding");
                }),
                Gw(s, "NoContent", "204 passes through without Content-Encoding", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json?status=204", "gzip").ConfigureAwait(false);
                    Check.Equal(204, r.Status, "status");
                    Check.True(r.Header("Content-Encoding") == null, "no content-encoding");
                }),
                Gw(s, "Head", "HEAD is answered without Content-Encoding", null, async h =>
                {
                    Raw r = await Send(h, HttpMethod.Head, "/compress/json", "gzip").ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.True(r.Header("Content-Encoding") == null, "no content-encoding");
                }),
                Gw(s, "ErrorStatusCompressed", "Error responses from the origin are compressed like any other", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json?status=500", "gzip").ConfigureAwait(false);
                    Check.Equal(500, r.Status, "status");
                    Check.Equal("gzip", r.Header("Content-Encoding"), "content-encoding");
                    Check.Equal(body4k, Encoding.UTF8.GetString(Decode("gzip", r.Body)), "decoded body");
                }),
                Gw(s, "ETagWeakened", "A strong ETag becomes weak when the body is compressed, and stays strong when not", null, async h =>
                {
                    Raw c = await Get(h, "/compress/json?etag=1", "gzip").ConfigureAwait(false);
                    Check.Equal("W/\"v1-4096\"", c.Header("ETag"), "weakened");
                    Raw i = await Get(h, "/compress/json?etag=1", null).ConfigureAwait(false);
                    Check.Equal("\"v1-4096\"", i.Header("ETag"), "identity keeps strong");
                }),
                Gw(s, "VaryMerged", "The origin's Vary is kept and Accept-Encoding appended", null, async h =>
                {
                    Raw r = await Get(h, "/compress/json?vary=Origin", "gzip").ConfigureAwait(false);
                    Check.Equal("Origin, Accept-Encoding", r.Header("Vary"), "vary");
                }),
                Gw(s, "Disabled", "With compression off (the default) nothing changes", p => p.Enabled = false, async h =>
                {
                    Raw r = await Get(h, "/compress/json", "gzip, br").ConfigureAwait(false);
                    Check.True(r.Header("Content-Encoding") == null, "no content-encoding");
                    Check.True(r.Header("Vary") == null, "no vary");
                    Check.Equal(body4k, r.Text, "body");
                }),
                Gw(s, "Chunked", "A chunked response is compressed as one stream and decodes to the identity body", null, async h =>
                {
                    Raw identity = await Get(h, "/compress/chunked", null).ConfigureAwait(false);
                    Raw gz = await Get(h, "/compress/chunked", "gzip").ConfigureAwait(false);
                    Raw br = await Get(h, "/compress/chunked", "br").ConfigureAwait(false);
                    Check.True(identity.Header("Content-Encoding") == null, "identity");
                    Check.Contains(identity.Text, OriginHost.DownloadChunks[3].Trim(), "identity has every chunk (status " + identity.Status + ", te " + identity.Header("Transfer-Encoding") + "): [" + identity.Text + "]");
                    Check.Equal("gzip", gz.Header("Content-Encoding"), "gzip encoding");
                    Check.Equal("chunked", (gz.Header("Transfer-Encoding") ?? "chunked").ToLowerInvariant(), "still chunked");
                    Check.Equal(identity.Text, Encoding.UTF8.GetString(Decode("gzip", gz.Body)), "gzip stream decodes");
                    Check.Equal("br", br.Header("Content-Encoding"), "br encoding");
                    Check.Equal(identity.Text, Encoding.UTF8.GetString(Decode("br", br.Body)), "br stream decodes");
                }),
                Gw(s, "ChunkedStreamingOff", "With CompressStreaming off, chunked responses are relayed as they are", p => p.CompressStreaming = false, async h =>
                {
                    Raw r = await Get(h, "/compress/chunked", "gzip").ConfigureAwait(false);
                    Check.True(r.Header("Content-Encoding") == null, "no content-encoding");
                    Check.Contains(r.Text, OriginHost.DownloadChunks[0].Trim(), "plain text");
                }),
                Gw(s, "ServerSentEventsUntouched", "Server-sent events are never compressed", null, async h =>
                {
                    Raw r = await Get(h, "/events", "gzip, br").ConfigureAwait(false);
                    Check.True(r.Header("Content-Encoding") == null, "no content-encoding");
                    Check.Contains(r.Text, "data:", "event stream text (status " + r.Status + ", type " + r.Header("Content-Type") + "): [" + r.Text + "]");
                }),
                Gw(s, "CustomContentTypes", "A custom content type list is honored", p => p.ContentTypes = new List<string> { "application/octet-stream" }, async h =>
                {
                    Raw bin = await Get(h, "/compress/blob?type=application/octet-stream", "gzip").ConfigureAwait(false);
                    Check.Equal("gzip", bin.Header("Content-Encoding"), "octet-stream now compressed");
                    Raw json = await Get(h, "/compress/json", "gzip").ConfigureAwait(false);
                    Check.True(json.Header("Content-Encoding") == null, "json no longer listed");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Response Compression (integration)", cases: cases);
        }

        private static TestSuiteDescriptor ManagementSuite()
        {
            string s = ManagementSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                V6IntKit.Case(s, "RoundTrip", "Compression set through the management API is stored and returned", 1, null, async h =>
                {
                    ApiEndpointConfig e = new ApiEndpointConfig("v6-compress-mgmt") { Name = "compress" };
                    e.Compression = new CompressionPolicy
                    {
                        Enabled = true,
                        Encodings = new List<CompressionEncodingEnum> { CompressionEncodingEnum.Gzip },
                        Level = CompressionLevelEnum.Optimal,
                        MinSizeBytes = 512,
                        ContentTypes = new List<string> { "application/json" },
                        CompressStreaming = false
                    };
                    Raw created = await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false);
                    Check.Equal(201, created.Status, "create: " + created.Text);
                    Raw got = await Mgmt(h, "GET", "/endpoints/" + e.GUID, null).ConfigureAwait(false);
                    Check.Equal(200, got.Status, "get");
                    ApiEndpointConfig stored = JsonSerializer.Deserialize<ApiEndpointConfig>(got.Text)!;
                    CompressionPolicy c = stored.Compression;
                    Check.True(c.Enabled && c.Encodings.Single() == CompressionEncodingEnum.Gzip && c.Level == CompressionLevelEnum.Optimal
                        && c.MinSizeBytes == 512 && c.ContentTypes.Single() == "application/json" && !c.CompressStreaming, "stored policy");
                    Check.Contains(got.Text, "\"Compression\"", "named in JSON");
                }, enableManagement: true),
                V6IntKit.Case(s, "Rejected", "An invalid content type pattern is rejected with 400 and nothing is stored", 1, null, async h =>
                {
                    ApiEndpointConfig e = new ApiEndpointConfig("v6-compress-bad") { Name = "bad" };
                    e.Compression = new CompressionPolicy { Enabled = true, ContentTypes = new List<string> { "json" } };
                    Raw r = await Mgmt(h, "POST", "/endpoints", e).ConfigureAwait(false);
                    Check.Equal(400, r.Status, "status");
                    string description = JsonDocument.Parse(r.Text).RootElement.GetProperty("Description").GetString() ?? "";
                    Check.Contains(description, "Compression content type 'json'", "message names the entry: " + r.Text);
                    Raw g = await Mgmt(h, "GET", "/endpoints/" + e.GUID, null).ConfigureAwait(false);
                    Check.Equal(404, g.Status, "not stored");
                }, enableManagement: true)
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Compression Management API (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Gw(string suiteId, string caseId, string name, Action<CompressionPolicy>? mutate, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(suiteId, caseId, name, 1, V6IntKit.Single(ep =>
            {
                V6IntKit.Routes(ep, "GET", "/compress/{name}", "/events");
                V6IntKit.Routes(ep, "HEAD", "/compress/{name}");
                ep.Compression = new CompressionPolicy { Enabled = true };
                mutate?.Invoke(ep.Compression);
            }), body);
        }

        private static CompressionPolicy On()
        {
            return new CompressionPolicy { Enabled = true };
        }

        private static CompressionDecision Decide(
            CompressionPolicy p,
            string? accept,
            string method = "GET",
            int status = 200,
            string contentType = "application/json",
            NameValueCollection? headers = null,
            bool sse = false,
            bool streaming = false,
            long bodyLength = 5000)
        {
            return ResponseCompressor.Decide(p, method, status, contentType, headers ?? new NameValueCollection(), accept, sse, streaming, bodyLength);
        }

        private static void Reason(CompressionDecision d, string reason, bool vary, string label)
        {
            Check.True(d.Encoding == null, label + ": not compressed");
            Check.Equal(reason, d.SkipReason, label + ": reason");
            Check.Equal(vary, d.AddVary, label + ": vary");
        }

        private static NameValueCollection H(string name, string value)
        {
            NameValueCollection h = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            h.Set(name, value);
            return h;
        }

        private static string Token(CompressionEncodingEnum e)
        {
            return ResponseCompressor.Token(e);
        }

        private static byte[] Decode(string encoding, byte[] data)
        {
            using (MemoryStream input = new MemoryStream(data))
            using (Stream d = encoding == "br" ? new BrotliStream(input, CompressionMode.Decompress)
                : encoding == "deflate" ? new ZLibStream(input, CompressionMode.Decompress)
                : new GZipStream(input, CompressionMode.Decompress))
            using (MemoryStream output = new MemoryStream())
            {
                d.CopyTo(output);
                return output.ToArray();
            }
        }

        private static Task<Raw> Get(ProxyHarness h, string path, string? acceptEncoding)
        {
            return Send(h, HttpMethod.Get, path, acceptEncoding);
        }

        private static async Task<Raw> Send(ProxyHarness h, HttpMethod method, string path, string? acceptEncoding)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(method, h.Url(path)))
            {
                if (acceptEncoding != null) req.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
                return await Read(req).ConfigureAwait(false);
            }
        }

        private static async Task<Raw> Mgmt(ProxyHarness h, string method, string path, object? body)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod(method), h.ManagementUrl("/_sb/v1.0" + path)))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "sbadmin");
                if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body, body.GetType()), Encoding.UTF8, "application/json");
                return await Read(req).ConfigureAwait(false);
            }
        }

        private static async Task<Raw> Read(HttpRequestMessage req)
        {
            using (HttpResponseMessage resp = await _Http.SendAsync(req).ConfigureAwait(false))
            {
                Raw r = new Raw { Status = (int)resp.StatusCode, Body = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false) };
                foreach (KeyValuePair<string, HeaderStringValues> kvp in resp.Headers.NonValidated) r.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                foreach (KeyValuePair<string, HeaderStringValues> kvp in resp.Content.Headers.NonValidated) r.Headers[kvp.Key] = String.Join(", ", kvp.Value);
                return r;
            }
        }

        #endregion

        #region Private-Classes

        private sealed class Raw
        {
            public int Status { get; set; } = 0;

            public byte[] Body { get; set; } = Array.Empty<byte>();

            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string Text
            {
                get { return Encoding.UTF8.GetString(Body); }
            }

            public string? Header(string name)
            {
                return Headers.TryGetValue(name, out string? v) ? v : null;
            }
        }

        #endregion
    }
}
