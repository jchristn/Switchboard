#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// A gRPC origin speaking h2c on a Watson web server, with messages framed by hand (no protobuf: payloads are
    /// raw bytes). Methods of the service <c>test.Echo</c>:
    /// <list type="bullet">
    /// <item><c>Unary</c>: one reply echoing the request payload; trailers <c>grpc-status: 0</c>, <c>x-echo-trailer: yes</c>,
    /// and <c>x-saw-te</c> with the <c>te</c> request header the origin received.</item>
    /// <item><c>ServerStream</c>: the first request byte is a count; that many replies ("msg-0", "msg-1", ...), one per
    /// <see cref="StreamIntervalMs"/>, then <c>grpc-status: 0</c>.</item>
    /// <item><c>Fail</c>: no replies, trailers <c>grpc-status: 5</c> (NOT_FOUND) and <c>grpc-message: no such item</c>.</item>
    /// <item><c>TrailersOnly</c>: a Trailers-Only response, <c>grpc-status: 9</c> (FAILED_PRECONDITION) in the headers.</item>
    /// <item><c>ClientStream</c>: reads every request message, recording when each arrived in <see cref="ReceivedAt"/>,
    /// then one reply joining the payloads with commas.</item>
    /// <item><c>Bidi</c>: replies <c>echo:</c> plus the payload to each request message as soon as it arrives.</item>
    /// </list>
    /// The origin reads request bodies as they arrive (<c>StreamRequestBodies</c>), as a real gRPC server does.
    /// <c>GET /</c> answers 200 for health checks.
    /// </summary>
    public sealed class GrpcTestOrigin : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Port on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Milliseconds between ServerStream replies. Default 300.
        /// </summary>
        public int StreamIntervalMs { get; set; } = 300;

        /// <summary>
        /// Clock time (<see cref="RawHttpOrigin.Clock"/>) when each ServerStream reply was sent, by index.
        /// </summary>
        public Dictionary<int, double> SentAt { get; } = new Dictionary<int, double>();

        /// <summary>
        /// Clock time (<see cref="RawHttpOrigin.Clock"/>) when each ClientStream request message arrived, by index.
        /// </summary>
        public Dictionary<int, double> ReceivedAt { get; } = new Dictionary<int, double>();

        #endregion

        #region Private-Members

        private readonly Webserver _Server;
        private readonly object _SentLock = new object();
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start on a free test port. The web server's stock <c>Access-Control-*</c> default headers are sent on every
        /// response, as in 7.0.1 (the Compat suite's gRPC golden records them relayed by the gateway).
        /// </summary>
        public GrpcTestOrigin() : this(true)
        {
        }

        /// <summary>
        /// Start on a free test port.
        /// </summary>
        /// <param name="stockCorsHeaders">True to send the web server's stock <c>Access-Control-*</c> default headers on
        /// every response; false for an origin that sends no CORS headers of its own.</param>
        public GrpcTestOrigin(bool stockCorsHeaders)
        {
            Port = TestPorts.Next();
            WebserverSettings settings = new WebserverSettings { Hostname = "127.0.0.1", Port = Port };
            if (!stockCorsHeaders) Switchboard.Core.SwitchboardDaemon.RemoveDefaultCorsHeaders(settings);
            settings.Protocols.EnableHttp2 = true;
            settings.Protocols.EnableHttp2Cleartext = true;
            settings.Protocols.StreamRequestBodies = true;
            _Server = new Webserver(settings, HandleAsync);
            _Server.Start();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Frame one gRPC message: a zero compression flag, the 4-byte big-endian length, the payload.
        /// </summary>
        /// <param name="payload">Payload.</param>
        /// <returns>The framed message.</returns>
        public static byte[] Frame(byte[] payload)
        {
            byte[] framed = new byte[5 + payload.Length];
            BinaryPrimitives.WriteUInt32BigEndian(framed.AsSpan(1, 4), (uint)payload.Length);
            Buffer.BlockCopy(payload, 0, framed, 5, payload.Length);
            return framed;
        }

        /// <summary>
        /// The ServerStream reply for an index.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Payload bytes.</returns>
        public static byte[] StreamMessage(int index)
        {
            return Encoding.UTF8.GetBytes("msg-" + index);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            try { _Server.Stop(); } catch (Exception) { }
            _Server.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task HandleAsync(HttpContextBase ctx)
        {
            string path = ctx.Request.Url.RawWithoutQuery;
            if (path == "/")
            {
                await ctx.Response.Send("ok").ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/grpc";

            if (path == "/test.Echo/ClientStream")
            {
                List<string> received = new List<string>();
                MessageReader clientReader = new MessageReader(ctx);
                byte[]? message;
                while ((message = await clientReader.NextAsync().ConfigureAwait(false)) != null)
                {
                    lock (_SentLock) ReceivedAt[received.Count] = RawHttpOrigin.Clock.Elapsed.TotalMilliseconds;
                    received.Add(Encoding.UTF8.GetString(message));
                }
                ctx.Response.ChunkedTransfer = true;
                ctx.Response.Trailers = Trailers("0", null);
                await ctx.Response.SendChunk(Frame(Encoding.UTF8.GetBytes(String.Join(",", received))), true).ConfigureAwait(false);
                return;
            }

            if (path == "/test.Echo/Bidi")
            {
                ctx.Response.ChunkedTransfer = true;
                MessageReader bidiReader = new MessageReader(ctx);
                byte[]? message;
                while ((message = await bidiReader.NextAsync().ConfigureAwait(false)) != null)
                {
                    byte[] reply = Encoding.UTF8.GetBytes("echo:" + Encoding.UTF8.GetString(message));
                    await ctx.Response.SendChunk(Frame(reply), false).ConfigureAwait(false);
                }
                ctx.Response.Trailers = Trailers("0", null);
                await ctx.Response.SendChunk(Array.Empty<byte>(), true).ConfigureAwait(false);
                return;
            }

            byte[] request = Unframe(await ctx.Request.ReadBodyAsync().ConfigureAwait(false));

            switch (path)
            {
                case "/test.Echo/Unary":
                    ctx.Response.ChunkedTransfer = true;
                    ctx.Response.Trailers = Trailers("0", null);
                    ctx.Response.Trailers.Add("x-echo-trailer", "yes");
                    ctx.Response.Trailers.Add("x-saw-te", ctx.Request.Headers.Get("te") ?? "(none)");
                    ctx.Response.Trailers.Add("x-saw-host", ctx.Request.Headers.Get("host") ?? (ctx.Request.Url.Host + ":" + ctx.Request.Url.Port));
                    await ctx.Response.SendChunk(Frame(request), true).ConfigureAwait(false);
                    return;

                case "/test.Echo/ServerStream":
                    int count = request.Length > 0 ? request[0] : 0;
                    ctx.Response.ChunkedTransfer = true;
                    for (int i = 0; i < count; i++)
                    {
                        if (i > 0) await Task.Delay(StreamIntervalMs).ConfigureAwait(false);
                        await ctx.Response.SendChunk(Frame(StreamMessage(i)), false).ConfigureAwait(false);
                        lock (_SentLock) SentAt[i] = RawHttpOrigin.Clock.Elapsed.TotalMilliseconds;
                    }
                    ctx.Response.Trailers = Trailers("0", null);
                    await ctx.Response.SendChunk(Array.Empty<byte>(), true).ConfigureAwait(false);
                    return;

                case "/test.Echo/Fail":
                    ctx.Response.ChunkedTransfer = true;
                    ctx.Response.Trailers = Trailers("5", "no such item");
                    await ctx.Response.SendChunk(Array.Empty<byte>(), true).ConfigureAwait(false);
                    return;

                case "/test.Echo/TrailersOnly":
                    ctx.Response.Headers.Add("grpc-status", "9");
                    ctx.Response.Headers.Add("grpc-message", "not ready");
                    await ctx.Response.Send().ConfigureAwait(false);
                    return;

                default:
                    ctx.Response.Headers.Add("grpc-status", "12");
                    await ctx.Response.Send().ConfigureAwait(false);
                    return;
            }
        }

        private static NameValueCollection Trailers(string status, string? message)
        {
            NameValueCollection t = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            t.Add("grpc-status", status);
            if (message != null) t.Add("grpc-message", message);
            return t;
        }

        /// <summary>
        /// Splits a request body read chunk by chunk into gRPC messages.
        /// </summary>
        private sealed class MessageReader
        {
            private readonly HttpContextBase _Ctx;
            private readonly List<byte> _Buffer = new List<byte>();
            private bool _Ended;

            public MessageReader(HttpContextBase ctx)
            {
                _Ctx = ctx;
            }

            /// <summary>
            /// The next message's payload, or null at the end of the body.
            /// </summary>
            public async Task<byte[]?> NextAsync()
            {
                while (true)
                {
                    if (_Buffer.Count >= 5)
                    {
                        int length = (int)BinaryPrimitives.ReadUInt32BigEndian(_Buffer.GetRange(1, 4).ToArray());
                        if (_Buffer.Count >= 5 + length)
                        {
                            byte[] payload = _Buffer.GetRange(5, length).ToArray();
                            _Buffer.RemoveRange(0, 5 + length);
                            return payload;
                        }
                    }
                    if (_Ended) return null;
                    Chunk chunk = await _Ctx.Request.ReadChunk().ConfigureAwait(false);
                    if (chunk?.Data != null) _Buffer.AddRange(chunk.Data);
                    if (chunk == null || chunk.IsFinal) _Ended = true;
                }
            }
        }

        private static byte[] Unframe(byte[]? data)
        {
            if (data == null || data.Length < 5) return Array.Empty<byte>();
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(1, 4));
            if (length > data.Length - 5) length = data.Length - 5;
            return data.AsSpan(5, length).ToArray();
        }

        #endregion
    }
}
