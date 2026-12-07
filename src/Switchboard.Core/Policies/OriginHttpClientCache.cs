#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Authentication;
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
            IPAddress? address = origin.Address;
            Lazy<HttpClient> lazy = _Clients.GetOrAdd(key, _ => new Lazy<HttpClient>(() => Create(c, connectTimeoutMs, hostname, address), LazyThreadSafetyMode.ExecutionAndPublication));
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
        /// Get (or create) the client for requests to an https origin whose <c>Host</c> header is not the origin's
        /// own name (an endpoint with <c>PreserveHost</c>, or a request header rule that sets <c>Host</c>). The
        /// handler takes the TLS server name from the <c>Host</c> header, so this client makes the TLS connection
        /// itself (see <see cref="CreateOwnTlsHandler"/>): send it requests with an <c>http</c> URI, which the handler
        /// then treats as cleartext, and the origin's server name is used for SNI and the certificate check whatever
        /// the <c>Host</c>. HTTP/2 needs <see cref="HttpVersionPolicy.RequestVersionExact"/>; HTTP/3 is not
        /// available on this client. One pool per origin, shared by every <c>Host</c>.
        /// </summary>
        /// <param name="origin">Origin.</param>
        /// <param name="connectTimeoutMs">Connect timeout in milliseconds, including the TLS handshake; zero or less means none.</param>
        /// <returns>Client; never null. Do not dispose it.</returns>
        /// <exception cref="ArgumentNullException">Thrown when origin is null.</exception>
        /// <exception cref="ObjectDisposedException">Thrown after disposal.</exception>
        /// <exception cref="OriginTlsException">Thrown when a certificate file in Tls cannot be read.</exception>
        public HttpClient GetOwnTls(OriginServer origin, int connectTimeoutMs)
        {
            ArgumentNullException.ThrowIfNull(origin);
            ObjectDisposedException.ThrowIf(_Disposed, this);

            OriginConnectionSettings c = origin.Connection;
            string key = BuildKey(origin.Identifier, c, connectTimeoutMs) + "|own-tls";
            string hostname = origin.Hostname;
            IPAddress? address = origin.Address;
            Lazy<HttpClient> lazy = _Clients.GetOrAdd(key, _ => new Lazy<HttpClient>(() => new HttpClient(CreateOwnTlsHandler(c, connectTimeoutMs, hostname, address), true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            }, LazyThreadSafetyMode.ExecutionAndPublication));
            try
            {
                return lazy.Value;
            }
            catch (OriginTlsException)
            {
                _Clients.TryRemove(new System.Collections.Generic.KeyValuePair<string, Lazy<HttpClient>>(key, lazy));
                throw;
            }
        }

        /// <summary>
        /// Build a handler whose connections are TLS connections made by Switchboard rather than by the handler: the
        /// <see cref="SocketsHttpHandler.ConnectCallback"/> connects and authenticates with the origin's TLS settings
        /// (<c>Tls.ServerName</c>, else the hostname, for SNI and the certificate check; the trusted CA; the client
        /// certificate). ALPN offers <c>h2</c> when the handler opens an HTTP/2 connection (request version 2.0 with
        /// <see cref="HttpVersionPolicy.RequestVersionExact"/> or <see cref="HttpVersionPolicy.RequestVersionOrHigher"/>),
        /// else <c>http/1.1</c>. Requests sent through it must use an <c>http</c> URI.
        /// </summary>
        /// <param name="settings">Connection settings.</param>
        /// <param name="connectTimeoutMs">Connect timeout in milliseconds, including the TLS handshake; zero or less means none.</param>
        /// <param name="hostname">The origin's hostname, the TLS server name unless Tls.ServerName is set.</param>
        /// <param name="address">For an instance expanded from DNS, the address to connect to instead of resolving the
        /// hostname; null (the default) resolves the hostname.</param>
        /// <returns>A configured handler. The caller owns it.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings or hostname is null.</exception>
        /// <exception cref="OriginTlsException">Thrown when a certificate file in Tls cannot be read.</exception>
        public static SocketsHttpHandler CreateOwnTlsHandler(OriginConnectionSettings settings, int connectTimeoutMs, string hostname, IPAddress? address = null)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(hostname);
            SocketsHttpHandler handler = CreateHandler(settings, connectTimeoutMs, null);
            handler.SslOptions = new SslClientAuthenticationOptions();

            // Read the certificate files now, so a bad file fails here (and is retried) rather than on each connection.
            SslClientAuthenticationOptions template = new SslClientAuthenticationOptions();
            OriginTls.Apply(template, settings.Tls, hostname);

            handler.ConnectCallback = async (context, token) =>
            {
                Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    if (address != null) await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token).ConfigureAwait(false);
                    else await socket.ConnectAsync(context.DnsEndPoint, token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    socket.Dispose();
                    throw;
                }

                HttpRequestMessage request = context.InitialRequestMessage;
                bool http2 = request.Version.Major >= 2 && request.VersionPolicy != HttpVersionPolicy.RequestVersionOrLower;
                SslStream ssl = new SslStream(new NetworkStream(socket, true), false);
                try
                {
                    SslClientAuthenticationOptions options = new SslClientAuthenticationOptions
                    {
                        TargetHost = template.TargetHost,
                        RemoteCertificateValidationCallback = template.RemoteCertificateValidationCallback,
                        ClientCertificates = template.ClientCertificates,
                        LocalCertificateSelectionCallback = template.LocalCertificateSelectionCallback,
                        ApplicationProtocols = new List<SslApplicationProtocol> { http2 ? SslApplicationProtocol.Http2 : SslApplicationProtocol.Http11 }
                    };
                    await ssl.AuthenticateAsClientAsync(options, token).ConfigureAwait(false);
                    if (http2 && ssl.NegotiatedApplicationProtocol != SslApplicationProtocol.Http2)
                        throw new AuthenticationException("The origin did not negotiate HTTP/2 (ALPN h2) with " + template.TargetHost + ".");
                    return ssl;
                }
                catch (Exception)
                {
                    await ssl.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            };
            return handler;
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
        /// Make a handler connect to one address instead of resolving the request's host, for an instance expanded
        /// from DNS. The request's host still names the TLS server (SNI and certificate check) and the <c>Host</c>
        /// header, so the instance is reached under the origin's hostname.
        /// </summary>
        /// <param name="handler">Handler. Cannot be null.</param>
        /// <param name="address">Address to connect to. Cannot be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static void PinAddress(SocketsHttpHandler handler, IPAddress address)
        {
            ArgumentNullException.ThrowIfNull(handler);
            ArgumentNullException.ThrowIfNull(address);
            handler.ConnectCallback = async (context, token) =>
            {
                Socket socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token).ConfigureAwait(false);
                    return new NetworkStream(socket, true);
                }
                catch (Exception)
                {
                    socket.Dispose();
                    throw;
                }
            };
        }

        /// <summary>
        /// Remove the pooled clients of one origin (for example an expanded instance whose address left DNS). Removed
        /// clients are disposed after a grace period so requests still using them complete.
        /// </summary>
        /// <param name="originIdentifier">Origin or instance identifier. Null or empty removes nothing.</param>
        public void Remove(string? originIdentifier)
        {
            if (String.IsNullOrEmpty(originIdentifier)) return;
            string prefix = originIdentifier + "\u0001";
            foreach (string key in _Clients.Keys)
            {
                if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (_Clients.TryRemove(key, out Lazy<HttpClient>? removed) && removed.IsValueCreated)
                {
                    HttpClient client = removed.Value;
                    _ = System.Threading.Tasks.Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => client.Dispose(), System.Threading.Tasks.TaskScheduler.Default);
                }
            }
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

        private static HttpClient Create(OriginConnectionSettings settings, int connectTimeoutMs, string hostname, IPAddress? address)
        {
            SocketsHttpHandler handler = CreateHandler(settings, connectTimeoutMs, hostname);
            if (address != null) PinAddress(handler, address);
            return new HttpClient(handler, true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        #endregion
    }
}
