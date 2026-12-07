#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.IO.Compression;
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
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// Large request and response bodies (v6.0.1): bodies over <see cref="Constants.BufferedBodyLimit"/> are relayed as
    /// they arrive with their Content-Length, are limited by the idle timeout rather than the response timer, are not
    /// retried once streamed, and may exceed 2 GiB (<c>MaxRequestBodySize</c> is a <c>long</c>, 0 for no limit).
    /// </summary>
    public static class V6LargeBodySuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { DownloadSuite(), UploadSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V6Unit_LargeBodies";
        private const string DownloadSuiteId = "V6Int_LargeDownloads";
        private const string UploadSuiteId = "V6Int_LargeUploads";
        private const long MiB = 1048576;
        private const long FiveGiB = 5L * 1024 * 1024 * 1024;

        #endregion

        #region Unit-Suites

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "MaxRequestBodySizeLong", "MaxRequestBodySize holds values past 2 GiB, accepts 0 (no limit), and rejects negatives", () =>
                {
                    ApiEndpoint ep = new ApiEndpoint();
                    Check.Equal(536870912L, ep.MaxRequestBodySize, "default unchanged");
                    ep.MaxRequestBodySize = FiveGiB;
                    Check.Equal(FiveGiB, ep.MaxRequestBodySize, "5 GiB");
                    ep.MaxRequestBodySize = 0;
                    Check.Equal(0L, ep.MaxRequestBodySize, "no limit");
                    Check.Throws<ArgumentOutOfRangeException>(() => ep.MaxRequestBodySize = -1, "negative");

                    ApiEndpointConfig cfg = new ApiEndpointConfig("x") { MaxRequestBodySize = FiveGiB };
                    Check.Equal(FiveGiB, cfg.MaxRequestBodySize, "config 5 GiB");
                    cfg.MaxRequestBodySize = 0;
                    Check.Equal(0L, cfg.MaxRequestBodySize, "config no limit");
                    Check.Throws<ArgumentOutOfRangeException>(() => cfg.MaxRequestBodySize = -1, "config negative");
                }),
                PolicyTestKit.Case(s, "MaxRequestBodySizeJson", "A settings file value past 2 GiB round-trips through JSON", () =>
                {
                    ApiEndpoint ep = JsonSerializer.Deserialize<ApiEndpoint>("{\"Identifier\":\"e\",\"MaxRequestBodySize\":5368709120}")!;
                    Check.Equal(FiveGiB, ep.MaxRequestBodySize, "read");
                    Check.Contains(JsonSerializer.Serialize(ep), "\"MaxRequestBodySize\":5368709120", "written");
                    ApiEndpoint none = JsonSerializer.Deserialize<ApiEndpoint>("{\"Identifier\":\"e\",\"MaxRequestBodySize\":0}")!;
                    Check.Equal(0L, none.MaxRequestBodySize, "0 accepted");
                }),
                PolicyTestKit.AsyncCase(s, "MaxRequestBodySizePersisted", "The database stores and reads back a limit past 2 GiB, and 0", async () =>
                {
                    TempDatabase db = await TempDatabase.CreateAsync().ConfigureAwait(false);
                    try
                    {
                        await db.Client.ApiEndpoints.CreateAsync(new ApiEndpointConfig("big") { MaxRequestBodySize = FiveGiB }).ConfigureAwait(false);
                        ApiEndpointConfig? read = await db.Client.ApiEndpoints.GetByIdentifierAsync("big").ConfigureAwait(false);
                        Check.Equal(FiveGiB, read!.MaxRequestBodySize, "5 GiB read back");
                        read.MaxRequestBodySize = 0;
                        await db.Client.ApiEndpoints.UpdateAsync(read).ConfigureAwait(false);
                        ApiEndpointConfig? updated = await db.Client.ApiEndpoints.GetByIdentifierAsync("big").ConfigureAwait(false);
                        Check.Equal(0L, updated!.MaxRequestBodySize, "0 read back");
                    }
                    finally
                    {
                        await db.DisposeAsync().ConfigureAwait(false);
                    }
                }),
                PolicyTestKit.AsyncCase(s, "RelayExactLength", "The relay stream reads exactly the declared length and reports it as its length", async () =>
                {
                    byte[] data = new byte[150];
                    LargeBodyOrigin.FillPattern(data, data.Length, 0);
                    using KnownLengthRelayStream relay = new KnownLengthRelayStream(new MemoryStream(data), 100, null, 0, CancellationToken.None);
                    Check.True(relay.CanSeek, "reports seekable");
                    Check.Equal(100L, relay.Length, "length");
                    MemoryStream copy = new MemoryStream();
                    byte[] buffer = new byte[64];
                    int read;
                    while ((read = await relay.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0) copy.Write(buffer, 0, read);
                    Check.Equal(100L, copy.Length, "bytes read");
                    Check.Equal(100L, relay.BytesRead, "counted");
                    Check.Equal(100L, relay.Position, "position");
                    Check.True(copy.ToArray().AsSpan().SequenceEqual(data.AsSpan(0, 100)), "bytes identical");
                    Check.True(relay.OriginFailure == null, "no failure");
                    Check.Throws<NotSupportedException>(() => relay.Seek(0, SeekOrigin.Begin), "no seeking");
                }),
                PolicyTestKit.AsyncCase(s, "RelayEarlyEnd", "An origin body shorter than declared is an error, recorded as the origin's", async () =>
                {
                    using KnownLengthRelayStream relay = new KnownLengthRelayStream(new MemoryStream(new byte[40]), 100, null, 0, CancellationToken.None);
                    byte[] buffer = new byte[64];
                    bool threw = false;
                    try
                    {
                        while (await relay.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false) > 0) { }
                    }
                    catch (IOException)
                    {
                        threw = true;
                    }
                    Check.True(threw, "IOException");
                    Check.True(relay.OriginFailure is IOException, "origin failure recorded");
                    Check.Equal(40L, relay.BytesRead, "bytes before the end");
                }),
                PolicyTestKit.AsyncCase(s, "RelayIdleTimeout", "A silent origin is cut off by the idle timeout, recorded as the origin's failure", async () =>
                {
                    using SilentConnection silent = await SilentConnection.OpenAsync().ConfigureAwait(false);
                    using CancellationTokenSource client = new CancellationTokenSource();
                    using CancellationTokenSource idle = CancellationTokenSource.CreateLinkedTokenSource(client.Token);
                    using KnownLengthRelayStream relay = new KnownLengthRelayStream(silent.Stream, 100, idle, 300, client.Token);
                    Stopwatch sw = Stopwatch.StartNew();
                    bool cancelled = false;
                    try
                    {
                        await relay.ReadAsync(new byte[10], 0, 10).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        cancelled = true;
                    }
                    Check.True(cancelled, "cancelled");
                    Check.True(sw.ElapsedMilliseconds < 3000, "near the idle timeout (" + sw.ElapsedMilliseconds + " ms)");
                    Check.True(relay.OriginFailure != null, "recorded as the origin's failure");
                }),
                PolicyTestKit.AsyncCase(s, "RelayClientGone", "A client that goes away cancels the read without blaming the origin", async () =>
                {
                    using SilentConnection silent = await SilentConnection.OpenAsync().ConfigureAwait(false);
                    using CancellationTokenSource client = new CancellationTokenSource();
                    using KnownLengthRelayStream relay = new KnownLengthRelayStream(silent.Stream, 100, null, 0, client.Token);
                    client.CancelAfter(200);
                    bool cancelled = false;
                    try
                    {
                        await relay.ReadAsync(new byte[10], 0, 10).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        cancelled = true;
                    }
                    Check.True(cancelled, "cancelled");
                    Check.True(relay.OriginFailure == null, "not the origin's failure");
                }),
                PolicyTestKit.AsyncCase(s, "ClientBodyKnownLength", "A streamed body with a declared length sends it as Content-Length and reports start and completion", async () =>
                {
                    int chunk = 0;
                    int started = 0;
                    int completed = 0;
                    ClientBodyContent content = new ClientBodyContent(_ =>
                    {
                        chunk++;
                        return Task.FromResult<(byte[]?, bool)>((new byte[10], chunk == 3));
                    }, 0, 30);
                    content.OnStarted = () => started++;
                    content.OnCompleted = () => completed++;
                    Check.Equal((long?)30, content.Headers.ContentLength, "Content-Length");
                    Check.False(content.Completed, "not completed yet");
                    MemoryStream sink = new MemoryStream();
                    await content.CopyToAsync(sink).ConfigureAwait(false);
                    Check.Equal(30L, sink.Length, "bytes");
                    Check.Equal(1, started, "started once");
                    Check.Equal(1, completed, "completed once");
                    Check.True(content.Completed, "completed");

                    ClientBodyContent unknown = new ClientBodyContent(_ => Task.FromResult<(byte[]?, bool)>((null, true)));
                    Check.True(unknown.Headers.ContentLength == null, "no Content-Length when unknown");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6.0.1 Large bodies (unit)", cases: cases);
        }

        #endregion

        #region Integration-Suites

        private static TestSuiteDescriptor DownloadSuite()
        {
            string s = DownloadSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Big(s, "KeepsContentLength", "An 8 MiB response keeps its Content-Length and every byte", 1, null, async (h, o) =>
                {
                    using HttpClient http = Client();
                    using HttpResponseMessage resp = await http.GetAsync(h.Url("/sized/" + 8 * MiB), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal((long?)(8 * MiB), resp.Content.Headers.ContentLength, "Content-Length");
                    Check.False(resp.Headers.TransferEncodingChunked == true, "not chunked");
                    Check.True(resp.Headers.Contains("x-sb-origin-id"), "gateway headers added");
                    await ReadPatternAsync(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false), 8 * MiB).ConfigureAwait(false);
                }),
                Big(s, "StreamsBeforeOriginFinishes", "The first bytes of a large response reach the client while the origin still holds the rest", 1, null, async (h, o) =>
                {
                    // The origin holds its second half until released (or 15 s), so headers and the first bytes
                    // arriving well before that show the response is relayed as it arrives.
                    using HttpClient http = Client();
                    Stopwatch sw = Stopwatch.StartNew();
                    using HttpResponseMessage resp = await http.GetAsync(h.Url("/gated/" + 8 * MiB), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    Check.Equal((long?)(8 * MiB), resp.Content.Headers.ContentLength, "Content-Length");
                    PatternReader reader = new PatternReader(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false));
                    using (CancellationTokenSource cts = new CancellationTokenSource(10000))
                        await reader.ReadAtLeastAsync(2 * MiB, cts.Token).ConfigureAwait(false);
                    Check.True(reader.Position >= 2 * MiB, "2 MiB arrived (got " + reader.Position + ")");
                    Check.True(sw.ElapsedMilliseconds < 8000, "before the origin sent its second half (" + sw.ElapsedMilliseconds + " ms)");

                    o[0].ReleaseGate();
                    using (CancellationTokenSource cts = new CancellationTokenSource(20000))
                        await reader.ReadToEndAsync(cts.Token).ConfigureAwait(false);
                    Check.Equal(8 * MiB, reader.Position, "every byte");
                }),
                Big(s, "OutlastsTimeoutMs", "A large response that takes longer than TimeoutMs to arrive completes (TimeoutMs covers the headers only)", 1, ep => ep.TimeoutMs = 1000, async (h, o) =>
                {
                    using HttpClient http = Client();
                    Stopwatch sw = Stopwatch.StartNew();
                    using HttpResponseMessage resp = await http.GetAsync(h.Url("/paced/" + 4 * MiB + "/6/400"), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    await ReadPatternAsync(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false), 4 * MiB).ConfigureAwait(false);
                    Check.True(sw.ElapsedMilliseconds > 1500, "took longer than TimeoutMs (" + sw.ElapsedMilliseconds + " ms)");
                }),
                Big(s, "IdleTimeout", "An origin that stops mid-body is cut off by the idle timeout and the client sees a truncated response", 1, ep => ep.Timeouts.IdleTimeoutMs = 500, async (h, o) =>
                {
                    (long got, bool failed, long ms) = await DownloadExpectingFailureAsync(h.Url("/stalled/" + 4 * MiB)).ConfigureAwait(false);
                    Check.True(failed, "the client saw the response fail");
                    Check.True(got < 4 * MiB, "truncated (" + got + " bytes)");
                    Check.True(ms < 4000, "cut off before the origin's 5 s stall ended (" + ms + " ms)");
                }),
                Big(s, "OriginEndsEarly", "An origin that closes before its declared length closes the client connection instead of leaving it waiting", 1, null, async (h, o) =>
                {
                    (long got, bool failed, long ms) = await DownloadExpectingFailureAsync(h.Url("/truncated/" + 4 * MiB)).ConfigureAwait(false);
                    Check.True(failed, "the client saw the response fail");
                    Check.True(got < 4 * MiB, "truncated (" + got + " bytes)");
                    Check.True(ms < 10000, "did not hang (" + ms + " ms)");
                }),
                Big(s, "LargeErrorStillRetried", "A retryable 503 with a large body is still retried on another origin", 2, ep => ep.MaxRetries = 1, async (h, o) =>
                {
                    using HttpClient http = Client();
                    using HttpResponseMessage resp = await http.GetAsync(h.Url("/sized/1000")).ConfigureAwait(false);
                    Check.Equal(200, (int)resp.StatusCode, "answered by the second origin");
                    Check.Equal("o2", String.Join(",", resp.Headers.GetValues("X-Origin")), "second origin");
                    Check.Equal(1, o[0].RequestCount, "first origin tried");
                }, factory: i => i == 0 ? new LargeBodyOrigin("o1", 503, (int)(2 * MiB)) : new LargeBodyOrigin("o2")),
                Big(s, "Compressed", "A large compressible response is compressed as it is relayed", 1, ep => ep.Compression.Enabled = true, async (h, o) =>
                {
                    using HttpClient http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None }) { Timeout = TimeSpan.FromSeconds(60) };
                    using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, h.Url("/text/" + 4 * MiB));
                    req.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
                    using HttpResponseMessage resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    Check.Equal("gzip", String.Join(",", resp.Content.Headers.ContentEncoding), "gzip");
                    using GZipStream gz = new GZipStream(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false), CompressionMode.Decompress);
                    byte[] buffer = new byte[65536];
                    long position = 0;
                    int read;
                    while ((read = await gz.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                    {
                        for (int i = 0; i < read; i++)
                        {
                            if (buffer[i] != LargeBodyOrigin.TextByte(position + i)) throw new InvalidOperationException("mismatch at " + (position + i));
                        }
                        position += read;
                    }
                    Check.Equal(4 * MiB, position, "decompressed length");
                }),
                Big(s, "CacheUpToMaxEntryBytes", "A response over 1 MiB but within Cache.MaxEntryBytes is still cached", 1, ep =>
                {
                    ep.Cache.Enabled = true;
                    ep.Cache.MaxEntryBytes = (int)(4 * MiB);
                }, async (h, o) =>
                {
                    using HttpClient http = Client();
                    for (int i = 0; i < 2; i++)
                    {
                        using HttpResponseMessage resp = await http.GetAsync(h.Url("/cacheable/" + 2 * MiB)).ConfigureAwait(false);
                        Check.Equal(200, (int)resp.StatusCode, "status " + i);
                        Check.Equal(i == 0 ? "MISS" : "HIT", String.Join(",", resp.Headers.GetValues(Constants.CacheStatusHeader)), "cache status " + i);
                        await ReadPatternAsync(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false), 2 * MiB).ConfigureAwait(false);
                    }
                    Check.Equal(1, o[0].RequestCount, "origin called once");
                }),
                Big(s, "Http2KeepsContentLength", "Over HTTP/2, a large response keeps its Content-Length and streams before the origin finishes", 1, null, async (h, o) =>
                {
                    using HttpClient http = Http2Client();
                    Stopwatch sw = Stopwatch.StartNew();
                    using HttpResponseMessage resp = await http.GetAsync(h.Url("/gated/" + 8 * MiB), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                    Check.Equal((long?)(8 * MiB), resp.Content.Headers.ContentLength, "Content-Length");
                    PatternReader reader = new PatternReader(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false));
                    using (CancellationTokenSource cts = new CancellationTokenSource(10000))
                        await reader.ReadAtLeastAsync(2 * MiB, cts.Token).ConfigureAwait(false);
                    Check.True(sw.ElapsedMilliseconds < 8000, "2 MiB before the origin sent its second half (" + sw.ElapsedMilliseconds + " ms)");
                    o[0].ReleaseGate();
                    using (CancellationTokenSource cts = new CancellationTokenSource(20000))
                        await reader.ReadToEndAsync(cts.Token).ConfigureAwait(false);
                    Check.Equal(8 * MiB, reader.Position, "every byte");
                }, h2c: true),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6.0.1 Large downloads (integration)", cases: cases);
        }

        private static TestSuiteDescriptor UploadSuite()
        {
            string s = UploadSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Big(s, "ContentLengthStreams", "A large Content-Length upload reaches the origin while the client is still sending, with the same Content-Length", 1, null, async (h, o) =>
                {
                    using RawClient c = await RawClient.ConnectAsync(h.ProxyPort).ConfigureAwait(false);
                    await c.WriteHeadAsync("PUT /upload/a HTTP/1.1\r\nHost: localhost\r\nContent-Type: application/octet-stream\r\nContent-Length: " + 8 * MiB + "\r\n\r\n").ConfigureAwait(false);
                    await c.WritePatternAsync(0, 4 * MiB).ConfigureAwait(false);
                    await WaitUntilAsync(() => o[0].UploadBytesReceived >= MiB, 10000, "the origin received bytes before the upload finished").ConfigureAwait(false);
                    await c.WritePatternAsync(4 * MiB, 4 * MiB).ConfigureAwait(false);
                    RawResponse r = await c.ReadResponseAsync(20000).ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal("received " + 8 * MiB + " ok", r.Body, "origin body");
                    Check.Equal((8 * MiB).ToString(CultureInfo.InvariantCulture), o[0].LastUploadContentLength, "Content-Length kept");
                    Check.False(o[0].LastUploadChunked, "not re-framed as chunked");
                }),
                Big(s, "ChunkedStreams", "A chunked upload reaches the origin while the client is still sending", 1, null, async (h, o) =>
                {
                    using RawClient c = await RawClient.ConnectAsync(h.ProxyPort).ConfigureAwait(false);
                    await c.WriteHeadAsync("PUT /upload/b HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked\r\n\r\n").ConfigureAwait(false);
                    await c.WriteChunkedPatternAsync(0, 2 * MiB).ConfigureAwait(false);
                    await WaitUntilAsync(() => o[0].UploadBytesReceived >= MiB, 10000, "the origin received bytes before the upload finished").ConfigureAwait(false);
                    await c.WriteChunkedPatternAsync(2 * MiB, 2 * MiB).ConfigureAwait(false);
                    await c.WriteHeadAsync("0\r\n\r\n").ConfigureAwait(false);
                    RawResponse r = await c.ReadResponseAsync(20000).ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal("received " + 4 * MiB + " ok", r.Body, "origin body");
                }),
                Big(s, "ChunkedOverLimit", "A chunked upload past MaxRequestBodySize is stopped at the limit: no more than the limit reaches the origin, which never gets a complete body", 1, ep => ep.MaxRequestBodySize = MiB, async (h, o) =>
                {
                    using RawClient c = await RawClient.ConnectAsync(h.ProxyPort).ConfigureAwait(false);
                    await c.WriteHeadAsync("PUT /upload/k HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked\r\n\r\n").ConfigureAwait(false);
                    try
                    {
                        await c.WriteChunkedPatternAsync(0, 4 * MiB).ConfigureAwait(false);
                        await c.WriteHeadAsync("0\r\n\r\n").ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        // The gateway answered and closed while the client was still sending.
                    }
                    RawResponse r = await c.ReadResponseAsync(10000).ConfigureAwait(false);
                    Check.True(r.Status == 413 || r.Status == 0, "413, or closed (got " + r.Status + ")");
                    await Task.Delay(500).ConfigureAwait(false);
                    Check.True(o[0].UploadBytesReceived <= MiB, "no more than the limit reached the origin (" + o[0].UploadBytesReceived + " bytes)");
                    Check.Equal(0, o[0].CompletedUploads, "the origin never got a complete body");
                }),
                Big(s, "OutlastsTimeoutMs", "A large upload that takes longer than TimeoutMs completes", 1, ep => ep.TimeoutMs = 1000, async (h, o) =>
                {
                    using RawClient c = await RawClient.ConnectAsync(h.ProxyPort).ConfigureAwait(false);
                    long size = 4 * MiB;
                    await c.WriteHeadAsync("PUT /upload/c HTTP/1.1\r\nHost: localhost\r\nContent-Length: " + size + "\r\n\r\n").ConfigureAwait(false);
                    Stopwatch sw = Stopwatch.StartNew();
                    for (int i = 0; i < 8; i++)
                    {
                        if (i > 0) await Task.Delay(300).ConfigureAwait(false);
                        await c.WritePatternAsync(i * size / 8, size / 8).ConfigureAwait(false);
                    }
                    RawResponse r = await c.ReadResponseAsync(20000).ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal("received " + size + " ok", r.Body, "origin body");
                    Check.True(sw.ElapsedMilliseconds > 1500, "took longer than TimeoutMs (" + sw.ElapsedMilliseconds + " ms)");
                }),
                Big(s, "IdleTimeout", "A client that stops mid-upload is cut off by the idle timeout", 1, ep => ep.Timeouts.IdleTimeoutMs = 500, async (h, o) =>
                {
                    using RawClient c = await RawClient.ConnectAsync(h.ProxyPort).ConfigureAwait(false);
                    await c.WriteHeadAsync("PUT /upload/d HTTP/1.1\r\nHost: localhost\r\nContent-Length: " + 4 * MiB + "\r\n\r\n").ConfigureAwait(false);
                    await c.WritePatternAsync(0, 2 * MiB).ConfigureAwait(false);
                    Stopwatch sw = Stopwatch.StartNew();
                    RawResponse r = await c.ReadResponseAsync(8000).ConfigureAwait(false);
                    Check.True(r.Status != 200, "not a success (status " + r.Status + ")");
                    Check.True(sw.ElapsedMilliseconds < 6000, "ended near the idle timeout (" + sw.ElapsedMilliseconds + " ms)");
                    Check.True(o[0].UploadBytesReceived < 4 * MiB, "the origin did not get a whole body");
                }),
                Big(s, "NoLimitPast2GiB", "With MaxRequestBodySize 0, a 5 GiB upload is accepted and streamed with its Content-Length", 1, ep => ep.MaxRequestBodySize = 0, async (h, o) =>
                {
                    using RawClient c = await RawClient.ConnectAsync(h.ProxyPort).ConfigureAwait(false);
                    await c.WriteHeadAsync("PUT /upload/e HTTP/1.1\r\nHost: localhost\r\nContent-Length: " + FiveGiB + "\r\n\r\n").ConfigureAwait(false);
                    await c.WritePatternAsync(0, 8 * MiB).ConfigureAwait(false);
                    await WaitUntilAsync(() => o[0].UploadBytesReceived >= 4 * MiB, 10000, "the origin is receiving the body").ConfigureAwait(false);
                    Check.Equal(FiveGiB.ToString(CultureInfo.InvariantCulture), o[0].LastUploadContentLength, "the origin got the 5 GiB Content-Length");
                }),
                Big(s, "LimitPast2GiB", "A limit past 2 GiB is enforced from the declared Content-Length before any body is read", 1, ep => ep.MaxRequestBodySize = 4L * 1024 * 1024 * 1024, async (h, o) =>
                {
                    using RawClient c = await RawClient.ConnectAsync(h.ProxyPort).ConfigureAwait(false);
                    await c.WriteHeadAsync("PUT /upload/f HTTP/1.1\r\nHost: localhost\r\nContent-Length: " + FiveGiB + "\r\n\r\n").ConfigureAwait(false);
                    RawResponse r = await c.ReadResponseAsync(10000).ConfigureAwait(false);
                    Check.Equal(413, r.Status, "413");
                    Check.Equal(0, o[0].RequestCount, "the origin was not called");
                }),
                Big(s, "StreamedNotRetried", "A streamed upload that failed after its body was sent is not retried on another origin", 2, ep => ep.MaxRetries = 1, async (h, o) =>
                {
                    using RawClient c = await RawClient.ConnectAsync(h.ProxyPort).ConfigureAwait(false);
                    await c.WriteHeadAsync("PUT /upload/g HTTP/1.1\r\nHost: localhost\r\nContent-Length: " + 4 * MiB + "\r\n\r\n").ConfigureAwait(false);
                    await c.WritePatternAsync(0, 4 * MiB).ConfigureAwait(false);
                    RawResponse r = await c.ReadResponseAsync(20000).ConfigureAwait(false);
                    Check.Equal(503, r.Status, "the first origin's answer is relayed");
                    Check.Equal(1, o[0].RequestCount, "first origin called");
                    Check.Equal(0, o[1].RequestCount, "second origin not called");
                }, factory: i => i == 0 ? new LargeBodyOrigin("o1", 503) : new LargeBodyOrigin("o2")),
                Big(s, "SmallStillRetried", "A small upload is still held in memory and retried on another origin", 2, ep => ep.MaxRetries = 1, async (h, o) =>
                {
                    using RawClient c = await RawClient.ConnectAsync(h.ProxyPort).ConfigureAwait(false);
                    await c.WriteHeadAsync("PUT /upload/h HTTP/1.1\r\nHost: localhost\r\nContent-Length: 1000\r\n\r\n").ConfigureAwait(false);
                    await c.WritePatternAsync(0, 1000).ConfigureAwait(false);
                    RawResponse r = await c.ReadResponseAsync(20000).ConfigureAwait(false);
                    Check.Equal(200, r.Status, "answered by the second origin");
                    Check.Equal("received 1000 ok", r.Body, "whole body");
                    Check.Equal(1, o[0].RequestCount, "first origin tried");
                }, factory: i => i == 0 ? new LargeBodyOrigin("o1", 503) : new LargeBodyOrigin("o2")),
                Big(s, "DecompressedStreamed", "A large compressed upload is decoded as it is relayed", 1, ep => ep.Compression.DecompressRequests = true, async (h, o) =>
                {
                    MemoryStream compressed = new MemoryStream();
                    using (GZipStream gz = new GZipStream(compressed, CompressionLevel.Fastest, true))
                    {
                        byte[] buffer = new byte[65536];
                        for (long p = 0; p < 4 * MiB; p += buffer.Length)
                        {
                            LargeBodyOrigin.FillPattern(buffer, buffer.Length, p);
                            gz.Write(buffer, 0, buffer.Length);
                        }
                    }
                    byte[] payload = compressed.ToArray();
                    Check.True(payload.Length > Constants.BufferedBodyLimit, "compressed body is over the buffered limit (" + payload.Length + ")");

                    using RawClient c = await RawClient.ConnectAsync(h.ProxyPort).ConfigureAwait(false);
                    await c.WriteHeadAsync("PUT /upload/i HTTP/1.1\r\nHost: localhost\r\nContent-Encoding: gzip\r\nContent-Length: " + payload.Length + "\r\n\r\n").ConfigureAwait(false);
                    await c.WriteBytesAsync(payload).ConfigureAwait(false);
                    RawResponse r = await c.ReadResponseAsync(20000).ConfigureAwait(false);
                    Check.Equal(200, r.Status, "status");
                    Check.Equal("received " + 4 * MiB + " ok", r.Body, "decoded body");
                    Check.True(o[0].LastUploadContentEncoding == null, "Content-Encoding not forwarded");
                }),
                Big(s, "Http2Streams", "Over HTTP/2, a large upload reaches the origin while the client is still sending, with the same Content-Length", 1, null, async (h, o) =>
                {
                    using HttpClient http = Http2Client();
                    GatedContent content = new GatedContent(8 * MiB, () => WaitUntilAsync(() => o[0].UploadBytesReceived >= MiB, 10000, "the origin received bytes before the upload finished"));
                    using HttpResponseMessage resp = await http.PutAsync(h.Url("/upload/j"), content).ConfigureAwait(false);
                    Check.Equal(HttpVersion.Version20, resp.Version, "HTTP/2");
                    Check.Equal(200, (int)resp.StatusCode, "status");
                    Check.Equal("received " + 8 * MiB + " ok", await resp.Content.ReadAsStringAsync().ConfigureAwait(false), "origin body");
                    Check.Equal((8 * MiB).ToString(CultureInfo.InvariantCulture), o[0].LastUploadContentLength, "Content-Length kept");
                }, h2c: true),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6.0.1 Large uploads (integration)", cases: cases);
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor Big(
            string suiteId,
            string caseId,
            string name,
            int origins,
            Action<ApiEndpoint>? mutate,
            Func<ProxyHarness, List<LargeBodyOrigin>, Task> body,
            Func<int, LargeBodyOrigin>? factory = null,
            bool h2c = false)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    List<LargeBodyOrigin> list = new List<LargeBodyOrigin>();
                    ProxyHarness? harness = null;
                    try
                    {
                        for (int i = 0; i < origins; i++) list.Add(factory != null ? factory(i) : new LargeBodyOrigin("o" + (i + 1)));
                        harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                        {
                            if (h2c)
                            {
                                settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                                settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                            }
                            ApiEndpoint ep = V6IntKit.Endpoint("big", list[0].Name, "/{*rest}");
                            V6IntKit.Routes(ep, "PUT", "/{*rest}");
                            V6IntKit.Routes(ep, "POST", "/{*rest}");
                            List<OriginBinding> bindings = new List<OriginBinding>();
                            for (int i = 0; i < list.Count; i++) bindings.Add(new OriginBinding(list[i].Name) { Priority = i });
                            ep.OriginServerEntries = bindings;
                            mutate?.Invoke(ep);
                            settings.Endpoints.Clear();
                            settings.Endpoints.Add(ep);
                            foreach (LargeBodyOrigin origin in list)
                            {
                                settings.Origins.Add(new OriginServer
                                {
                                    Identifier = origin.Name,
                                    Name = origin.Name,
                                    Hostname = "127.0.0.1",
                                    Port = origin.Port,
                                    Ssl = false,
                                    HealthCheckIntervalMs = 60000,
                                    UnhealthyThreshold = 2,
                                    HealthyThreshold = 1,
                                    MaxParallelRequests = 100,
                                    RateLimitRequestsThreshold = 1000
                                });
                            }
                        });
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        await body(harness, list).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness?.Dispose();
                        foreach (LargeBodyOrigin o in list) o.Dispose();
                    }
                });
        }

        private static HttpClient Client()
        {
            return new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        }

        private static HttpClient Http2Client()
        {
            return new HttpClient
            {
                DefaultRequestVersion = HttpVersion.Version20,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
                Timeout = TimeSpan.FromSeconds(60)
            };
        }

        private static async Task ReadPatternAsync(Stream body, long expected)
        {
            PatternReader reader = new PatternReader(body);
            using CancellationTokenSource cts = new CancellationTokenSource(30000);
            await reader.ReadToEndAsync(cts.Token).ConfigureAwait(false);
            Check.Equal(expected, reader.Position, "length");
        }

        private static async Task<(long Got, bool Failed, long Ms)> DownloadExpectingFailureAsync(string url)
        {
            using HttpClient http = Client();
            Stopwatch sw = Stopwatch.StartNew();
            long got = 0;
            bool failed = false;
            try
            {
                using HttpResponseMessage resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                if (resp.StatusCode != HttpStatusCode.OK)
                {
                    failed = true;
                }
                else
                {
                    Stream body = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    byte[] buffer = new byte[65536];
                    using CancellationTokenSource cts = new CancellationTokenSource(15000);
                    int read;
                    while ((read = await body.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false)) > 0) got += read;
                }
            }
            catch (HttpRequestException)
            {
                failed = true;
            }
            catch (IOException)
            {
                failed = true;
            }
            return (got, failed, sw.ElapsedMilliseconds);
        }

        private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs, string what)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting: " + what);
                await Task.Delay(20).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Reads a body and checks it against the origin's pattern as it goes.
        /// </summary>
        private sealed class PatternReader
        {
            public long Position { get; private set; }

            private readonly Stream _Body;
            private readonly byte[] _Buffer = new byte[65536];
            private bool _Ended;

            public PatternReader(Stream body)
            {
                _Body = body;
            }

            public async Task ReadAtLeastAsync(long count, CancellationToken token)
            {
                while (Position < count && !_Ended) await ReadOnceAsync(token).ConfigureAwait(false);
            }

            public async Task ReadToEndAsync(CancellationToken token)
            {
                while (!_Ended) await ReadOnceAsync(token).ConfigureAwait(false);
            }

            private async Task ReadOnceAsync(CancellationToken token)
            {
                int read = await _Body.ReadAsync(_Buffer, 0, _Buffer.Length, token).ConfigureAwait(false);
                if (read <= 0)
                {
                    _Ended = true;
                    return;
                }
                for (int i = 0; i < read; i++)
                {
                    if (_Buffer[i] != LargeBodyOrigin.PatternByte(Position + i))
                        throw new InvalidOperationException("Body mismatch at byte " + (Position + i));
                }
                Position += read;
            }
        }

        /// <summary>
        /// Request content of known length that writes its first half, waits, then writes the rest.
        /// </summary>
        private sealed class GatedContent : HttpContent
        {
            private readonly long _Length;
            private readonly Func<Task> _Midpoint;

            public GatedContent(long length, Func<Task> midpoint)
            {
                _Length = length;
                _Midpoint = midpoint;
                Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            }

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                await WriteAsync(stream, 0, _Length / 2).ConfigureAwait(false);
                await _Midpoint().ConfigureAwait(false);
                await WriteAsync(stream, _Length / 2, _Length - _Length / 2).ConfigureAwait(false);
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _Length;
                return true;
            }

            private static async Task WriteAsync(Stream stream, long offset, long count)
            {
                byte[] buffer = new byte[65536];
                long written = 0;
                while (written < count)
                {
                    int len = (int)Math.Min(buffer.Length, count - written);
                    LargeBodyOrigin.FillPattern(buffer, len, offset + written);
                    await stream.WriteAsync(buffer, 0, len).ConfigureAwait(false);
                    written += len;
                }
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }

        private sealed class RawResponse
        {
            public int Status { get; set; }

            public string Body { get; set; } = "";
        }

        /// <summary>
        /// An HTTP/1.1 client on a raw socket, so a test controls when each part of the request is sent.
        /// </summary>
        private sealed class RawClient : IDisposable
        {
            private readonly TcpClient _Client;
            private readonly NetworkStream _Stream;

            private RawClient(TcpClient client)
            {
                _Client = client;
                _Stream = client.GetStream();
            }

            public static async Task<RawClient> ConnectAsync(int port)
            {
                TcpClient client = new TcpClient { NoDelay = true };
                await client.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
                return new RawClient(client);
            }

            public async Task WriteHeadAsync(string text)
            {
                await WriteBytesAsync(Encoding.ASCII.GetBytes(text)).ConfigureAwait(false);
            }

            public async Task WriteBytesAsync(byte[] data)
            {
                await _Stream.WriteAsync(data, 0, data.Length).ConfigureAwait(false);
                await _Stream.FlushAsync().ConfigureAwait(false);
            }

            public async Task WritePatternAsync(long offset, long count)
            {
                byte[] buffer = new byte[65536];
                long written = 0;
                while (written < count)
                {
                    int len = (int)Math.Min(buffer.Length, count - written);
                    LargeBodyOrigin.FillPattern(buffer, len, offset + written);
                    await _Stream.WriteAsync(buffer, 0, len).ConfigureAwait(false);
                    written += len;
                }
                await _Stream.FlushAsync().ConfigureAwait(false);
            }

            public async Task WriteChunkedPatternAsync(long offset, long count)
            {
                byte[] buffer = new byte[65536];
                long written = 0;
                while (written < count)
                {
                    int len = (int)Math.Min(buffer.Length, count - written);
                    LargeBodyOrigin.FillPattern(buffer, len, offset + written);
                    await WriteHeadAsync(len.ToString("x", CultureInfo.InvariantCulture) + "\r\n").ConfigureAwait(false);
                    await _Stream.WriteAsync(buffer, 0, len).ConfigureAwait(false);
                    await WriteHeadAsync("\r\n").ConfigureAwait(false);
                    written += len;
                }
            }

            /// <summary>
            /// Read one response (Content-Length or close-delimited); status 0 when the connection closed first.
            /// </summary>
            public async Task<RawResponse> ReadResponseAsync(int timeoutMs)
            {
                RawResponse response = new RawResponse();
                using CancellationTokenSource cts = new CancellationTokenSource(timeoutMs);
                MemoryStream all = new MemoryStream();
                byte[] buffer = new byte[65536];
                int headEnd = -1;
                long contentLength = -1;
                try
                {
                    while (true)
                    {
                        int read = await _Stream.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false);
                        if (read <= 0) break;
                        all.Write(buffer, 0, read);
                        byte[] bytes = all.GetBuffer();
                        if (headEnd < 0)
                        {
                            string text = Encoding.ASCII.GetString(bytes, 0, (int)all.Length);
                            int idx = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                            if (idx < 0) continue;
                            headEnd = idx + 4;
                            string[] lines = text.Substring(0, idx).Split("\r\n");
                            string[] statusLine = lines[0].Split(' ');
                            response.Status = Int32.Parse(statusLine[1], CultureInfo.InvariantCulture);
                            foreach (string line in lines)
                            {
                                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                    contentLength = Int64.Parse(line.Substring(15).Trim(), CultureInfo.InvariantCulture);
                            }
                        }
                        if (contentLength >= 0 && all.Length - headEnd >= contentLength) break;
                    }
                }
                catch (IOException)
                {
                    // Connection reset.
                }
                catch (OperationCanceledException)
                {
                    // Timed out: report what arrived.
                }

                if (headEnd >= 0)
                {
                    long bodyLength = all.Length - headEnd;
                    if (contentLength >= 0) bodyLength = Math.Min(bodyLength, contentLength);
                    response.Body = Encoding.UTF8.GetString(all.GetBuffer(), headEnd, (int)bodyLength);
                }
                return response;
            }

            public void Dispose()
            {
                _Client.Dispose();
            }
        }

        /// <summary>
        /// A connected loopback socket whose peer never writes, for reads that must wait.
        /// </summary>
        private sealed class SilentConnection : IDisposable
        {
            public NetworkStream Stream { get; }

            private readonly TcpListener _Listener;
            private readonly TcpClient _Client;
            private readonly TcpClient _Peer;

            private SilentConnection(TcpListener listener, TcpClient client, TcpClient peer)
            {
                _Listener = listener;
                _Client = client;
                _Peer = peer;
                Stream = client.GetStream();
            }

            public static async Task<SilentConnection> OpenAsync()
            {
                TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                TcpClient client = new TcpClient();
                Task<TcpClient> accept = listener.AcceptTcpClientAsync();
                await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port).ConfigureAwait(false);
                TcpClient peer = await accept.ConfigureAwait(false);
                return new SilentConnection(listener, client, peer);
            }

            public void Dispose()
            {
                _Client.Dispose();
                _Peer.Dispose();
                _Listener.Stop();
            }
        }

        #endregion
    }
}
