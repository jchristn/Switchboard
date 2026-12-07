#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Net;
    using System.Net.Http;
    using System.Threading;

    /// <summary>
    /// Pooled <see cref="HttpClient"/> instances for proxied requests, one per origin and connection
    /// configuration. Each client uses a <see cref="SocketsHttpHandler"/> that does not follow redirects
    /// (redirects are relayed to the client), does not keep a cookie jar (cookies pass through as headers),
    /// and recycles pooled connections every <c>DnsRefreshSeconds</c> so host names are re-resolved.
    /// Thread-safe.
    /// </summary>
    public class OriginHttpClientCache : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Number of cached clients.
        /// </summary>
        public int Count
        {
            get => _Clients.Count;
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, Lazy<HttpClient>> _Clients = new ConcurrentDictionary<string, Lazy<HttpClient>>(StringComparer.Ordinal);
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OriginHttpClientCache()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Get (or create) the client for an origin.
        /// </summary>
        /// <param name="origin">Origin.</param>
        /// <param name="connectTimeoutMs">Connect timeout in milliseconds; zero or less means none.</param>
        /// <returns>Client; never null. Do not dispose it.</returns>
        /// <exception cref="ArgumentNullException">Thrown when origin is null.</exception>
        /// <exception cref="ObjectDisposedException">Thrown after disposal.</exception>
        public HttpClient Get(OriginServer origin, int connectTimeoutMs)
        {
            ArgumentNullException.ThrowIfNull(origin);
            ObjectDisposedException.ThrowIf(_Disposed, this);

            OriginConnectionSettings c = origin.Connection;
            string key = BuildKey(origin.Identifier, c, connectTimeoutMs);
            string hostname = origin.Hostname;
            Lazy<HttpClient> lazy = _Clients.GetOrAdd(key, _ => new Lazy<HttpClient>(() => Create(c, connectTimeoutMs, hostname), LazyThreadSafetyMode.ExecutionAndPublication));
            try
            {
                return lazy.Value;
            }
            catch (OriginTlsException)
            {
                // Lazy keeps the exception; drop it so a fixed certificate file is read on the next request.
                _Clients.TryRemove(new System.Collections.Generic.KeyValuePair<string, Lazy<HttpClient>>(key, lazy));
                throw;
            }
        }

        /// <summary>
        /// Build the handler settings for an origin, exposed for verification.
        /// </summary>
        /// <param name="settings">Connection settings.</param>
        /// <param name="connectTimeoutMs">Connect timeout in milliseconds; zero or less means none.</param>
        /// <param name="hostname">The origin's hostname, the TLS server name unless Tls.ServerName is set; null when unknown.</param>
        /// <returns>A configured handler. The caller owns it.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        /// <exception cref="OriginTlsException">Thrown when a certificate file in Tls cannot be read.</exception>
        public static SocketsHttpHandler CreateHandler(OriginConnectionSettings settings, int connectTimeoutMs, string? hostname = null)
        {
            ArgumentNullException.ThrowIfNull(settings);
            SocketsHttpHandler handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None,
                PooledConnectionLifetime = settings.DnsRefreshSeconds > 0 ? TimeSpan.FromSeconds(settings.DnsRefreshSeconds) : Timeout.InfiniteTimeSpan,
                PooledConnectionIdleTimeout = TimeSpan.FromSeconds(settings.IdleConnectionSeconds),
                MaxConnectionsPerServer = settings.MaxConnections > 0 ? settings.MaxConnections : Int32.MaxValue,
                ConnectTimeout = connectTimeoutMs > 0 ? TimeSpan.FromMilliseconds(connectTimeoutMs) : Timeout.InfiniteTimeSpan,
                Expect100ContinueTimeout = TimeSpan.Zero,
                // Never read the rest of a response nobody will use: disposing one that was not read to the end (a
                // client that disconnected mid-stream) closes the origin connection at once, so the origin sees
                // the disconnect, instead of draining up to 1 MB or 2 seconds of it to reuse the connection.
                MaxResponseDrainSize = 0
            };
            ApplyTls(handler, settings.Tls, hostname);
            return handler;
        }

        /// <summary>
        /// Apply an origin's TLS settings to a handler. Defaults leave the handler's TLS options untouched.
        /// </summary>
        /// <param name="handler">Handler.</param>
        /// <param name="tls">TLS settings.</param>
        /// <param name="hostname">The origin's hostname; null when unknown.</param>
        /// <exception cref="OriginTlsException">Thrown when a certificate file cannot be read.</exception>
        public static void ApplyTls(SocketsHttpHandler handler, OriginTlsSettings? tls, string? hostname)
        {
            ArgumentNullException.ThrowIfNull(handler);
            if (tls == null || tls.IsDefault) return;
            OriginTls.Apply(handler.SslOptions, tls, hostname ?? "");
            // An empty TargetHost lets the handler use the request's host, as without settings.
            if (tls.ServerName == null) handler.SslOptions.TargetHost = null;
        }

        /// <summary>
        /// Remove clients for origins that no longer exist or whose settings changed. Removed clients are
        /// disposed after a grace period so in-flight requests complete.
        /// </summary>
        /// <param name="liveKeyPrefixes">Origin identifiers still configured; may be null (clears all).</param>
        public void Prune(System.Collections.Generic.ICollection<string>? liveKeyPrefixes)
        {
            foreach (string key in _Clients.Keys)
            {
                string id = key.Substring(0, key.IndexOf('\u0001') < 0 ? key.Length : key.IndexOf('\u0001'));
                if (liveKeyPrefixes != null && liveKeyPrefixes.Contains(id)) continue;
                if (_Clients.TryRemove(key, out Lazy<HttpClient>? removed) && removed.IsValueCreated)
                {
                    HttpClient client = removed.Value;
                    _ = System.Threading.Tasks.Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => client.Dispose(), System.Threading.Tasks.TaskScheduler.Default);
                }
            }
        }

        /// <summary>
        /// Dispose all clients.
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
        /// <param name="disposing">True when disposing managed resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_Disposed) return;
            if (disposing)
            {
                foreach (Lazy<HttpClient> lazy in _Clients.Values)
                {
                    if (lazy.IsValueCreated) lazy.Value.Dispose();
                }
                _Clients.Clear();
            }
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private static string BuildKey(string originId, OriginConnectionSettings c, int connectTimeoutMs)
        {
            return originId + "\u0001" + c.DnsRefreshSeconds + "|" + c.IdleConnectionSeconds + "|" + c.MaxConnections + "|" + Math.Max(0, connectTimeoutMs) + "|" + OriginTls.Key(c.Tls);
        }

        private static HttpClient Create(OriginConnectionSettings settings, int connectTimeoutMs, string hostname)
        {
            return new HttpClient(CreateHandler(settings, connectTimeoutMs, hostname), true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        #endregion
    }
}
