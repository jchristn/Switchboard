#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Request body decompression (<see cref="CompressionPolicy.DecompressRequests"/>): unit suites for
    /// <see cref="RequestDecompressor"/> and the policy fields, and an integration suite that sends compressed
    /// buffered and chunked bodies through the gateway and checks what the origin received.
    /// </summary>
    public static class V6RequestDecompressionSuites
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
        /// Suites that boot a gateway and an origin.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get
            {
                return new List<TestSuiteDescriptor> { GatewaySuite() };
            }
        }

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V6Unit_RequestDecompression";
        private const string GatewaySuiteId = "V6Int_RequestDecompression";

        #endregion

        #region Unit-Suites

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            byte[] plain = Plain(20000);
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "Parse", "Content-Encoding parsing: supported codings in order, anything else passes through", () =>
                {
                    Codings("gzip", "gzip", CompressionEncodingEnum.Gzip);
                    Codings("x-gzip", "x-gzip", CompressionEncodingEnum.Gzip);
                    Codings("GZip", "case", CompressionEncodingEnum.Gzip);
                    Codings("br", "br", CompressionEncodingEnum.Brotli);
                    Codings("deflate", "deflate", CompressionEncodingEnum.Deflate);
                    Codings("gzip, br", "list", CompressionEncodingEnum.Gzip, CompressionEncodingEnum.Brotli);
                    Codings("identity, gzip", "identity ignored", CompressionEncodingEnum.Gzip);
                    Check.False(RequestDecompressor.TryParse(null, out _), "null");
                    Check.False(RequestDecompressor.TryParse("  ", out _), "blank");
                    Check.False(RequestDecompressor.TryParse("identity", out _), "identity only");
                    Check.False(RequestDecompressor.TryParse("zstd", out _), "zstd");
                    Check.False(RequestDecompressor.TryParse("gzip, zstd", out List<CompressionEncodingEnum> partial), "one unsupported");
                    Check.Equal(0, partial.Count, "no codings when one is unsupported");
                }),
                PolicyTestKit.Case(s, "RoundTrip", "gzip, br, and deflate bodies decode to the original", () =>
                {
                    foreach (string e in new[] { "gzip", "br", "deflate" })
                    {
                        RequestDecompressor.TryParse(e, out List<CompressionEncodingEnum> c);
                        Check.True(plain.SequenceEqual(RequestDecompressor.Decompress(Encode(plain, e), c, 0)), e);
                    }
                }),
                PolicyTestKit.Case(s, "Stacked", "A list of codings is removed last first", () =>
                {
                    byte[] body = Encode(Encode(plain, "gzip"), "br");
                    RequestDecompressor.TryParse("gzip, br", out List<CompressionEncodingEnum> c);
                    Check.True(plain.SequenceEqual(RequestDecompressor.Decompress(body, c, 0)), "decoded");
                }),
                PolicyTestKit.Case(s, "Limit", "A body that expands past the limit throws RequestBodyTooLargeException", () =>
                {
                    byte[] bomb = Encode(new byte[10 * 1024 * 1024], "gzip");
                    Check.True(bomb.Length < 200 * 1024, "bomb is small: " + bomb.Length);
                    RequestDecompressor.TryParse("gzip", out List<CompressionEncodingEnum> c);
                    RequestBodyTooLargeException? thrown = null;
                    try { RequestDecompressor.Decompress(bomb, c, 1024 * 1024); }
                    catch (RequestBodyTooLargeException ex) { thrown = ex; }
                    Check.True(thrown != null, "thrown");
                    Check.Equal(1024L * 1024, thrown!.MaxBytes, "max bytes");
                    Check.Equal(10 * 1024 * 1024, RequestDecompressor.Decompress(bomb, c, 0).Length, "no limit");
                    Check.Equal(plain.Length, RequestDecompressor.Decompress(Encode(plain, "gzip"), c, plain.Length).Length, "exactly at the limit");
                }),
                PolicyTestKit.Case(s, "Malformed", "Data that is not valid for its coding throws InvalidDataException", () =>
                {
                    foreach (string e in new[] { "gzip", "br", "deflate" })
                    {
                        RequestDecompressor.TryParse(e, out List<CompressionEncodingEnum> c);
                        bool threw = false;
                        try { RequestDecompressor.Decompress(Encoding.UTF8.GetBytes("this is not compressed at all, just text"), c, 0); }
                        catch (InvalidDataException) { threw = true; }
                        Check.True(threw, e);
                    }
                }),
                PolicyTestKit.AsyncCase(s, "Streamed", "A streamed body decodes across small chunks", async () =>
                {
                    foreach (string e in new[] { "gzip", "br", "deflate" })
                    {
                        RequestDecompressor.TryParse(e, out List<CompressionEncodingEnum> c);
                        Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> read = RequestDecompressor.Streamed(Chunks(Encode(plain, e), 37), c);
                        byte[] decoded = await Drain(read).ConfigureAwait(false);
                        Check.True(plain.SequenceEqual(decoded), e);
                    }
                }),
                PolicyTestKit.AsyncCase(s, "StreamedMalformed", "A streamed body that is not valid throws InvalidDataException", async () =>
                {
                    RequestDecompressor.TryParse("gzip", out List<CompressionEncodingEnum> c);
                    bool threw = false;
                    try { await Drain(RequestDecompressor.Streamed(Chunks(new byte[5000], 100), c)).ConfigureAwait(false); }
                    catch (InvalidDataException) { threw = true; }
                    Check.True(threw, "thrown");
                }),
                PolicyTestKit.AsyncCase(s, "StreamedLimit", "ClientBodyContent applies its limit to the decoded bytes and flags bad data", async () =>
                {
                    RequestDecompressor.TryParse("gzip", out List<CompressionEncodingEnum> c);
                    ClientBodyContent big = new ClientBodyContent(RequestDecompressor.Streamed(Chunks(Encode(new byte[2 * 1024 * 1024], "gzip"), 500), c), 1024 * 1024);
                    bool tooLarge = false;
                    try { await big.CopyToAsync(new MemoryStream()).ConfigureAwait(false); }
                    catch (RequestBodyTooLargeException) { tooLarge = true; }
                    Check.True(tooLarge && big.LimitExceeded, "limit");

                    ClientBodyContent bad = new ClientBodyContent(RequestDecompressor.Streamed(Chunks(new byte[5000], 100), c));
                    bool invalid = false;
                    try { await bad.CopyToAsync(new MemoryStream()).ConfigureAwait(false); }
                    catch (InvalidDataException) { invalid = true; }
                    Check.True(invalid && bad.Malformed && !bad.LimitExceeded, "malformed");
                }),
                PolicyTestKit.Case(s, "PolicyFields", "DecompressRequests is off by default; MaxDecompressedRequestBytes defaults to 100 MiB and is clamped", () =>
                {
                    CompressionPolicy p = new CompressionPolicy();
                    Check.False(p.DecompressRequests, "off by default");
                    Check.Equal(104857600L, p.MaxDecompressedRequestBytes, "default");
                    p.MaxDecompressedRequestBytes = -5;
                    Check.Equal(0L, p.MaxDecompressedRequestBytes, "minimum");
                    p.MaxDecompressedRequestBytes = Int64.MaxValue;
                    Check.Equal((long)Int32.MaxValue, p.MaxDecompressedRequestBytes, "maximum");
                    CompressionPolicy round = System.Text.Json.JsonSerializer.Deserialize<CompressionPolicy>(
                        System.Text.Json.JsonSerializer.Serialize(new CompressionPolicy { DecompressRequests = true, MaxDecompressedRequestBytes = 5000 }))!;
                    Check.True(round.DecompressRequests, "json: flag");
                    Check.Equal(5000L, round.MaxDecompressedRequestBytes, "json: limit");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Request Decompression (unit)", cases: cases);
        }

        #endregion

        #region Integration-Suites

        private static TestSuiteDescriptor GatewaySuite()
        {
            string s = GatewaySuiteId;
            byte[] json = Encoding.UTF8.GetBytes("{\"items\":[" + String.Join(",", Enumerable.Range(0, 400).Select(i => "{\"id\":" + i + ",\"name\":\"item " + i + "\"}")) + "]}");
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Gw(s, "Gzip", "A gzip body reaches the origin decoded, without Content-Encoding", null, async (h, o) =>
                {
                    int status = await Post(h, "/api/users", Encode(json, "gzip"), "gzip").ConfigureAwait(false);
                    Check.Equal(201, status, "status");
                    Check.True(json.SequenceEqual(o.LastRequestBytes ?? Array.Empty<byte>()), "origin got the decoded body");
                    Check.False(HasHeader(o, "Content-Encoding"), "no Content-Encoding at the origin");
                    Check.Equal(json.Length.ToString(), Header(o, "Content-Length"), "content-length of the decoded body");
                }),
                Gw(s, "BrotliDeflateStacked", "br, deflate, and a list of codings are decoded", null, async (h, o) =>
                {
                    foreach ((string encoding, byte[] body) in new[] { ("br", Encode(json, "br")), ("deflate", Encode(json, "deflate")), ("gzip, br", Encode(Encode(json, "gzip"), "br")) })
                    {
                        Check.Equal(201, await Post(h, "/api/users", body, encoding).ConfigureAwait(false), encoding + ": status");
                        Check.True(json.SequenceEqual(o.LastRequestBytes ?? Array.Empty<byte>()), encoding + ": decoded");
                        Check.False(HasHeader(o, "Content-Encoding"), encoding + ": no Content-Encoding");
                    }
                }),
                Gw(s, "OffByDefault", "Without DecompressRequests the compressed body and header are forwarded unchanged", p => p.DecompressRequests = false, async (h, o) =>
                {
                    byte[] gz = Encode(json, "gzip");
                    Check.Equal(201, await Post(h, "/api/users", gz, "gzip").ConfigureAwait(false), "status");
                    Check.True(gz.SequenceEqual(o.LastRequestBytes ?? Array.Empty<byte>()), "compressed bytes forwarded");
                    Check.Equal("gzip", Header(o, "Content-Encoding"), "Content-Encoding forwarded");
                }),
                Gw(s, "UnsupportedPassesThrough", "A coding the gateway does not decode is forwarded unchanged", null, async (h, o) =>
                {
                    byte[] raw = Encoding.UTF8.GetBytes("opaque zstd bytes");
                    Check.Equal(201, await Post(h, "/api/users", raw, "zstd").ConfigureAwait(false), "status");
                    Check.True(raw.SequenceEqual(o.LastRequestBytes ?? Array.Empty<byte>()), "bytes unchanged");
                    Check.Equal("zstd", Header(o, "Content-Encoding"), "header unchanged");
                }),
                Gw(s, "Malformed", "A body that is not valid gzip is answered with 400 and never reaches the origin", null, async (h, o) =>
                {
                    int before = o.RequestCount;
                    Check.Equal(400, await Post(h, "/api/users", Encoding.UTF8.GetBytes("not gzip at all"), "gzip").ConfigureAwait(false), "status");
                    Check.Equal(before, o.RequestCount, "origin not contacted");
                }),
                Gw(s, "Bomb", "A body that expands past MaxDecompressedRequestBytes is answered with 413", p => p.MaxDecompressedRequestBytes = 1024 * 1024, async (h, o) =>
                {
                    int before = o.RequestCount;
                    Check.Equal(413, await Post(h, "/api/users", Encode(new byte[8 * 1024 * 1024], "gzip"), "gzip").ConfigureAwait(false), "status");
                    Check.Equal(before, o.RequestCount, "origin not contacted");
                }),
                Gw(s, "MaxRequestBodySizeDecoded", "MaxRequestBodySize applies to the decoded size", null, async (h, o) =>
                {
                    byte[] big = Encode(new byte[50000], "gzip");
                    Check.True(big.Length < 10000, "compressed body is under the limit: " + big.Length);
                    Check.Equal(413, await Post(h, "/api/users", big, "gzip").ConfigureAwait(false), "status");
                    Check.Equal(201, await Post(h, "/api/users", Encode(new byte[9000], "gzip"), "gzip").ConfigureAwait(false), "decoded body under the limit");
                }, maxRequestBodySize: 10000),
                Gw(s, "ChunkedGzip", "A chunked gzip upload is decoded as it is forwarded", null, async (h, o) =>
                {
                    byte[] plain = Plain(300000);
                    Check.Equal(200, await PostChunked(h, Encode(plain, "gzip"), "gzip").ConfigureAwait(false), "status");
                    Check.True(plain.SequenceEqual(o.LastRequestBytes ?? Array.Empty<byte>()), "origin got the decoded body (" + (o.LastRequestBytes?.Length ?? 0) + " bytes)");
                    Check.False(HasHeader(o, "Content-Encoding"), "no Content-Encoding at the origin");
                }),
                Gw(s, "ChunkedBomb", "A chunked body that expands past the limit is answered with 413", p => p.MaxDecompressedRequestBytes = 1024 * 1024, async (h, o) =>
                {
                    // The body is decoded as it streams, so the gateway answers 413 and closes as soon as the decoded
                    // bytes pass the limit, without reading the rest; a client still writing sees the connection close
                    // (-1) instead of the status.
                    int status = await PostChunked(h, Encode(new byte[8 * 1024 * 1024], "gzip"), "gzip").ConfigureAwait(false);
                    Check.True(status == 413 || status == -1, "413, or closed before the whole body was written (got " + status + ")");
                    Check.True((o.LastRequestBytes?.Length ?? 0) <= 1024 * 1024, "the origin received at most the limit");
                }),
                Gw(s, "ChunkedMalformed", "A chunked body that is not valid gzip is answered with 400", null, async (h, o) =>
                {
                    // Decoded as it streams: the gateway answers 400 at the first bad bytes and closes, so a client still
                    // writing may see the connection close (-1) instead of the status.
                    int status = await PostChunked(h, Plain(20000), "gzip").ConfigureAwait(false);
                    Check.True(status == 400 || status == -1, "400, or closed before the whole body was written (got " + status + ")");
                })
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Request Decompression", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Gw(string suiteId, string caseId, string name, Action<CompressionPolicy>? mutate, Func<ProxyHarness, OriginHost, Task> body, int maxRequestBodySize = 0)
        {
            return V6IntKit.Case(suiteId, caseId, name, 1, V6IntKit.Single(ep =>
            {
                V6IntKit.Routes(ep, "POST", "/upload");
                ep.Compression = new CompressionPolicy { DecompressRequests = true };
                if (maxRequestBodySize > 0) ep.MaxRequestBodySize = maxRequestBodySize;
                mutate?.Invoke(ep.Compression);
            }), h => body(h, h.Origins[0]));
        }

        private static void Codings(string header, string label, params CompressionEncodingEnum[] expected)
        {
            Check.True(RequestDecompressor.TryParse(header, out List<CompressionEncodingEnum> c), label + ": parsed");
            Check.Equal(String.Join(",", expected), String.Join(",", c), label + ": codings");
        }

        private static byte[] Plain(int size)
        {
            StringBuilder sb = new StringBuilder(size + 64);
            int i = 0;
            while (sb.Length < size) sb.Append("line ").Append(i++).Append(": the quick brown fox jumps over the lazy dog\n");
            return Encoding.UTF8.GetBytes(sb.ToString(0, size));
        }

        private static byte[] Encode(byte[] data, string encoding)
        {
            using (MemoryStream output = new MemoryStream())
            {
                using (Stream c = encoding == "br" ? new BrotliStream(output, CompressionLevel.Fastest, true)
                    : encoding == "deflate" ? new ZLibStream(output, CompressionLevel.Fastest, true)
                    : new GZipStream(output, CompressionLevel.Fastest, true))
                {
                    c.Write(data, 0, data.Length);
                }
                return output.ToArray();
            }
        }

        private static Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> Chunks(byte[] data, int size)
        {
            int offset = 0;
            return _ =>
            {
                int n = Math.Min(size, data.Length - offset);
                byte[] chunk = data.AsSpan(offset, n).ToArray();
                offset += n;
                return Task.FromResult<(byte[]?, bool)>((chunk, offset >= data.Length));
            };
        }

        private static async Task<byte[]> Drain(Func<CancellationToken, Task<(byte[]? Data, bool IsFinal)>> read)
        {
            using (MemoryStream output = new MemoryStream())
            {
                while (true)
                {
                    (byte[]? data, bool isFinal) = await read(CancellationToken.None).ConfigureAwait(false);
                    if (data != null) output.Write(data, 0, data.Length);
                    if (isFinal || data == null) break;
                }
                return output.ToArray();
            }
        }

        private static async Task<int> Post(ProxyHarness h, string path, byte[] body, string contentEncoding)
        {
            using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
            using (ByteArrayContent content = new ByteArrayContent(body))
            {
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                content.Headers.TryAddWithoutValidation("Content-Encoding", contentEncoding);
                using (HttpResponseMessage resp = await http.PostAsync(h.Url(path), content).ConfigureAwait(false))
                {
                    return (int)resp.StatusCode;
                }
            }
        }

        private static async Task<int> PostChunked(ProxyHarness h, byte[] body, string contentEncoding)
        {
            using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
            using (StreamContent content = new StreamContent(new SlowStream(body, 4096)))
            {
                // No Content-Length: HttpClient sends the body chunked.
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                content.Headers.TryAddWithoutValidation("Content-Encoding", contentEncoding);
                try
                {
                    using (HttpResponseMessage resp = await http.PostAsync(h.Url("/upload"), content).ConfigureAwait(false))
                    {
                        return (int)resp.StatusCode;
                    }
                }
                catch (HttpRequestException)
                {
                    // The gateway answered and closed before the whole body was written.
                    return -1;
                }
            }
        }

        private static bool HasHeader(OriginHost o, string name)
        {
            return Header(o, name) != null;
        }

        private static string? Header(OriginHost o, string name)
        {
            IReadOnlyDictionary<string, string>? headers = o.LastRequestHeaders;
            if (headers == null) return null;
            foreach (KeyValuePair<string, string> kvp in headers)
                if (String.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase)) return kvp.Value;
            return null;
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// A read-only stream with no known length, returning at most a given number of bytes per read, so HttpClient
        /// sends it chunked.
        /// </summary>
        private sealed class SlowStream : Stream
        {
            private readonly byte[] _Data;
            private readonly int _Chunk;
            private int _Offset = 0;

            public SlowStream(byte[] data, int chunk)
            {
                _Data = data;
                _Chunk = chunk;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => _Offset; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = Math.Min(Math.Min(count, _Chunk), _Data.Length - _Offset);
                if (n <= 0) return 0;
                Buffer.BlockCopy(_Data, _Offset, buffer, offset, n);
                _Offset += n;
                Thread.Sleep(1);
                return n;
            }
        }

        #endregion
    }
}
