#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Sends forward authentication subrequests (<see cref="ForwardAuthSettings"/>) and keeps the optional success cache.
    /// Subrequests go through pooled <see cref="HttpClient"/>s, one per service scheme, authority, TLS settings, and
    /// timeout, built like origin pools (<see cref="OriginHttpClientCache.CreateHandler"/>: no redirects followed, no
    /// cookies kept, the service's <c>Tls</c> applied). Thread-safe.
    /// </summary>
    public class ForwardAuthenticator : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Most body bytes of a denial relayed to the client: 65,536. A longer body is cut.
        /// </summary>
        public const int MaxRelayedBodyBytes = 65536;

        /// <summary>
        /// Headers of a denial relayed to the client: <c>Content-Type</c>, <c>Location</c>, <c>WWW-Authenticate</c>,
        /// <c>Set-Cookie</c>, and <c>Retry-After</c>.
        /// </summary>
        public static readonly IReadOnlyList<string> RelayedResponseHeaders = new List<string>
        {
            "Content-Type",
            "Location",
            "WWW-Authenticate",
            "Set-Cookie",
            "Retry-After"
        };

        /// <summary>
        /// Headers Switchboard sets on every subrequest, replacing client values of the same name:
        /// <c>X-Forwarded-Method</c>, <c>X-Forwarded-Proto</c>, <c>X-Forwarded-Host</c>, <c>X-Forwarded-Uri</c>, and
        /// <c>X-Forwarded-For</c>.
        /// </summary>
        public static readonly IReadOnlyList<string> ForwardedHeaders = new List<string>
        {
            "X-Forwarded-Method",
            "X-Forwarded-Proto",
            "X-Forwarded-Host",
            "X-Forwarded-Uri",
            "X-Forwarded-For"
        };

        /// <summary>
        /// Number of entries in the success cache.
        /// </summary>
        public int CacheCount
        {
            get => _Cache.Count;
        }

        #endregion

        #region Private-Members

        private static readonly HashSet<string> _NeverSent = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Host",
            "Content-Length",
            "Content-Type",
            "Expect"
        };

        private readonly ConcurrentDictionary<string, Lazy<HttpClient>> _Clients = new ConcurrentDictionary<string, Lazy<HttpClient>>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, CacheEntry> _Cache = new ConcurrentDictionary<string, CacheEntry>(StringComparer.Ordinal);
        private readonly Func<DateTime> _Clock;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ForwardAuthenticator() : this(null)
        {
        }

        /// <summary>
        /// Instantiate with a clock for the success cache.
        /// </summary>
        /// <param name="clock">Returns the current UTC time; null uses <see cref="DateTime.UtcNow"/>.</param>
        public ForwardAuthenticator(Func<DateTime>? clock)
        {
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check a request with the forward authentication service, or reuse a cached success.
        /// </summary>
        /// <param name="facts">Request facts: method, scheme, host, port, headers, cookies, client addresses, request ID.</param>
        /// <param name="uri">The request's path and query as the client sent them (sent as <c>X-Forwarded-Uri</c>).</param>
        /// <param name="settings">Forward authentication settings.</param>
        /// <param name="endpointId">Endpoint identifier, part of the cache key.</param>
        /// <param name="token">Cancellation token (the client's request).</param>
        /// <returns>Result; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when facts or settings is null.</exception>
        /// <exception cref="ObjectDisposedException">Thrown after disposal.</exception>
        public async Task<ForwardAuthResult> AuthenticateAsync(
            RequestFacts facts,
            string? uri,
            ForwardAuthSettings settings,
            string? endpointId,
            CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(facts);
            ArgumentNullException.ThrowIfNull(settings);
            ObjectDisposedException.ThrowIf(_Disposed, this);

            if (!TryParseUrl(settings.Url, out Uri? url) || url == null)
                return new ForwardAuthResult { Outcome = ForwardAuthOutcomeEnum.Unavailable, Error = "invalid_url" };

            string? cacheKey = null;
            if (settings.CacheTtlSeconds > 0)
            {
                string? credential = CacheCredential(facts, settings);
                if (credential != null)
                {
                    cacheKey = BuildCacheKey(endpointId, url, credential);
                    if (_Cache.TryGetValue(cacheKey, out CacheEntry? entry))
                    {
                        if (entry.ExpiresUtc > _Clock())
                        {
                            return new ForwardAuthResult
                            {
                                Outcome = ForwardAuthOutcomeEnum.Allowed,
                                StatusCode = entry.StatusCode,
                                CopyHeaders = Copy(entry.CopyHeaders),
                                Identity = entry.Identity,
                                FromCache = true
                            };
                        }

                        _Cache.TryRemove(cacheKey, out _);
                    }
                }
            }

            Stopwatch watch = Stopwatch.StartNew();
            ForwardAuthResult result;
            using (CancellationTokenSource timeout = new CancellationTokenSource(settings.TimeoutMs))
            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token))
            {
                try
                {
                    HttpClient client = GetClient(url, settings);
                    using (HttpRequestMessage request = BuildRequest(facts, uri, settings, url))
                    using (HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false))
                    {
                        int status = (int)response.StatusCode;
                        if (status >= 200 && status <= 299)
                        {
                            result = new ForwardAuthResult
                            {
                                Outcome = ForwardAuthOutcomeEnum.Allowed,
                                StatusCode = status,
                                CopyHeaders = SelectCopiedHeaders(response, settings),
                                Identity = ReadIdentity(response, settings)
                            };
                        }
                        else
                        {
                            byte[] body = request.Method == HttpMethod.Head
                                ? Array.Empty<byte>()
                                : await ReadBoundedAsync(response, linked.Token).ConfigureAwait(false);
                            result = new ForwardAuthResult
                            {
                                Outcome = ForwardAuthOutcomeEnum.Denied,
                                StatusCode = status,
                                Body = body,
                                RelayHeaders = SelectRelayedHeaders(response)
                            };
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    result = new ForwardAuthResult { Outcome = ForwardAuthOutcomeEnum.Unavailable, Error = "cancelled" };
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    result = new ForwardAuthResult { Outcome = ForwardAuthOutcomeEnum.TimedOut, Error = "timeout" };
                }
                catch (Exception e) when (e is HttpRequestException || e is IOException || e is OriginTlsException || e is InvalidOperationException || e is OperationCanceledException)
                {
                    result = new ForwardAuthResult
                    {
                        Outcome = timeout.IsCancellationRequested ? ForwardAuthOutcomeEnum.TimedOut : ForwardAuthOutcomeEnum.Unavailable,
                        Error = e.GetType().Name
                    };
                }
            }

            watch.Stop();
            result.Duration = watch.Elapsed;

            if (cacheKey != null && result.Outcome == ForwardAuthOutcomeEnum.Allowed)
            {
                if (_Cache.Count >= settings.CacheMaxEntries) _Cache.Clear();
                _Cache[cacheKey] = new CacheEntry
                {
                    ExpiresUtc = _Clock().AddSeconds(settings.CacheTtlSeconds),
                    StatusCode = result.StatusCode,
                    CopyHeaders = Copy(result.CopyHeaders),
                    Identity = result.Identity
                };
            }

            return result;
        }

        /// <summary>
        /// Build the subrequest: the configured method to the URL, the allow-listed client headers (hop-by-hop, framing,
        /// and <c>Host</c> are never sent), then <see cref="ForwardedHeaders"/> from the request facts and
        /// <c>x-sb-request-id</c>. No body is sent.
        /// </summary>
        /// <param name="facts">Request facts.</param>
        /// <param name="uri">Path and query as the client sent them; null sends the facts' path.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="url">The service URL.</param>
        /// <returns>The request. The caller owns it.</returns>
        /// <exception cref="ArgumentNullException">Thrown when facts, settings, or url is null.</exception>
        public static HttpRequestMessage BuildRequest(RequestFacts facts, string? uri, ForwardAuthSettings settings, Uri url)
        {
            ArgumentNullException.ThrowIfNull(facts);
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(url);

            HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(settings.Method), url);
            HashSet<string> forwarded = new HashSet<string>(ForwardedHeaders, StringComparer.OrdinalIgnoreCase);
            HashSet<string> sent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string raw in settings.RequestHeaders)
            {
                if (String.IsNullOrWhiteSpace(raw)) continue;
                string name = raw.Trim();
                if (!sent.Add(name)) continue;
                if (forwarded.Contains(name) || _NeverSent.Contains(name) || HeaderRuleApplier.IsProtected(name)) continue;
                if (name.Equals(Constants.RequestIdHeader, StringComparison.OrdinalIgnoreCase)) continue;
                string[]? values = facts.Headers.GetValues(name);
                if (values == null) continue;
                foreach (string value in values)
                {
                    if (value == null) continue;
                    request.Headers.TryAddWithoutValidation(name, Clean(value));
                }
            }

            request.Headers.TryAddWithoutValidation("X-Forwarded-Method", facts.Method);
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", facts.Scheme);
            if (!String.IsNullOrEmpty(facts.Host)) request.Headers.TryAddWithoutValidation("X-Forwarded-Host", HostValue(facts));
            request.Headers.TryAddWithoutValidation("X-Forwarded-Uri", Clean(String.IsNullOrEmpty(uri) ? facts.Path : uri));
            string? forwardedFor = String.IsNullOrEmpty(facts.TrustedForwardedFor)
                ? facts.PeerIp
                : (String.IsNullOrEmpty(facts.PeerIp) ? facts.TrustedForwardedFor : facts.TrustedForwardedFor + ", " + facts.PeerIp);
            if (!String.IsNullOrEmpty(forwardedFor)) request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
            if (!String.IsNullOrEmpty(facts.RequestId)) request.Headers.TryAddWithoutValidation(Constants.RequestIdHeader, facts.RequestId);
            return request;
        }

        /// <summary>
        /// The headers of <see cref="ForwardAuthSettings.ResponseHeaders"/> in a service answer, every value kept, line
        /// breaks removed.
        /// </summary>
        /// <param name="response">Service answer.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>Headers to set on the origin request; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static NameValueCollection SelectCopiedHeaders(HttpResponseMessage response, ForwardAuthSettings settings)
        {
            ArgumentNullException.ThrowIfNull(response);
            ArgumentNullException.ThrowIfNull(settings);
            NameValueCollection ret = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            foreach (string raw in settings.ResponseHeaders)
            {
                if (String.IsNullOrWhiteSpace(raw)) continue;
                string name = raw.Trim();
                if (ret.GetValues(name) != null || !IsCopyable(name)) continue;
                foreach (string value in HeaderValues(response, name))
                    ret.Add(name, Clean(value));
            }
            return ret;
        }

        /// <summary>
        /// Whether a header name may be copied from the service onto the origin request: a valid token that is not a
        /// hop-by-hop or framing header and not <c>Host</c>.
        /// </summary>
        /// <param name="name">Header name; may be null.</param>
        /// <returns>True when copyable.</returns>
        public static bool IsCopyable(string? name)
        {
            if (!PolicyValidator.IsToken(name)) return false;
            string n = name!.Trim();
            if (HeaderRuleApplier.IsProtected(n)) return false;
            return !n.Equals("Host", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Every header name a client must not supply for an endpoint with forward authentication: the copied
        /// <see cref="ForwardAuthSettings.ResponseHeaders"/> and the <see cref="ForwardAuthSettings.IdentityHeader"/>.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>Names, case-insensitive; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public static HashSet<string> ProtectedRequestHeaders(ForwardAuthSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            HashSet<string> ret = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in settings.ResponseHeaders)
            {
                if (!String.IsNullOrWhiteSpace(name)) ret.Add(name.Trim());
            }
            if (settings.IdentityHeader != null) ret.Add(settings.IdentityHeader);
            return ret;
        }

        /// <summary>
        /// The credential that keys the success cache: the value of <see cref="ForwardAuthSettings.CacheKeyHeader"/>,
        /// else of <see cref="ForwardAuthSettings.CacheKeyCookie"/>.
        /// </summary>
        /// <param name="facts">Request facts.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>The credential, or null when the request carries neither.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static string? CacheCredential(RequestFacts facts, ForwardAuthSettings settings)
        {
            ArgumentNullException.ThrowIfNull(facts);
            ArgumentNullException.ThrowIfNull(settings);
            if (settings.CacheKeyHeader != null)
            {
                string? value = facts.Headers.Get(settings.CacheKeyHeader);
                if (!String.IsNullOrWhiteSpace(value)) return "h:" + value.Trim();
            }
            if (settings.CacheKeyCookie != null && facts.Cookies.TryGetValue(settings.CacheKeyCookie, out string? cookie) && !String.IsNullOrEmpty(cookie))
                return "c:" + cookie;
            return null;
        }

        /// <summary>
        /// Parse the service URL: absolute http or https.
        /// </summary>
        /// <param name="value">URL; may be null.</param>
        /// <param name="url">Parsed URL, or null.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParseUrl(string? value, out Uri? url)
        {
            url = null;
            if (String.IsNullOrWhiteSpace(value)) return false;
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? parsed)) return false;
            if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return false;
            if (!String.IsNullOrEmpty(parsed.UserInfo)) return false;
            url = parsed;
            return true;
        }

        /// <summary>
        /// Empty the success cache, for example after sessions were revoked.
        /// </summary>
        public void ClearCache()
        {
            _Cache.Clear();
        }

        /// <summary>
        /// Dispose the pooled clients.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Dispose.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Dispose()"/>.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_Disposed) return;
            _Disposed = true;
            if (!disposing) return;

            foreach (Lazy<HttpClient> client in _Clients.Values)
            {
                if (client.IsValueCreated) client.Value.Dispose();
            }
            _Clients.Clear();
            _Cache.Clear();
        }

        #endregion

        #region Private-Methods

        private HttpClient GetClient(Uri url, ForwardAuthSettings settings)
        {
            string key = url.Scheme + "://" + url.Authority + "\u0001" + OriginTls.Key(settings.Tls) + "\u0001" + settings.TimeoutMs.ToString(CultureInfo.InvariantCulture);
            Lazy<HttpClient> lazy = _Clients.GetOrAdd(key, _ => new Lazy<HttpClient>(() =>
            {
                OriginConnectionSettings connection = new OriginConnectionSettings { Tls = settings.Tls };
                SocketsHttpHandler handler = OriginHttpClientCache.CreateHandler(connection, settings.TimeoutMs, url.Host);
                return new HttpClient(handler, true) { Timeout = Timeout.InfiniteTimeSpan };
            }, LazyThreadSafetyMode.ExecutionAndPublication));

            try
            {
                return lazy.Value;
            }
            catch (OriginTlsException)
            {
                // A certificate file that cannot be read now may be fixed later; do not keep the failure.
                _Clients.TryRemove(key, out _);
                throw;
            }
        }

        private static string BuildCacheKey(string? endpointId, Uri url, string credential)
        {
            byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(credential));
            return (endpointId ?? "") + "\u0001" + url.AbsoluteUri + "\u0001" + Convert.ToHexString(digest);
        }

        private static string? ReadIdentity(HttpResponseMessage response, ForwardAuthSettings settings)
        {
            if (settings.IdentityHeader == null) return null;
            string? value = HeaderValues(response, settings.IdentityHeader).FirstOrDefault(v => !String.IsNullOrWhiteSpace(v));
            if (value == null) return null;
            value = Clean(value).Trim();
            return value.Length == 0 ? null : value;
        }

        private static NameValueCollection SelectRelayedHeaders(HttpResponseMessage response)
        {
            NameValueCollection ret = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            foreach (string name in RelayedResponseHeaders)
            {
                foreach (string value in HeaderValues(response, name))
                    ret.Add(name, Clean(value));
            }
            return ret;
        }

        private static IEnumerable<string> HeaderValues(HttpResponseMessage response, string name)
        {
            if (response.Headers.NonValidated.TryGetValues(name, out System.Net.Http.Headers.HeaderStringValues values))
            {
                foreach (string v in values) yield return v;
            }
            else if (response.Content != null && response.Content.Headers.NonValidated.TryGetValues(name, out System.Net.Http.Headers.HeaderStringValues contentValues))
            {
                foreach (string v in contentValues) yield return v;
            }
        }

        private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, CancellationToken token)
        {
            if (response.Content == null) return Array.Empty<byte>();
            using (Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                while (ms.Length < MaxRelayedBodyBytes)
                {
                    int want = (int)Math.Min(buffer.Length, MaxRelayedBodyBytes - ms.Length);
                    int read = await stream.ReadAsync(buffer.AsMemory(0, want), token).ConfigureAwait(false);
                    if (read <= 0) break;
                    ms.Write(buffer, 0, read);
                }
                return ms.ToArray();
            }
        }

        private static string HostValue(RequestFacts facts)
        {
            string host = facts.Host!;
            if (host.Contains(':') && !host.StartsWith("[", StringComparison.Ordinal)) host = "[" + host + "]";
            if (!facts.Port.HasValue) return host;
            bool defaultPort = (facts.Scheme == "https" && facts.Port.Value == 443) || (facts.Scheme == "http" && facts.Port.Value == 80);
            return defaultPort ? host : host + ":" + facts.Port.Value.ToString(CultureInfo.InvariantCulture);
        }

        private static string Clean(string value)
        {
            return value.IndexOf('\r') < 0 && value.IndexOf('\n') < 0 ? value : value.Replace("\r", "").Replace("\n", "");
        }

        private static NameValueCollection Copy(NameValueCollection source)
        {
            NameValueCollection ret = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            ret.Add(source);
            return ret;
        }

        #endregion

        #region Private-Classes

        private class CacheEntry
        {
            public DateTime ExpiresUtc = DateTime.MinValue;
            public int StatusCode = 200;
            public NameValueCollection CopyHeaders = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            public string? Identity = null;
        }

        #endregion
    }
}
