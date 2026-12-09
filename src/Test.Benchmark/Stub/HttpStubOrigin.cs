namespace Test.Benchmark.Stub
{
    using System;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.WebSockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Http;
    using Microsoft.AspNetCore.Server.Kestrel.Core;
    using Microsoft.Extensions.Logging;
    using Test.Benchmark.Diagnostics;

    /// <summary>
    /// An HTTP stub origin on Kestrel, bound to <c>127.0.0.1</c>. Every response carries <c>X-Stub-Id</c> and
    /// <c>X-Stub-Group</c> so the harness can tell which origin answered. Behavior is chosen per request by the
    /// <c>op</c> query parameter (<see cref="StubProtocol"/>). Thread safe.
    /// </summary>
    public sealed class HttpStubOrigin : IStubOrigin
    {
        #region Public-Members

        /// <inheritdoc />
        public string Id { get; }

        /// <inheritdoc />
        public string GroupId { get; }

        /// <inheritdoc />
        public int Port { get; }

        /// <inheritdoc />
        public bool IsRunning
        {
            get { return _App != null; }
        }

        /// <inheritdoc />
        public long Served
        {
            get { return Interlocked.Read(ref _Served); }
        }

        /// <summary>
        /// Requests and health checks per second, for the failure timeline (off until enabled). Never null.
        /// </summary>
        public StubActivity Activity { get; }

        #endregion

        #region Private-Members

        private static readonly byte[] _SmallBody = Encoding.ASCII.GetBytes(StubProtocol.SmallBody);
        private readonly SemaphoreSlim _Lock = new SemaphoreSlim(1, 1);
        private WebApplication? _App = null;
        private long _Served = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a stub. Nothing is bound until <see cref="StartAsync"/>.
        /// </summary>
        /// <param name="id">Origin identifier.</param>
        /// <param name="groupId">Group identifier.</param>
        /// <param name="port">Loopback port.</param>
        /// <exception cref="ArgumentNullException">Thrown when an identifier is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the port is out of range.</exception>
        public HttpStubOrigin(string id, string groupId, int port)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            GroupId = groupId ?? throw new ArgumentNullException(nameof(groupId));
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            Port = port;
            Activity = new StubActivity(id);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task StartAsync(CancellationToken token)
        {
            await _Lock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_App != null) return;

                WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = Array.Empty<string>() });
                builder.Logging.ClearProviders();
                builder.WebHost.ConfigureKestrel((KestrelServerOptions options) =>
                {
                    options.Listen(IPAddress.Loopback, Port);
                    options.AddServerHeader = false;
                    options.Limits.MaxRequestBodySize = null;
                    options.Limits.MinRequestBodyDataRate = null;
                    options.Limits.MinResponseDataRate = null;
                    options.Limits.MaxConcurrentConnections = null;
                });

                WebApplication app = builder.Build();
                app.UseWebSockets();
                app.Run(HandleAsync);
                await app.StartAsync(token).ConfigureAwait(false);
                _App = app;
            }
            finally
            {
                _Lock.Release();
            }
        }

        /// <inheritdoc />
        public async Task StopAsync(CancellationToken token)
        {
            await _Lock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_App == null) return;
                WebApplication app = _App;
                _App = null;

                // A short shutdown window: in-flight requests are aborted rather than drained, as when an origin dies.
                using (CancellationTokenSource stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50)))
                {
                    try
                    {
                        await app.StopAsync(stopCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
                await app.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _Lock.Release();
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
            _Lock.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task HandleAsync(HttpContext ctx)
        {
            if (!Activity.Enabled)
            {
                await HandleCoreAsync(ctx).ConfigureAwait(false);
                return;
            }

            DateTime startUtc = DateTime.UtcNow;
            long start = Stopwatch.GetTimestamp();
            try
            {
                await HandleCoreAsync(ctx).ConfigureAwait(false);
            }
            finally
            {
                bool health = String.Equals(ctx.Request.Path.Value, StubProtocol.HealthPath, StringComparison.Ordinal);
                Activity.Record(startUtc, Stopwatch.GetElapsedTime(start).TotalMilliseconds, health);
            }
        }

        private async Task HandleCoreAsync(HttpContext ctx)
        {
            Interlocked.Increment(ref _Served);
            CancellationToken token = ctx.RequestAborted;
            ctx.Response.Headers[StubProtocol.StubIdHeader] = Id;
            ctx.Response.Headers[StubProtocol.StubGroupHeader] = GroupId;

            if (ctx.WebSockets.IsWebSocketRequest)
            {
                await EchoWebSocketAsync(ctx, token).ConfigureAwait(false);
                return;
            }

            string path = ctx.Request.Path.Value ?? "/";
            if (String.Equals(path, StubProtocol.HealthPath, StringComparison.Ordinal))
            {
                await WriteSmallAsync(ctx, token).ConfigureAwait(false);
                return;
            }

            string op = ctx.Request.Query["op"].ToString();
            if (String.Equals(op, StubProtocol.OpDownload, StringComparison.Ordinal))
            {
                long size = ParseLong(ctx.Request.Query["size"].ToString(), 0);
                ulong seed = UInt64.TryParse(ctx.Request.Query["seed"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong parsed) ? parsed : 0;
                bool chunked = ctx.Request.Query["chunked"].ToString() == "1";
                ctx.Response.ContentType = "application/octet-stream";
                if (!chunked) ctx.Response.ContentLength = size;
                await PayloadGenerator.WriteAsync(ctx.Response.Body, size, seed, token).ConfigureAwait(false);
                return;
            }

            if (String.Equals(op, StubProtocol.OpUpload, StringComparison.Ordinal))
            {
                long length = 0;
                string hex;
                using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    byte[] buffer = new byte[PayloadGenerator.ChunkSize];
                    int read;
                    while ((read = await ctx.Request.Body.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        length += read;
                    }
                    hex = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                }
                byte[] answer = Encoding.ASCII.GetBytes(StubProtocol.UploadAnswer(length, hex));
                ctx.Response.ContentType = "text/plain";
                ctx.Response.ContentLength = answer.Length;
                await ctx.Response.Body.WriteAsync(answer, token).ConfigureAwait(false);
                return;
            }

            if (String.Equals(op, StubProtocol.OpEcho, StringComparison.Ordinal))
            {
                using (MemoryStream body = new MemoryStream())
                {
                    await ctx.Request.Body.CopyToAsync(body, token).ConfigureAwait(false);
                    ctx.Response.ContentType = "application/octet-stream";
                    ctx.Response.ContentLength = body.Length;
                    await ctx.Response.Body.WriteAsync(body.GetBuffer().AsMemory(0, (int)body.Length), token).ConfigureAwait(false);
                }
                return;
            }

            await WriteSmallAsync(ctx, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Accept a WebSocket upgrade (the identity headers go out with the 101) and echo every message, whole and with
        /// its type, until the client closes.
        /// </summary>
        private static async Task EchoWebSocketAsync(HttpContext ctx, CancellationToken token)
        {
            using (WebSocket socket = await ctx.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false))
            {
                byte[] buffer = new byte[64 * 1024];
                try
                {
                    while (socket.State == WebSocketState.Open)
                    {
                        int length = 0;
                        WebSocketReceiveResult result;
                        do
                        {
                            if (length == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
                            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), token).ConfigureAwait(false);
                            length += result.Count;
                        }
                        while (!result.EndOfMessage && result.MessageType != WebSocketMessageType.Close);

                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, token).ConfigureAwait(false);
                            return;
                        }
                        await socket.SendAsync(new ArraySegment<byte>(buffer, 0, length), result.MessageType, true, token).ConfigureAwait(false);
                    }
                }
                catch (WebSocketException)
                {
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        private static async Task WriteSmallAsync(HttpContext ctx, CancellationToken token)
        {
            ctx.Response.ContentType = "text/plain";
            ctx.Response.ContentLength = _SmallBody.Length;
            await ctx.Response.Body.WriteAsync(_SmallBody, token).ConfigureAwait(false);
        }

        private static long ParseLong(string text, long defaultValue)
        {
            return Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) && value >= 0 ? value : defaultValue;
        }

        #endregion
    }
}
