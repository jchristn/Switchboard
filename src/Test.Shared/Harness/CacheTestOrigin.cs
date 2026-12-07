#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Concurrent;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// An origin for response cache tests. Every request except <c>GET /</c> (health) is counted per path and query,
    /// and a GET's body is <c>n={count}</c> for that path and query, so a test can tell whether the origin answered.
    /// Query parameters shape the response:
    /// <list type="bullet">
    /// <item><c>cc</c>: Cache-Control value. <c>etag</c>: ETag (quoted for you); <c>etag=count</c> makes it <c>v{count}</c>,
    /// a new version on every request. <c>lm</c>: Last-Modified, seconds before the origin started (so it is the same
    /// on every request). <c>expires</c>: Expires, seconds from now (negative for the past). <c>vary</c>: Vary value.</item>
    /// <item><c>cookie=1</c>: a Set-Cookie header. <c>status</c>: status code. <c>size</c>: pad the body to this many
    /// bytes. <c>type</c>: content type (default <c>text/plain</c>). <c>delay</c>: milliseconds before answering.
    /// <c>chunked=1</c>: a chunked (streamed) body.</item>
    /// </list>
    /// A GET whose <c>If-None-Match</c> equals the ETag gets 304 with the same caching headers; so does one with an
    /// <c>If-Modified-Since</c> at or after <c>lm</c>'s Last-Modified (when there is no ETag).
    /// </summary>
    public sealed class CacheTestOrigin : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Origin name, used as the origin identifier.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Port on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// When set, every request but the health check gets this status, the body <c>forced</c>, and no caching
        /// headers (after the <c>delay</c> parameter, if any), as if the origin were failing.
        /// </summary>
        public int? ForceStatus { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly Webserver _Server;
        private readonly ConcurrentDictionary<string, int> _Counts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, int> _NotModified = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _LastIfNoneMatch = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _LastIfModifiedSince = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private readonly DateTime _StartUtc = DateTime.UtcNow;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start on a free test port.
        /// </summary>
        /// <param name="name">Origin name.</param>
        public CacheTestOrigin(string name = "c1")
        {
            Name = name;
            Port = TestPorts.Next();
            _Server = new Webserver(new WebserverSettings { Hostname = "127.0.0.1", Port = Port }, HandleAsync);
            _Server.Start();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Requests the origin answered for a path and query (304s included).
        /// </summary>
        /// <param name="pathAndQuery">Path and query exactly as requested.</param>
        /// <returns>Count.</returns>
        public int Count(string pathAndQuery)
        {
            return _Counts.TryGetValue(pathAndQuery, out int n) ? n : 0;
        }

        /// <summary>
        /// 304 responses the origin sent for a path and query.
        /// </summary>
        /// <param name="pathAndQuery">Path and query.</param>
        /// <returns>Count.</returns>
        public int NotModifiedCount(string pathAndQuery)
        {
            return _NotModified.TryGetValue(pathAndQuery, out int n) ? n : 0;
        }

        /// <summary>
        /// The If-None-Match the origin last received for a path and query, or null.
        /// </summary>
        /// <param name="pathAndQuery">Path and query.</param>
        /// <returns>Value or null.</returns>
        public string? LastIfNoneMatch(string pathAndQuery)
        {
            return _LastIfNoneMatch.TryGetValue(pathAndQuery, out string? v) ? v : null;
        }

        /// <summary>
        /// The If-Modified-Since the origin last received for a path and query, or null.
        /// </summary>
        /// <param name="pathAndQuery">Path and query.</param>
        /// <returns>Value or null.</returns>
        public string? LastIfModifiedSince(string pathAndQuery)
        {
            return _LastIfModifiedSince.TryGetValue(pathAndQuery, out string? v) ? v : null;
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
            string pathAndQuery = ctx.Request.Url.RawWithQuery;
            if (ctx.Request.Method == HttpMethod.GET && ctx.Request.Url.RawWithoutQuery == "/")
            {
                await ctx.Response.Send("ok").ConfigureAwait(false);
                return;
            }

            int count = _Counts.AddOrUpdate(pathAndQuery, 1, (_, n) => n + 1);
            _LastIfNoneMatch[pathAndQuery] = ctx.Request.Headers.Get("If-None-Match") ?? "(none)";
            _LastIfModifiedSince[pathAndQuery] = ctx.Request.Headers.Get("If-Modified-Since") ?? "(none)";

            if (ctx.Request.Method != HttpMethod.GET && ctx.Request.Method != HttpMethod.HEAD)
            {
                await ctx.Response.Send("ok").ConfigureAwait(false);
                return;
            }

            string? delay = Q(ctx, "delay");
            if (delay != null) await Task.Delay(Int32.Parse(delay, CultureInfo.InvariantCulture)).ConfigureAwait(false);

            int? forced = ForceStatus;
            if (forced != null)
            {
                ctx.Response.StatusCode = forced.Value;
                await ctx.Response.Send("forced").ConfigureAwait(false);
                return;
            }

            string? etag = Q(ctx, "etag");
            if (etag == "count") etag = "v" + count;
            string? cc = Q(ctx, "cc");
            if (cc != null) ctx.Response.Headers.Add("Cache-Control", cc);
            if (etag != null) ctx.Response.Headers.Add("ETag", "\"" + etag + "\"");
            string? lm = Q(ctx, "lm");
            DateTime? lastModified = null;
            if (lm != null)
            {
                lastModified = _StartUtc.AddSeconds(-Int32.Parse(lm, CultureInfo.InvariantCulture));
                ctx.Response.Headers.Add("Last-Modified", lastModified.Value.ToString("r", CultureInfo.InvariantCulture));
            }
            string? expires = Q(ctx, "expires");
            if (expires != null) ctx.Response.Headers.Add("Expires", DateTime.UtcNow.AddSeconds(Int32.Parse(expires, CultureInfo.InvariantCulture)).ToString("r", CultureInfo.InvariantCulture));
            string? vary = Q(ctx, "vary");
            if (vary != null) ctx.Response.Headers.Add("Vary", vary);
            if (Q(ctx, "cookie") == "1") ctx.Response.Headers.Add("Set-Cookie", "session=abc; Path=/");

            string? ims = ctx.Request.Headers.Get("If-Modified-Since");
            bool imsMatches = etag == null && lastModified != null && ims != null
                && DateTime.TryParse(ims, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime since)
                && since >= lastModified.Value.AddSeconds(-1);
            if ((etag != null && ctx.Request.Headers.Get("If-None-Match") == "\"" + etag + "\"") || imsMatches)
            {
                _NotModified.AddOrUpdate(pathAndQuery, 1, (_, n) => n + 1);
                ctx.Response.StatusCode = 304;
                await ctx.Response.Send().ConfigureAwait(false);
                return;
            }

            string body = "n=" + count;
            string? size = Q(ctx, "size");
            if (size != null) body = body.PadRight(Int32.Parse(size, CultureInfo.InvariantCulture), 'x');
            string? lang = ctx.Request.Headers.Get("Accept-Language");
            if (vary != null && lang != null) body += ";lang=" + lang;

            string? status = Q(ctx, "status");
            ctx.Response.StatusCode = status != null ? Int32.Parse(status, CultureInfo.InvariantCulture) : 200;
            ctx.Response.ContentType = Q(ctx, "type") ?? "text/plain";

            if (Q(ctx, "chunked") == "1")
            {
                ctx.Response.ChunkedTransfer = true;
                await ctx.Response.SendChunk(Encoding.UTF8.GetBytes(body), true).ConfigureAwait(false);
                return;
            }

            await ctx.Response.Send(body).ConfigureAwait(false);
        }

        private static string? Q(HttpContextBase ctx, string name)
        {
            string? raw = ctx.Request.Query?.Elements?[name];
            return raw == null ? null : Uri.UnescapeDataString(raw);
        }

        #endregion
    }
}
