#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    using HttpMethod = System.Net.Http.HttpMethod;

    /// <summary>
    /// 7.6.1: an origin that answers before it has read the request body (<c>401</c>, <c>404</c>, <c>413</c>) has its answer
    /// relayed, whether it then closes the connection or leaves it open; it is not an origin failure and is not retried. An
    /// origin that closes without an answer still is.
    /// </summary>
    public static class V761EarlyResponseSuites
    {
        #region Public-Members

        /// <summary>
        /// Network-free suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { Connection() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { Relay(), Accounting() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V761Unit_EarlyResponseStream";
        private const string RelaySuiteId = "V761Int_EarlyResponse";
        private const string AccountingSuiteId = "V761Int_EarlyResponseAccounting";
        private const int KiB = 1024;
        private const int MiB = 1024 * 1024;

        #endregion

        #region Suites

        private static TestSuiteDescriptor Connection()
        {
            string s = UnitSuiteId;
            return new TestSuiteDescriptor(s, "7.6.1 early responses on an origin connection (unit)", new List<TestCaseDescriptor>
            {
                PolicyTestKit.AsyncCase(s, "NoBody", "Without a request body, reads and writes go straight through and the response is unchanged", async () =>
                {
                    FakeConnection inner = new FakeConnection();
                    EarlyResponseStream stream = new EarlyResponseStream(inner);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\n\r\n")).ConfigureAwait(false);
                    inner.Answer("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n");
                    inner.End();
                    Check.Equal("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n", await ReadAllAsync(stream).ConfigureAwait(false), "unchanged");
                }),

                PolicyTestKit.AsyncCase(s, "FinishedBody", "A response after the whole body is unchanged, and the connection carries another request", async () =>
                {
                    FakeConnection inner = new FakeConnection();
                    EarlyResponseStream stream = new EarlyResponseStream(inner);
                    for (int i = 0; i < 2; i++)
                    {
                        OriginUpload upload = new OriginUpload(true);
                        OriginUpload.Current.Value = upload;
                        await stream.WriteAsync(new byte[100]).ConfigureAwait(false);
                        upload.MarkHandedOver();
                        await stream.WriteAsync(new byte[5]).ConfigureAwait(false);
                        inner.Answer("HTTP/1.1 404 Not Found\r\n\r\n");
                        byte[] buffer = new byte[100];
                        int read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                        while (read < 26) read += await stream.ReadAsync(buffer.AsMemory(read)).ConfigureAwait(false);
                        Check.Equal("HTTP/1.1 404 Not Found\r\n\r\n", Encoding.ASCII.GetString(buffer, 0, read), "unchanged");
                        Check.False(upload.Stopped, "not stopped");
                    }
                    Check.Equal(210L, inner.Written, "everything written");
                }),

                PolicyTestKit.AsyncCase(s, "ErrorStopsBody", "A status of 400 or more, split over reads and after interim responses, ends a blocked write, discards the rest, and is marked Connection: close", async () =>
                {
                    FakeConnection inner = new FakeConnection();
                    EarlyResponseStream stream = new EarlyResponseStream(inner);
                    OriginUpload upload = new OriginUpload(true);
                    OriginUpload.Current.Value = upload;
                    inner.Block = true;
                    Task write = stream.WriteAsync(new byte[100]).AsTask();
                    foreach (string part in new[] { "HTTP/1.1 100 Continue\r\n", "\r\nHTTP/1.1 103 Early Hints\r\nLink: x\r", "\n\r\nHTT", "P/1.1 413 Too" })
                    {
                        inner.Answer(part);
                        await Task.Delay(20).ConfigureAwait(false);
                        Check.False(write.IsCompleted, "still writing after " + part);
                    }
                    inner.Answer(" Large\r\nContent-Length: 2\r\n\r\nno");
                    await write.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    Check.True(upload.Stopped, "stopped");
                    await stream.WriteAsync(new byte[1000000]).ConfigureAwait(false);
                    Check.Equal(0L, inner.Written, "nothing more was written");
                    inner.End();
                    Check.Equal("HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 103 Early Hints\r\nLink: x\r\n\r\nHTTP/1.1 413 Too Large\r\nConnection: close\r\nContent-Length: 2\r\n\r\nno",
                        await ReadAllAsync(stream).ConfigureAwait(false), "response");
                    OriginUpload.Current.Value = new OriginUpload(false);
                    await Check.ThrowsAsync<IOException>(() => stream.WriteAsync(new byte[1]).AsTask(), "no other request").ConfigureAwait(false);
                }),

                PolicyTestKit.AsyncCase(s, "FailedWrite", "A failed write gives way to a response still to be read; without one, or with something that is not HTTP, it fails as it did", async () =>
                {
                    foreach (string answer in new[] { "HTTP/1.1 404 Not Found\r\n\r\n", "HTTP/1.1 200 OK\r\n\r\n", "", "HTTP/1.1 100 Continue\r\n\r\n", "HTTP/1.", "SSH-2.0-x\r\n" })
                    {
                        FakeConnection inner = new FakeConnection();
                        EarlyResponseStream stream = new EarlyResponseStream(inner);
                        OriginUpload upload = new OriginUpload(false);
                        OriginUpload.Current.Value = upload;
                        inner.Fail = true;
                        if (answer.Length > 0) inner.Answer(answer);
                        inner.End();
                        if (answer.StartsWith("HTTP/1.1 404", StringComparison.Ordinal) || answer.StartsWith("HTTP/1.1 200", StringComparison.Ordinal))
                        {
                            await stream.WriteAsync(new byte[100]).ConfigureAwait(false);
                            Check.True(upload.Stopped, "stopped by " + answer);
                            Check.Contains(await ReadAllAsync(stream).ConfigureAwait(false), "Connection: close", "not reusable");
                        }
                        else
                        {
                            await Check.ThrowsAsync<IOException>(() => stream.WriteAsync(new byte[100]).AsTask(), "fails with '" + answer + "'").ConfigureAwait(false);
                            Check.False(upload.Stopped, "not stopped by " + answer);
                        }
                    }
                })
            });
        }

        private static TestSuiteDescriptor Relay()
        {
            string s = RelaySuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            foreach (string action in new[] { "close", "keep" })
            {
                foreach (bool chunked in new[] { false, true })
                {
                    string how = (chunked ? "chunked" : "Content-Length") + ", origin " + (action == "close" ? "closes" : "keeps the connection open");
                    string id = (action == "close" ? "Closing" : "KeepAlive") + (chunked ? "Chunked" : "ContentLength");

                    cases.Add(Case(s, id, "Early 401, 404, 413, 500, and 503 with bodies reach the client, small to 8 MiB uploads: " + how, 1, null, async (h, o) =>
                    {
                        using HttpClient http = Client();
                        foreach (int size in new[] { 1 * KiB, 100 * KiB, 600 * KiB, 8 * MiB })
                            foreach (string answer in new[] { "404-20", "413-0", "401-3000", "500-20", "503-20" })
                                await ExpectEarlyAsync(http, h.Url("/up/" + action + "/" + answer), size, chunked).ConfigureAwait(false);
                        Check.Equal(0, o[0].UnfinishedReuse, "no connection with an unfinished body was reused");
                    }));

                    cases.Add(Case(s, id + "Repeated", "Forty early 404s each for 600 KiB and 4 MiB uploads, all relayed: " + how, 1, null, async (h, o) =>
                    {
                        using HttpClient http = Client();
                        foreach (int size in new[] { 600 * KiB, 4 * MiB })
                        {
                            for (int round = 0; round < 5; round++)
                                await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ExpectEarlyAsync(http, h.Url("/up/" + action + "/404-200"), size, chunked))).ConfigureAwait(false);
                        }
                        Check.Equal(80, o[0].RequestCount, "one origin request each");
                        Check.Equal(0, o[0].UnfinishedReuse, "no connection with an unfinished body was reused");
                    }));
                }
            }

            cases.Add(Case(s, "TlsOrigin", "Early answers over TLS to the origin, closing and keep-alive", 1, null, async (h, o) =>
            {
                using HttpClient http = Client();
                for (int i = 0; i < 10; i++)
                {
                    await ExpectEarlyAsync(http, h.Url("/up/close/404-200"), 4 * MiB, i % 2 == 0).ConfigureAwait(false);
                    await ExpectEarlyAsync(http, h.Url("/up/keep/413-200"), 4 * MiB, i % 2 == 0).ConfigureAwait(false);
                }
                Check.Equal(0, o[0].UnfinishedReuse, "no reuse");
            }, tls: true));

            cases.Add(Case(s, "Http2Client", "An HTTP/2 client gets early answers, and its connection stays usable", 1, null, async (h, o) =>
            {
                using HttpClient http = Client(true);
                for (int i = 0; i < 10; i++)
                {
                    await ExpectEarlyAsync(http, h.Url("/up/close/404-200"), 4 * MiB, false).ConfigureAwait(false);
                    await ExpectEarlyAsync(http, h.Url("/up/keep/413-200"), 600 * KiB, true).ConfigureAwait(false);
                    await ExpectWholeAsync(http, h.Url("/up/late/200-20"), 2 * MiB, false).ConfigureAwait(false);
                }
            }, http2: true));

            cases.Add(Case(s, "SlowClient", "The answer reaches a client that is still sending slowly, long before its body ends", 1, null, async (h, o) =>
            {
                foreach (bool chunked in new[] { false, true })
                {
                    foreach (string action in new[] { "close", "keep" })
                    {
                        using TcpClient client = new TcpClient();
                        await client.ConnectAsync(IPAddress.Loopback, h.ProxyPort).ConfigureAwait(false);
                        NetworkStream stream = client.GetStream();
                        string framing = chunked ? "Transfer-Encoding: chunked" : "Content-Length: " + (8 * MiB);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("PUT /up/" + action + "/404-20 HTTP/1.1\r\nHost: t\r\n" + framing + "\r\n\r\n")).ConfigureAwait(false);
                        byte[] piece = Enumerable.Repeat((byte)200, 1000).ToArray();
                        byte[] frame = chunked ? Encoding.ASCII.GetBytes("3e8\r\n").Concat(piece).Concat(Encoding.ASCII.GetBytes("\r\n")).ToArray() : piece;
                        await stream.WriteAsync(frame).ConfigureAwait(false);
                        // The web server hands on body bytes that came with the request head only once more arrive.
                        await Task.Delay(100).ConfigureAwait(false);
                        await stream.WriteAsync(frame).ConfigureAwait(false);

                        // Nothing more is sent: the gateway must not wait for the client to send before it relays the answer.
                        Stopwatch waited = Stopwatch.StartNew();
                        byte[] buffer = new byte[8192];
                        string text = "";
                        while (!text.EndsWith(EarlyResponseOrigin.ResponseBody(20), StringComparison.Ordinal))
                        {
                            int read;
                            try
                            {
                                read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                            }
                            catch (TimeoutException)
                            {
                                throw new InvalidOperationException("no answer, chunked " + chunked + ", origin " + action + ", got: " + text);
                            }
                            Check.True(read > 0, "connection open until the answer arrived (" + text + ")");
                            text += Encoding.ASCII.GetString(buffer, 0, read);
                        }
                        Check.True(text.StartsWith("HTTP/1.1 404", StringComparison.Ordinal), "404 (" + text + ")");
                        Check.True(waited.ElapsedMilliseconds < 4000, "not held back (" + waited.ElapsedMilliseconds + " ms)");

                        // The rest of the body, still being sent, meets an open connection rather than a reset.
                        for (int i = 0; i < 5; i++)
                        {
                            await stream.WriteAsync(frame).ConfigureAwait(false);
                            await Task.Delay(20).ConfigureAwait(false);
                        }
                    }
                }
            }));

            cases.Add(Case(s, "EarlySuccessReadsBody", "An origin that starts a 200 early and goes on reading gets the whole body", 1, null, async (h, o) =>
            {
                using HttpClient http = Client();
                foreach (bool chunked in new[] { false, true })
                    foreach (int size in new[] { 600 * KiB, 4 * MiB })
                        await ExpectEarlyAsync(http, h.Url("/up/read/200-50"), size, chunked).ConfigureAwait(false);
                Check.Equal(4, o[0].CompleteBodies, "whole bodies");
            }));

            cases.Add(Case(s, "EarlyRedirectClosing", "An early 200 or 303 from an origin that then closes is relayed", 1, null, async (h, o) =>
            {
                using HttpClient http = Client();
                for (int i = 0; i < 10; i++)
                {
                    await ExpectEarlyAsync(http, h.Url("/up/close/303-10"), 4 * MiB, i % 2 == 0).ConfigureAwait(false);
                    await ExpectEarlyAsync(http, h.Url("/up/close/200-10"), 600 * KiB, i % 2 == 0).ConfigureAwait(false);
                }
            }));

            cases.Add(Case(s, "EarlyRedirectStuck", "An early 303 from an origin that stops reading but keeps the connection open is relayed after a bounded wait", 1, null, async (h, o) =>
            {
                using HttpClient http = Client();
                await ExpectEarlyAsync(http, h.Url("/up/stuck/303-10"), 16 * MiB, false).ConfigureAwait(false);
            }));

            cases.Add(Case(s, "InterimAndOrdinary", "Interim 1xx responses do not stop an upload, and ordinary uploads arrive whole and keep the origin connection", 1, null, async (h, o) =>
            {
                using HttpClient http = Client();
                int sent = 0;
                foreach (bool chunked in new[] { false, true })
                {
                    foreach (int size in new[] { 1 * KiB, 100 * KiB, 600 * KiB, 4 * MiB })
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            await ExpectWholeAsync(http, h.Url("/up/late/" + (i == 2 ? "404" : "200") + "-200"), size, chunked).ConfigureAwait(false);
                            sent++;
                        }
                        await ExpectWholeAsync(http, h.Url("/up/interim/200-20"), size, chunked).ConfigureAwait(false);
                        sent++;
                    }
                }
                Check.Equal(sent, o[0].CompleteBodies, "whole bodies");
                // A keep-alive connection is given up only when the answer is seen before the last write is known to be done.
                Check.True(o[0].ConnectionCount <= sent / 4, "connections reused (" + o[0].ConnectionCount + " for " + sent + " requests)");
            }));

            cases.Add(Case(s, "LargeResponse", "An early answer with a 3 MiB body is relayed whole, also when the gateway compresses it", 1, (settings, ep) => ep.Compression.Enabled = true, async (h, o) =>
            {
                using HttpClient http = Client();
                using HttpClient gzip = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.GZip }) { Timeout = TimeSpan.FromSeconds(30) };
                foreach (int answer in new[] { 5000, 3 * MiB })
                {
                    await ExpectEarlyAsync(http, h.Url("/up/keep/413-" + answer), 8 * MiB, false).ConfigureAwait(false);
                    await ExpectEarlyAsync(gzip, h.Url("/up/keep/413-" + answer), 8 * MiB, true).ConfigureAwait(false);
                }
            }));

            cases.Add(Case(s, "ClientAsksToClose", "A client that sends Connection: close gets the early answer too", 1, null, async (h, o) =>
            {
                using HttpClient http = Client();
                http.DefaultRequestHeaders.ConnectionClose = true;
                foreach (string action in new[] { "close", "keep" })
                    for (int i = 0; i < 20; i++)
                        await ExpectEarlyAsync(http, h.Url("/up/" + action + "/404-" + (i % 4 < 2 ? 20 : 5000)), 4 * MiB, i % 2 == 0).ConfigureAwait(false);
            }));

            cases.Add(Case(s, "WithBodyFilter", "With a request body filter (Inspect and Transform) that passes the body, the origin's early answer is relayed", 1, (settings, ep) =>
            {
                ep.Hooks.DecisionHandler = "pass";
                ep.Hooks.RequestBodyFilter = true;
            }, async (h, o) =>
            {
                GatewayRequestBodyFilterModeEnum mode = GatewayRequestBodyFilterModeEnum.Inspect;
                h.Daemon!.Callbacks.DecisionHandlers["pass"] = (c, t) =>
                {
                    GatewayDecision d = GatewayDecision.Continue();
                    d.RequestBodyFilterMode = mode;
                    return Task.FromResult(d);
                };
                h.Daemon.Callbacks.RequestBodyFilters["pass"] = (c, inner) => inner;
                using HttpClient http = Client();
                foreach (GatewayRequestBodyFilterModeEnum m in new[] { GatewayRequestBodyFilterModeEnum.Inspect, GatewayRequestBodyFilterModeEnum.Transform })
                {
                    mode = m;
                    foreach (string action in new[] { "close", "keep" })
                        for (int i = 0; i < 4; i++)
                            await ExpectEarlyAsync(http, h.Url("/up/" + action + "/404-20"), i < 2 ? 4 * MiB : 600 * KiB, i % 2 == 0).ConfigureAwait(false);
                }
            }));

            SchemeEchoHttp2Origin? http2 = null;
            cases.Add(Case(s, "Http2Origin", "An HTTP/2 origin that answers without reading the body is relayed, and later requests work", 1, (settings, ep) =>
            {
                http2 = new SchemeEchoHttp2Origin(V7TestPki.Instance.LoopbackCert);
                OriginServer origin = settings.Origins.Last();
                origin.Port = http2.Port;
                origin.Ssl = true;
                origin.Connection.Protocol = OriginProtocolEnum.Http2;
                origin.Connection.ProtocolFallback = false;
                origin.Connection.Tls.TrustedCaCertificateFile = V7TestPki.Instance.CaFile;
            }, async (h, o) =>
            {
                using SchemeEchoHttp2Origin origin = http2!;
                using HttpClient http = Client();
                for (int i = 0; i < 20; i++)
                {
                    (int status, string body, _) = await SendAsync(http, h.Url("/up/x"), i % 4 < 2 ? 4 * MiB : 10, i % 2 == 0).ConfigureAwait(false);
                    Check.Equal(200, status, "status " + i);
                    Check.Equal("scheme=https", body, "body " + i);
                }
            }));

            return new TestSuiteDescriptor(s, "7.6.1 an origin's early response is relayed", cases);
        }

        private static TestSuiteDescriptor Accounting()
        {
            string s = AccountingSuiteId;
            return new TestSuiteDescriptor(s, "7.6.1 early responses, retries, and origin health", new List<TestCaseDescriptor>
            {
                Case(s, "EarlyAnswerIsNotAFailure", "Early 4xx answers are not retried on another origin and never eject the origin", 2, (settings, ep) => ep.MaxRetries = 2, async (h, o) =>
                {
                    using HttpClient http = Client();
                    for (int i = 0; i < 10; i++)
                    {
                        await ExpectEarlyAsync(http, h.Url("/up/close/404-20"), 600 * KiB, false).ConfigureAwait(false);
                        await ExpectEarlyAsync(http, h.Url("/up/close/413-20"), 4 * MiB, i % 2 == 0).ConfigureAwait(false);
                        await ExpectEarlyAsync(http, h.Url("/up/keep/401-20"), 600 * KiB, false).ConfigureAwait(false);
                    }
                    Check.Equal(30, o[0].RequestCount, "each request once at the first origin");
                    Check.Equal(0, o[1].RequestCount, "none at the second");
                    OriginServer first = Runtime(h, o[0]);
                    lock (first.Lock) Check.True(first.EjectedUntilUtc == null, "not ejected");
                }),

                Case(s, "NoResponseStreamed", "A streamed upload to an origin that closes without answering is 502, is not retried, and ejects the origin", 2, (settings, ep) => ep.MaxRetries = 2, async (h, o) =>
                {
                    using HttpClient http = Client();
                    for (int i = 0; i < 3; i++)
                    {
                        (int status, _, _) = await SendAsync(http, h.Url("/up/" + (i == 2 ? "partial/200-0" : "none/" + (i * 100000) + "-0")), 4 * MiB, i == 1).ConfigureAwait(false);
                        Check.Equal(502, status, "attempt " + i);
                    }
                    Check.Equal(3, o[0].RequestCount, "three failures at the first origin");
                    Check.Equal(0, o[1].RequestCount, "not retried: the body was streamed");
                    OriginServer first = Runtime(h, o[0]);
                    lock (first.Lock) Check.True(first.EjectedUntilUtc != null, "ejected after MaxFailures");
                }),

                Case(s, "NoResponseBuffered", "A buffered PUT to an origin that closes without answering is tried on the next origin, and is 502 when none answers", 2, (settings, ep) => ep.MaxRetries = 1, async (h, o) =>
                {
                    using HttpClient http = Client();
                    (int status, _, _) = await SendAsync(http, h.Url("/up/none/0-0"), 600 * KiB, false).ConfigureAwait(false);
                    Check.Equal(502, status, "502");
                    Check.Equal(1, o[0].RequestCount, "first origin tried");
                    Check.Equal(1, o[1].RequestCount, "second origin tried");
                })
            });
        }

        #endregion

        #region Helpers

        private static async Task<string> ReadAllAsync(Stream stream)
        {
            using MemoryStream all = new MemoryStream();
            await stream.CopyToAsync(all).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            return Encoding.ASCII.GetString(all.ToArray());
        }

        // An origin connection in memory: writes are counted, block until cancelled, or fail; reads get what Answer gave.
        private sealed class FakeConnection : Stream
        {
            private readonly System.IO.Pipelines.Pipe _Pipe = new System.IO.Pipelines.Pipe();
            private readonly Stream _Reads;

            internal FakeConnection()
            {
                _Reads = _Pipe.Reader.AsStream();
            }

            internal long Written { get; private set; } = 0;

            internal bool Block { get; set; } = false;

            internal bool Fail { get; set; } = false;

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => true;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                return _Reads.ReadAsync(buffer, cancellationToken);
            }

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (Fail) throw new IOException("Broken pipe");
                if (Block) await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                Written += buffer.Length;
            }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            internal void Answer(string text)
            {
                _Pipe.Writer.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask().GetAwaiter().GetResult();
            }

            internal void End()
            {
                _Pipe.Writer.Complete();
            }
        }

        private static TestCaseDescriptor Case(
            string suiteId,
            string caseId,
            string name,
            int origins,
            Action<SwitchboardSettings, ApiEndpoint>? configure,
            Func<ProxyHarness, List<EarlyResponseOrigin>, Task> body,
            bool tls = false,
            bool http2 = false)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, executeAsync: async ct =>
            {
                List<EarlyResponseOrigin> early = new List<EarlyResponseOrigin>();
                ProxyHarness? harness = null;
                try
                {
                    for (int i = 0; i < origins; i++) early.Add(new EarlyResponseOrigin("early-" + (i + 1), tls ? V7TestPki.Instance.LoopbackCert : null));
                    harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        if (http2)
                        {
                            settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                            settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                        }
                        ApiEndpoint ep = V6IntKit.Endpoint("early", early[0].Name, "/up/{*rest}");
                        V6IntKit.Routes(ep, "PUT", "/up/{*rest}");
                        ep.MaxRequestBodySize = 0;
                        ep.OriginServerEntries = early.Select((o, i) => new OriginBinding(o.Name) { Priority = i }).ToList();
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        foreach (EarlyResponseOrigin o in early)
                        {
                            OriginServer origin = new OriginServer
                            {
                                Identifier = o.Name,
                                Name = o.Name,
                                Hostname = "127.0.0.1",
                                Port = o.Port,
                                Ssl = tls,
                                HealthCheckIntervalMs = 60000,
                                UnhealthyThreshold = 2,
                                HealthyThreshold = 1,
                                MaxFailures = 3,
                                EjectionDurationMs = 60000,
                                MaxParallelRequests = 100,
                                RateLimitRequestsThreshold = 1000
                            };
                            if (tls) origin.Connection.Tls.TrustedCaCertificateFile = V7TestPki.Instance.CaFile;
                            settings.Origins.Add(origin);
                        }
                        configure?.Invoke(settings, ep);
                    });
                    await harness.StartAsync(ct).ConfigureAwait(false);
                    await body(harness, early).ConfigureAwait(false);
                }
                finally
                {
                    harness?.Dispose();
                    foreach (EarlyResponseOrigin o in early) o.Dispose();
                }
            });
        }

        private static OriginServer Runtime(ProxyHarness h, EarlyResponseOrigin o)
        {
            return h.Settings.Origins.Single(x => x.Identifier == o.Name);
        }

        private static HttpClient Client(bool http2 = false)
        {
            HttpClient http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
            if (http2)
            {
                http.DefaultRequestVersion = HttpVersion.Version20;
                http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
            }
            return http;
        }

        // The last path segment is the status and body size the origin answers with.
        private static async Task ExpectEarlyAsync(HttpClient http, string url, int size, bool chunked)
        {
            string[] expected = url.Substring(url.LastIndexOf('/') + 1).Split('-');
            string label = url + " with " + size + " bytes" + (chunked ? " chunked" : "");
            (int status, string body, string? early) = await SendAsync(http, url, size, chunked).ConfigureAwait(false);
            Check.Equal(Int32.Parse(expected[0], CultureInfo.InvariantCulture), status, "status for " + label);
            Check.Equal("yes", early, "origin header for " + label);
            Check.Equal(EarlyResponseOrigin.ResponseBody(Int32.Parse(expected[1], CultureInfo.InvariantCulture)), body, "body for " + label);
        }

        private static Task ExpectWholeAsync(HttpClient http, string url, int size, bool chunked)
        {
            return ExpectEarlyAsync(http, url, size, chunked);
        }

        private static async Task<(int Status, string Body, string? Early)> SendAsync(HttpClient http, string url, int size, bool chunked)
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, url) { Content = new UploadContent(size, chunked), Version = http.DefaultRequestVersion, VersionPolicy = http.DefaultVersionPolicy };
            try
            {
                using HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(false);
                string? early = resp.Headers.TryGetValues("X-Early", out IEnumerable<string>? values) ? String.Join(",", values) : null;
                return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false), early);
            }
            catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException)
            {
                throw new InvalidOperationException("no response for " + url + " with " + size + " bytes" + (chunked ? " chunked" : "") + ": " + e.Message + " " + e.InnerException?.Message, e);
            }
        }

        private sealed class UploadContent : HttpContent
        {
            private readonly int _Size;
            private readonly bool _Chunked;

            internal UploadContent(int size, bool chunked)
            {
                _Size = size;
                _Chunked = chunked;
            }

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                byte[] buffer = new byte[32768];
                for (int sent = 0; sent < _Size;)
                {
                    int count = Math.Min(buffer.Length, _Size - sent);
                    for (int i = 0; i < count; i++) buffer[i] = EarlyResponseOrigin.RequestByte(sent + i);
                    await stream.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
                    sent += count;
                }
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _Size;
                return !_Chunked;
            }
        }

        #endregion
    }
}
