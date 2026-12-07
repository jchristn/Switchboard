#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Grpc.Core;
    using Grpc.Net.Client;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// gRPC proxying: a real gRPC client (Grpc.Net.Client, raw byte marshallers) calls through the gateway over h2c
    /// to a hand-framed gRPC origin, covering unary and server-streaming calls, trailer relay, origin status codes,
    /// Trailers-Only responses, and gateway errors mapped to gRPC status codes.
    /// </summary>
    public static class V6GrpcSuites
    {
        #region Public-Members

        /// <summary>
        /// Unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Unit => new List<TestSuiteDescriptor> { UnitSuite() };

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { IntegrationSuite(), BodyLimitSuite() };

        #endregion

        #region Private-Members

        private const string UnitSuiteId = "V6Unit_Grpc";
        private const string IntSuiteId = "V6Int_Grpc";
        private static readonly Marshaller<byte[]> _Bytes = Marshallers.Create<byte[]>(b => b, b => b);

        #endregion

        #region Suites

        private static TestSuiteDescriptor UnitSuite()
        {
            string s = UnitSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                PolicyTestKit.Case(s, "ContentType", "gRPC content types are recognized; gRPC-Web and others are not", () =>
                {
                    Check.True(GrpcProtocol.IsGrpcContentType("application/grpc"), "plain");
                    Check.True(GrpcProtocol.IsGrpcContentType("application/grpc+proto"), "+proto");
                    Check.True(GrpcProtocol.IsGrpcContentType("Application/GRPC; charset=utf-8"), "case and parameters");
                    Check.False(GrpcProtocol.IsGrpcContentType("application/grpc-web"), "grpc-web");
                    Check.False(GrpcProtocol.IsGrpcContentType("application/json"), "json");
                    Check.False(GrpcProtocol.IsGrpcContentType(null), "null");
                }),
                PolicyTestKit.Case(s, "StatusMapping", "HTTP statuses map to gRPC codes as the gRPC specification defines", () =>
                {
                    Check.Equal(13, GrpcProtocol.FromHttpStatus(400), "400 INTERNAL");
                    Check.Equal(16, GrpcProtocol.FromHttpStatus(401), "401 UNAUTHENTICATED");
                    Check.Equal(7, GrpcProtocol.FromHttpStatus(403), "403 PERMISSION_DENIED");
                    Check.Equal(12, GrpcProtocol.FromHttpStatus(404), "404 UNIMPLEMENTED");
                    foreach (int code in new[] { 429, 502, 503, 504 }) Check.Equal(14, GrpcProtocol.FromHttpStatus(code), code + " UNAVAILABLE");
                    Check.Equal(2, GrpcProtocol.FromHttpStatus(413), "other UNKNOWN");
                }),
                PolicyTestKit.Case(s, "MessageEncoding", "grpc-message is percent-encoded outside printable ASCII", () =>
                {
                    Check.Equal("plain text", GrpcProtocol.EncodeMessage("plain text"), "ascii");
                    Check.Equal("100%25 caf%C3%A9%0A", GrpcProtocol.EncodeMessage("100% café\n"), "percent, UTF-8, newline");
                    Check.Equal("", GrpcProtocol.EncodeMessage(null), "null");
                }),
                PolicyTestKit.Case(s, "NeverCompressed", "Compression skips gRPC responses even when the type is listed", () =>
                {
                    CompressionPolicy p = new CompressionPolicy { Enabled = true, ContentTypes = new List<string> { "application/grpc" } };
                    CompressionDecision d = ResponseCompressor.Decide(p, "POST", 200, "application/grpc", new System.Collections.Specialized.NameValueCollection(), "gzip", false, true, 0);
                    Check.True(d.Encoding == null, "not compressed");
                    Check.Equal("grpc", d.SkipReason, "reason");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 gRPC (unit)", cases: cases);
        }

        private static TestSuiteDescriptor IntegrationSuite()
        {
            string s = IntSuiteId;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "Unary", "A unary call is proxied; trailers and the client's te: trailers pass through", null, async (h, o, invoker) =>
                {
                    AsyncUnaryCall<byte[]> call = invoker.AsyncUnaryCall(M(MethodType.Unary, "Unary"), null, Options(), Encoding.UTF8.GetBytes("hello"));
                    byte[] reply = await call.ResponseAsync.ConfigureAwait(false);
                    Check.Equal("hello", Encoding.UTF8.GetString(reply), "echo");
                    Check.Equal(StatusCode.OK, call.GetStatus().StatusCode, "status");
                    Metadata trailers = call.GetTrailers();
                    Check.Equal("yes", trailers.GetValue("x-echo-trailer"), "custom trailer relayed");
                    Check.Equal("trailers", trailers.GetValue("x-saw-te"), "te: trailers reached the origin");
                }),
                Rig(s, "PreserveHost", "PreserveHost (v7): the origin sees the client's :authority, not its own host and port", ep => ep.PreserveHost = true, async (h, o, invoker) =>
                {
                    AsyncUnaryCall<byte[]> call = invoker.AsyncUnaryCall(M(MethodType.Unary, "Unary"), null, Options(), Encoding.UTF8.GetBytes("hello"));
                    Check.Equal("hello", Encoding.UTF8.GetString(await call.ResponseAsync.ConfigureAwait(false)), "echo");
                    Check.Equal("127.0.0.1:" + h.ProxyPort, call.GetTrailers().GetValue("x-saw-host"), "client authority reached the origin");
                }),
                Rig(s, "DefaultHost", "Without PreserveHost the origin sees its own host and port as :authority", null, async (h, o, invoker) =>
                {
                    AsyncUnaryCall<byte[]> call = invoker.AsyncUnaryCall(M(MethodType.Unary, "Unary"), null, Options(), Encoding.UTF8.GetBytes("hello"));
                    await call.ResponseAsync.ConfigureAwait(false);
                    Check.Equal("127.0.0.1:" + o.Port, call.GetTrailers().GetValue("x-saw-host"), "origin authority");
                }),
                Rig(s, "StreamedNoContentLength", "A streamed gRPC response to an HTTP/2 client has no Content-Length (strict clients reject a wrong one)", null, async (h, o, invoker) =>
                {
                    using System.Net.Http.HttpClient http = new System.Net.Http.HttpClient { DefaultRequestVersion = System.Net.HttpVersion.Version20, DefaultVersionPolicy = System.Net.Http.HttpVersionPolicy.RequestVersionExact };
                    using System.Net.Http.HttpRequestMessage req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, h.Url("/test.Echo/ServerStream"));
                    req.Version = System.Net.HttpVersion.Version20;
                    req.VersionPolicy = System.Net.Http.HttpVersionPolicy.RequestVersionExact;
                    req.Content = new System.Net.Http.ByteArrayContent(GrpcTestOrigin.Frame(new byte[] { 2 }));
                    req.Content.Headers.TryAddWithoutValidation("Content-Type", "application/grpc");
                    using System.Net.Http.HttpResponseMessage resp = await http.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    Check.Equal(System.Net.HttpVersion.Version20, resp.Version, "HTTP/2");
                    Check.True(resp.Content.Headers.ContentLength == null, "no Content-Length (got " + resp.Content.Headers.ContentLength + ")");
                    byte[] body = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    Check.Equal(2 * (5 + 5), body.Length, "two framed messages");
                    Check.Equal("0", resp.TrailingHeaders.TryGetValues("grpc-status", out IEnumerable<string>? st) ? st.First() : "(none)", "grpc-status trailer");
                }),
                Rig(s, "LargeMessage", "A 1 MiB unary message round-trips unchanged", null, async (h, o, invoker) =>
                {
                    byte[] payload = RawHttpOrigin.BinaryBody(1024 * 1024);
                    byte[] reply = await invoker.AsyncUnaryCall(M(MethodType.Unary, "Unary"), null, Options(), payload).ResponseAsync.ConfigureAwait(false);
                    Check.True(payload.AsSpan().SequenceEqual(reply), "bytes identical");
                }),
                Rig(s, "ServerStreaming", "Server-streaming replies arrive as the origin sends them, then OK", null, async (h, o, invoker) =>
                {
                    o.StreamIntervalMs = 400;
                    using AsyncServerStreamingCall<byte[]> call = invoker.AsyncServerStreamingCall(M(MethodType.ServerStreaming, "ServerStream"), null, Options(), new byte[] { 4 });
                    int i = 0;
                    while (await call.ResponseStream.MoveNext(CancellationToken.None).ConfigureAwait(false))
                    {
                        double arrived = RawHttpOrigin.Clock.Elapsed.TotalMilliseconds;
                        Check.Equal("msg-" + i, Encoding.UTF8.GetString(call.ResponseStream.Current), "message " + i);
                        double sent;
                        lock (o.SentAt) sent = o.SentAt.TryGetValue(i, out double v) ? v : arrived;
                        Check.True(arrived - sent < 200, "message " + i + " arrived " + (arrived - sent).ToString("F0") + " ms after it was sent (interval 400 ms)");
                        i++;
                    }
                    Check.Equal(4, i, "all messages");
                    Check.Equal(StatusCode.OK, call.GetStatus().StatusCode, "status");
                }),
                Rig(s, "ClientStreaming", "Client-streaming messages reach the origin as the client sends them; one reply, then OK", null, async (h, o, invoker) =>
                {
                    using AsyncClientStreamingCall<byte[], byte[]> call = invoker.AsyncClientStreamingCall(M(MethodType.ClientStreaming, "ClientStream"), null, Options());
                    Dictionary<int, double> sentAt = new Dictionary<int, double>();
                    for (int i = 0; i < 3; i++)
                    {
                        if (i > 0) await Task.Delay(400).ConfigureAwait(false);
                        sentAt[i] = RawHttpOrigin.Clock.Elapsed.TotalMilliseconds;
                        await call.RequestStream.WriteAsync(Encoding.UTF8.GetBytes("m" + i)).ConfigureAwait(false);
                    }
                    await call.RequestStream.CompleteAsync().ConfigureAwait(false);
                    byte[] reply = await call.ResponseAsync.ConfigureAwait(false);
                    Check.Equal("m0,m1,m2", Encoding.UTF8.GetString(reply), "every message, in order");
                    for (int i = 0; i < 3; i++)
                    {
                        double received = o.ReceivedAt[i]; // all written before the reply was sent
                        Check.True(received - sentAt[i] < 200, "message " + i + " reached the origin " + (received - sentAt[i]).ToString("F0") + " ms after it was sent (interval 400 ms)");
                    }
                    Check.Equal(StatusCode.OK, call.GetStatus().StatusCode, "status");
                }),
                Rig(s, "Bidirectional", "Bidirectional: each reply arrives before the client sends its next message", null, async (h, o, invoker) =>
                {
                    using AsyncDuplexStreamingCall<byte[], byte[]> call = invoker.AsyncDuplexStreamingCall(M(MethodType.DuplexStreaming, "Bidi"), null, Options());
                    using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    for (int i = 0; i < 3; i++)
                    {
                        await call.RequestStream.WriteAsync(Encoding.UTF8.GetBytes("m" + i)).ConfigureAwait(false);
                        Check.True(await call.ResponseStream.MoveNext(cts.Token).ConfigureAwait(false), "reply " + i + " before the request stream ends");
                        Check.Equal("echo:m" + i, Encoding.UTF8.GetString(call.ResponseStream.Current), "reply " + i);
                    }
                    await call.RequestStream.CompleteAsync().ConfigureAwait(false);
                    Check.False(await call.ResponseStream.MoveNext(cts.Token).ConfigureAwait(false), "no more replies");
                    Check.Equal(StatusCode.OK, call.GetStatus().StatusCode, "status");
                }),
                Rig(s, "OriginStatus", "An origin error status and message in trailers reach the client", null, async (h, o, invoker) =>
                {
                    RpcException ex = await Rpc(() => invoker.AsyncUnaryCall(M(MethodType.Unary, "Fail"), null, Options(), new byte[0]).ResponseAsync).ConfigureAwait(false);
                    Check.Equal(StatusCode.NotFound, ex.StatusCode, "code");
                    Check.Equal("no such item", ex.Status.Detail, "message");
                }),
                Rig(s, "OriginTrailersOnly", "An origin Trailers-Only response reaches the client", null, async (h, o, invoker) =>
                {
                    RpcException ex = await Rpc(() => invoker.AsyncUnaryCall(M(MethodType.Unary, "TrailersOnly"), null, Options(), new byte[0]).ResponseAsync).ConfigureAwait(false);
                    Check.Equal(StatusCode.FailedPrecondition, ex.StatusCode, "code");
                    Check.Equal("not ready", ex.Status.Detail, "message");
                }),
                Rig(s, "NoOriginUnavailable", "No healthy origin: the gateway's 502 becomes UNAVAILABLE", null, async (h, o, invoker) =>
                {
                    o.Dispose();
                    RpcException ex = await Rpc(() => invoker.AsyncUnaryCall(M(MethodType.Unary, "Unary"), null, Options(), new byte[] { 1 }).ResponseAsync).ConfigureAwait(false);
                    Check.Equal(StatusCode.Unavailable, ex.StatusCode, "code: " + ex.Status.Detail);
                }),
                Rig(s, "MaintenanceUnavailable", "Maintenance (503) becomes UNAVAILABLE with the gateway's message", ep =>
                {
                    ep.Maintenance.Enabled = true;
                }, async (h, o, invoker) =>
                {
                    RpcException ex = await Rpc(() => invoker.AsyncUnaryCall(M(MethodType.Unary, "Unary"), null, Options(), new byte[] { 1 }).ResponseAsync).ConfigureAwait(false);
                    Check.Equal(StatusCode.Unavailable, ex.StatusCode, "code");
                    Check.Contains(ex.Status.Detail, "maintenance", "message");
                }),
                Rig(s, "AuthUnauthenticated", "A missing API key becomes UNAUTHENTICATED; the right key passes", ep =>
                {
                    ep.Unauthenticated.ParameterizedUrls.Clear();
                    ep.Authenticated.ParameterizedUrls["POST"] = new List<string> { "/{*rest}" };
                    ep.Authentication.ApiKey = new ApiKeyAuthSettings
                    {
                        Enabled = true,
                        UseCredentialStore = false,
                        Keys = new List<StaticApiKey> { new StaticApiKey("grpc-client", "grpc-secret") }
                    };
                }, async (h, o, invoker) =>
                {
                    RpcException ex = await Rpc(() => invoker.AsyncUnaryCall(M(MethodType.Unary, "Unary"), null, Options(), new byte[] { 1 }).ResponseAsync).ConfigureAwait(false);
                    Check.Equal(StatusCode.Unauthenticated, ex.StatusCode, "no key");
                    Metadata md = new Metadata { { "x-api-key", "grpc-secret" } };
                    byte[] reply = await invoker.AsyncUnaryCall(M(MethodType.Unary, "Unary"), null, Options(md), Encoding.UTF8.GetBytes("ok")).ResponseAsync.ConfigureAwait(false);
                    Check.Equal("ok", Encoding.UTF8.GetString(reply), "with key");
                }),
                Rig(s, "UnknownRouteInternal", "No matching endpoint (400) becomes INTERNAL, not an HTTP error the client cannot read", ep =>
                {
                    ep.Unauthenticated.ParameterizedUrls["POST"] = new List<string> { "/test.Echo/{method}" };
                }, async (h, o, invoker) =>
                {
                    Method<byte[], byte[]> other = new Method<byte[], byte[]>(MethodType.Unary, "other.Service", "Call", _Bytes, _Bytes);
                    RpcException ex = await Rpc(() => invoker.AsyncUnaryCall(other, null, Options(), new byte[] { 1 }).ResponseAsync).ConfigureAwait(false);
                    Check.Equal(StatusCode.Internal, ex.StatusCode, "code: " + ex.Status.Detail);
                }),
                Rig(s, "CompressionSkipped", "An endpoint compressing application/grpc still relays gRPC unchanged", ep =>
                {
                    ep.Compression = new CompressionPolicy { Enabled = true, ContentTypes = new List<string> { "application/grpc" }, MinSizeBytes = 0 };
                }, async (h, o, invoker) =>
                {
                    byte[] payload = Encoding.UTF8.GetBytes(new string('a', 4096));
                    byte[] reply = await invoker.AsyncUnaryCall(M(MethodType.Unary, "Unary"), null, Options(new Metadata { { "accept-encoding", "gzip" } }), payload).ResponseAsync.ConfigureAwait(false);
                    Check.Equal(payload.Length, reply.Length, "reply intact");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 gRPC proxying (integration)", cases: cases);
        }

        #endregion

        #region Private-Methods

        private static Method<byte[], byte[]> M(MethodType type, string name)
        {
            return new Method<byte[], byte[]>(type, "test.Echo", name, _Bytes, _Bytes);
        }

        private static CallOptions Options(Metadata? headers = null)
        {
            return new CallOptions(headers: headers, deadline: DateTime.UtcNow.AddSeconds(20));
        }

        /// <summary>
        /// Endpoint MaxRequestBodySize on bodies with no declared length: gRPC calls and HTTP/1.1 chunked uploads are
        /// counted as they stream and stopped at the limit.
        /// </summary>
        private static TestSuiteDescriptor BodyLimitSuite()
        {
            string s = "V6Int_StreamedBodyLimit";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Rig(s, "GrpcClientStreamTooLarge", "A client stream past MaxRequestBodySize ends with RESOURCE_EXHAUSTED, and the origin never replies to it", ep => ep.MaxRequestBodySize = 1000, async (h, o, invoker) =>
                {
                    using AsyncClientStreamingCall<byte[], byte[]> call = invoker.AsyncClientStreamingCall(M(MethodType.ClientStreaming, "ClientStream"), null, Options());
                    try
                    {
                        for (int i = 0; i < 5; i++) await call.RequestStream.WriteAsync(new byte[400]).ConfigureAwait(false);
                        await call.RequestStream.CompleteAsync().ConfigureAwait(false);
                    }
                    catch (RpcException)
                    {
                        // The gateway answered (and reset the stream) while the client was still writing.
                    }
                    catch (InvalidOperationException)
                    {
                        // The call already completed.
                    }
                    RpcException ex = await Rpc(() => call.ResponseAsync).ConfigureAwait(false);
                    Check.Equal(StatusCode.ResourceExhausted, ex.StatusCode, "status (" + ex.Status.Detail + ")");
                }),
                Rig(s, "GrpcClientStreamUnderLimit", "A client stream under MaxRequestBodySize is proxied as before", ep => ep.MaxRequestBodySize = 100000, async (h, o, invoker) =>
                {
                    using AsyncClientStreamingCall<byte[], byte[]> call = invoker.AsyncClientStreamingCall(M(MethodType.ClientStreaming, "ClientStream"), null, Options());
                    for (int i = 0; i < 3; i++) await call.RequestStream.WriteAsync(Encoding.UTF8.GetBytes("m" + i)).ConfigureAwait(false);
                    await call.RequestStream.CompleteAsync().ConfigureAwait(false);
                    Check.Equal("m0,m1,m2", Encoding.UTF8.GetString(await call.ResponseAsync.ConfigureAwait(false)), "reply");
                }),
                // The upload streams, so the origin may see the request start (its headers and up to the limit) before the
                // gateway stops it; V6Int_LargeUploads/ChunkedOverLimit checks that no more than the limit arrives.
                ChunkedCase(s, "ChunkedTooLarge", "An HTTP/1.1 chunked upload past MaxRequestBodySize gets 413", 5000, async (h, o, status) =>
                {
                    Check.True(status == 413 || status == -1, "413, or closed before the whole body was written (got " + status + ")");
                }),
                ChunkedCase(s, "ChunkedUnderLimit", "A chunked upload under the limit reaches the origin", 500, async (h, o, status) =>
                {
                    Check.Equal(200, status, "status");
                    Check.Equal(1, o.Count("/upload"), "origin answered");
                }),
            };
            return new TestSuiteDescriptor(suiteId: s, displayName: "v6 Streamed request body limit (integration)", cases: cases);
        }

        /// <summary>
        /// An endpoint with MaxRequestBodySize 1000 in front of a <see cref="CacheTestOrigin"/>; the case sends a chunked
        /// (no Content-Length) POST of the given size and checks the status.
        /// </summary>
        private static TestCaseDescriptor ChunkedCase(string suiteId, string caseId, string name, int bodyBytes, Func<ProxyHarness, CacheTestOrigin, int, Task> check)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    CacheTestOrigin origin = new CacheTestOrigin("c1");
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        ApiEndpoint ep = V6IntKit.Endpoint("limit", "c1", "/{*rest}");
                        V6IntKit.Routes(ep, "POST", "/{*rest}");
                        ep.MaxRequestBodySize = 1000;
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        settings.Origins.Add(new OriginServer
                        {
                            Identifier = "c1",
                            Name = "c1",
                            Hostname = "127.0.0.1",
                            Port = origin.Port,
                            Ssl = false,
                            HealthCheckIntervalMs = 60000,
                            HealthyThreshold = 1,
                            MaxParallelRequests = 100,
                            RateLimitRequestsThreshold = 1000
                        });
                    });
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        int status;
                        using (System.Net.Http.HttpClient http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) })
                        using (System.Net.Http.StreamContent content = new System.Net.Http.StreamContent(new ChunkSource(bodyBytes, 250)))
                        {
                            // No Content-Length: HttpClient sends the body chunked.
                            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                            try
                            {
                                using System.Net.Http.HttpResponseMessage resp = await http.PostAsync(harness.Url("/upload"), content, ct).ConfigureAwait(false);
                                status = (int)resp.StatusCode;
                            }
                            catch (System.Net.Http.HttpRequestException)
                            {
                                // The gateway answered and closed before the whole body was written.
                                status = -1;
                            }
                        }
                        await check(harness, origin, status).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                        origin.Dispose();
                    }
                });
        }

        /// <summary>
        /// A read-only stream of a given length that returns at most a given number of bytes per read, with no known
        /// length, so HttpClient sends it chunked.
        /// </summary>
        private sealed class ChunkSource : System.IO.Stream
        {
            private readonly int _Total;
            private readonly int _Chunk;
            private int _Sent = 0;

            public ChunkSource(int total, int chunk)
            {
                _Total = total;
                _Chunk = chunk;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => _Sent; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = Math.Min(Math.Min(count, _Chunk), _Total - _Sent);
                if (n <= 0) return 0;
                Array.Fill(buffer, (byte)'x', offset, n);
                _Sent += n;
                Thread.Sleep(5);
                return n;
            }
        }

        private static async Task<RpcException> Rpc(Func<Task> call)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (RpcException ex)
            {
                return ex;
            }
            throw new InvalidOperationException("expected the call to fail with an RpcException");
        }

        /// <summary>
        /// A case with a gRPC origin bound (over h2c) to endpoint "grpc", which serves POST on every path, and a
        /// gateway listening for h2c, plus a gRPC client invoker pointed at the gateway.
        /// </summary>
        private static TestCaseDescriptor Rig(
            string suiteId,
            string caseId,
            string name,
            Action<ApiEndpoint>? mutate,
            Func<ProxyHarness, GrpcTestOrigin, CallInvoker, Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: name,
                executeAsync: async ct =>
                {
                    GrpcTestOrigin origin = new GrpcTestOrigin();
                    ProxyHarness harness = new ProxyHarness(new List<string> { "Server 1" }, configure: settings =>
                    {
                        settings.Listeners.Http[0].Protocols.EnableHttp2 = true;
                        settings.Listeners.Http[0].Protocols.EnableHttp2Cleartext = true;
                        ApiEndpoint ep = V6IntKit.Endpoint("grpc", "grpc-origin", "/");
                        V6IntKit.Routes(ep, "POST", "/{*rest}");
                        mutate?.Invoke(ep);
                        settings.Endpoints.Clear();
                        settings.Endpoints.Add(ep);
                        OriginServer o = new OriginServer
                        {
                            Identifier = "grpc-origin",
                            Name = "grpc-origin",
                            Hostname = "127.0.0.1",
                            Port = origin.Port,
                            Ssl = false,
                            HealthCheckIntervalMs = 60000,
                            HealthyThreshold = 1,
                            MaxParallelRequests = 100,
                            RateLimitRequestsThreshold = 1000
                        };
                        o.Connection.Protocol = OriginProtocolEnum.Http2;
                        settings.Origins.Add(o);
                    });
                    try
                    {
                        await harness.StartAsync(ct).ConfigureAwait(false);
                        using GrpcChannel channel = GrpcChannel.ForAddress("http://127.0.0.1:" + harness.ProxyPort);
                        await body(harness, origin, channel.CreateCallInvoker()).ConfigureAwait(false);
                    }
                    finally
                    {
                        harness.Dispose();
                        origin.Dispose();
                    }
                });
        }

        #endregion
    }
}
