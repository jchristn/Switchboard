#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net;
    using System.Net.Http;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Authentication;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Pooled <see cref="HttpClient"/> instances for proxied requests, one per origin and connection
    /// configuration. Each client uses a <see cref="SocketsHttpHandler"/> that does not follow redirects
    /// (redirects are relayed to the client), does not keep a cookie jar (cookies pass through as headers),
    /// and recycles pooled connections every <c>DnsRefreshSeconds</c> so host names are re-resolved. Connections
    /// are made by the handler's <c>ConnectCallback</c> (name resolution, TCP connect, and for https the TLS
    /// handshake, with the TLS options and server name the handler would use), so each phase can be timed for
    /// analytics; HTTP/3 connections are made by the handler itself. Thread-safe.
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

        /// <summary>
        /// The analytics recorder that origin connection setups are recorded in; null records nothing. Read when a
        /// connection opens, so it may be set after clients were created. Setting a recorder also starts reading the
        /// handler's connection queue time (<see cref="Switchboard.Core.Analytics.OriginQueueTimeListener"/>), stopped
        /// when the cache is disposed.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder? Analytics
        {
            get => _Analytics;
            set
            {
                _Analytics = value;
                if (value != null && _QueueTime == null && !_Disposed) _QueueTime = new Switchboard.Core.Analytics.OriginQueueTimeListener();
            }
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, Lazy<HttpClient>> _Clients = new ConcurrentDictionary<string, Lazy<HttpClient>>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Switchboard.Core.Analytics.OriginConnectObserver> _Observers = new ConcurrentDictionary<string, Switchboard.Core.Analytics.OriginConnectObserver>(StringComparer.Ordinal);
        private Switchboard.Core.Analytics.AnalyticsRecorder? _Analytics = null;
        private Switchboard.Core.Analytics.OriginQueueTimeListener? _QueueTime = null;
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
            Switchboard.Core.Analytics.OriginConnectObserver observer = Observer(origin);
            Lazy<HttpClient> lazy = _Clients.GetOrAdd(key, _ => new Lazy<HttpClient>(() => Create(c, connectTimeoutMs, hostname, address, observer), LazyThreadSafetyMode.ExecutionAndPublication));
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
        /// itself (see <see cref="CreateOwnTlsHandler"/>), and the origin's server name is used for SNI and the
        /// certificate check whatever the <c>Host</c>. Requests keep their <c>https</c> URI. HTTP/3 is not available
        /// on this client: send requests at version 2.0 or lower without
        /// <see cref="HttpVersionPolicy.RequestVersionOrHigher"/>. One client per origin; inside it the handler keeps
        /// a connection pool per <c>Host</c> value.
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
            Switchboard.Core.Analytics.OriginConnectObserver observer = Observer(origin);
            Lazy<HttpClient> lazy = _Clients.GetOrAdd(key, _ => new Lazy<HttpClient>(() => new HttpClient(CreateOwnTlsHandler(c, connectTimeoutMs, hostname, address, observer), true)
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
        /// certificate) and returns the authenticated <see cref="SslStream"/>, which the handler uses as is for an
        /// <c>https</c> request instead of making a TLS connection of its own. Requests therefore keep their
        /// <c>https</c> URI, so HTTP/2 requests carry <c>:scheme https</c>. ALPN offers <c>h2</c> alone when the
        /// request requires HTTP/2 (version 2.0 or higher, not <see cref="HttpVersionPolicy.RequestVersionOrLower"/>),
        /// <c>h2</c> and <c>http/1.1</c> when either will do, else <c>http/1.1</c>. Send requests at version 2.0 or
        /// lower without <see cref="HttpVersionPolicy.RequestVersionOrHigher"/>: the handler would otherwise try
        /// HTTP/3, which does not go through this callback. The handler keeps a pool per <c>Host</c> header value.
        /// </summary>
        /// <param name="settings">Connection settings.</param>
        /// <param name="connectTimeoutMs">Connect timeout in milliseconds, including the TLS handshake; zero or less means none.</param>
        /// <param name="hostname">The origin's hostname, the TLS server name unless Tls.ServerName is set.</param>
        /// <param name="address">For an instance expanded from DNS, the address to connect to instead of resolving the
        /// hostname; null (the default) resolves the hostname.</param>
        /// <param name="observer">Connection setup observer that times the resolution, connect, and TLS handshake; null records nothing.</param>
        /// <returns>A configured handler. The caller owns it.</returns>
        /// <exception cref="ArgumentNullException">Thrown when settings or hostname is null.</exception>
        /// <exception cref="OriginTlsException">Thrown when a certificate file in Tls cannot be read.</exception>
        public static SocketsHttpHandler CreateOwnTlsHandler(OriginConnectionSettings settings, int connectTimeoutMs, string hostname, IPAddress? address = null, Switchboard.Core.Analytics.OriginConnectObserver? observer = null)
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
                Socket socket = await ConnectSocketAsync(context.DnsEndPoint, address, observer, token).ConfigureAwait(false);
                return await AuthenticateAsync(socket, template, template.TargetHost ?? hostname, context.InitialRequestMessage, observer, token).ConfigureAwait(false);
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
                MaxResponseDrainSize = 0,
                // 7.6.1: the handler reads no response until the whole request body is written, so an origin that answers
                // early (and closes) would look like a failed one. The stream reads while the body is written. HTTP/2
                // and HTTP/3 carry both directions at once and need nothing.
                PlaintextStreamFilter = (context, _) => ValueTask.FromResult(
                    context.NegotiatedHttpVersion.Major < 2 ? new EarlyResponseStream(context.PlaintextStream) : context.PlaintextStream)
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
            PinAddress(handler, address, null);
        }

        /// <summary>
        /// Make a handler connect to one address, as <see cref="PinAddress(SocketsHttpHandler, IPAddress)"/>, recording
        /// the connect in an observer.
        /// </summary>
        /// <param name="handler">Handler. Cannot be null.</param>
        /// <param name="address">Address to connect to. Cannot be null.</param>
        /// <param name="observer">Connection setup observer; may be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when handler or address is null.</exception>
        public static void PinAddress(SocketsHttpHandler handler, IPAddress address, Switchboard.Core.Analytics.OriginConnectObserver? observer)
        {
            ArgumentNullException.ThrowIfNull(handler);
            ArgumentNullException.ThrowIfNull(address);
            handler.ConnectCallback = async (context, token) =>
            {
                Socket socket = await ConnectSocketAsync(context.DnsEndPoint, address, observer, token).ConfigureAwait(false);
                return new NetworkStream(socket, true);
            };
        }

        /// <summary>
        /// The connection setup observer of an origin; a DNS instance shares its origin's.
        /// </summary>
        /// <param name="origin">Origin. Cannot be null.</param>
        /// <returns>Observer.</returns>
        /// <exception cref="ArgumentNullException">Thrown when origin is null.</exception>
        public Switchboard.Core.Analytics.OriginConnectObserver Observer(OriginServer origin)
        {
            ArgumentNullException.ThrowIfNull(origin);
            string id = origin.Parent?.Identifier ?? origin.Identifier;
            if (_Observers.TryGetValue(id, out Switchboard.Core.Analytics.OriginConnectObserver? existing)) return existing;
            return _Observers.GetOrAdd(id, key => new Switchboard.Core.Analytics.OriginConnectObserver(key, () => Analytics));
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
                _QueueTime?.Dispose();
                _QueueTime = null;
            }
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private static string BuildKey(string originId, OriginConnectionSettings c, int connectTimeoutMs)
        {
            return originId + "\u0001" + c.DnsRefreshSeconds + "|" + c.IdleConnectionSeconds + "|" + c.MaxConnections + "|" + Math.Max(0, connectTimeoutMs) + "|" + OriginTls.Key(c.Tls);
        }

        // Resolve and connect as the handler would, timing each phase for analytics: the name resolution (0 for a
        // literal or pinned address) and the TCP connect.
        private static async ValueTask<Socket> ConnectSocketAsync(DnsEndPoint endPoint, IPAddress? pinned, Switchboard.Core.Analytics.OriginConnectObserver? observer, CancellationToken token)
        {
            long dnsStart = Stopwatch.GetTimestamp();
            IPAddress[] addresses;
            if (pinned != null) addresses = new IPAddress[] { pinned };
            else if (IPAddress.TryParse(IpAddressMatcher.StripZoneAndBrackets(endPoint.Host), out IPAddress? literal)) addresses = new IPAddress[] { literal };
            else addresses = await System.Net.Dns.GetHostAddressesAsync(endPoint.Host, token).ConfigureAwait(false);
            long dnsEnd = Stopwatch.GetTimestamp();
            observer?.Dns(dnsStart, pinned != null ? dnsStart : dnsEnd);

            Socket socket = addresses.Length == 1
                ? new Socket(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true }
                : new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                if (addresses.Length == 1) await socket.ConnectAsync(new IPEndPoint(addresses[0], endPoint.Port), token).ConfigureAwait(false);
                else await socket.ConnectAsync(addresses, endPoint.Port, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                socket.Dispose();
                throw;
            }
            observer?.Connect(dnsEnd, Stopwatch.GetTimestamp());
            return socket;
        }

        // Make the TLS connection (and, for an https request, the TLS handshake) the way the handler would, timing each
        // phase: ALPN offers what the handler would offer for the request, and the returned SslStream is used by the
        // handler as is, without a second handshake.
        private static async ValueTask<SslStream> AuthenticateAsync(Socket socket, SslClientAuthenticationOptions template, string targetHost, HttpRequestMessage request, Switchboard.Core.Analytics.OriginConnectObserver? observer, CancellationToken token)
        {
            // Offer the protocols the handler itself would offer for this request: h2 only when HTTP/2 is required, h2
            // then http/1.1 when either will do, else http/1.1. The handler reads the negotiated protocol from the
            // returned stream and falls back to HTTP/1.1 when it is allowed.
            bool http2Only = request.Version.Major >= 2 && request.VersionPolicy != HttpVersionPolicy.RequestVersionOrLower;
            bool http2Allowed = request.Version.Major >= 2 || request.VersionPolicy == HttpVersionPolicy.RequestVersionOrHigher;
            List<SslApplicationProtocol> protocols = new List<SslApplicationProtocol>();
            if (http2Only || http2Allowed) protocols.Add(SslApplicationProtocol.Http2);
            if (!http2Only) protocols.Add(SslApplicationProtocol.Http11);

            SslStream ssl = new SslStream(new NetworkStream(socket, true), false);
            try
            {
                SslClientAuthenticationOptions options = new SslClientAuthenticationOptions
                {
                    TargetHost = targetHost,
                    RemoteCertificateValidationCallback = template.RemoteCertificateValidationCallback,
                    ClientCertificates = template.ClientCertificates,
                    LocalCertificateSelectionCallback = template.LocalCertificateSelectionCallback,
                    ApplicationProtocols = protocols
                };
                long tlsStart = Stopwatch.GetTimestamp();
                await ssl.AuthenticateAsClientAsync(options, token).ConfigureAwait(false);
                observer?.Tls(tlsStart, Stopwatch.GetTimestamp(), ssl.NegotiatedApplicationProtocol == SslApplicationProtocol.Http2);
                if (http2Only && ssl.NegotiatedApplicationProtocol != SslApplicationProtocol.Http2)
                    throw new AuthenticationException("The origin did not negotiate HTTP/2 (ALPN h2) with " + targetHost + ".");
                return ssl;
            }
            catch (Exception)
            {
                await ssl.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        // The TLS server name the handler would use for a request: the host of its Host header (the port removed, IPv6
        // brackets kept), else the URI's host. As HttpConnectionPoolManager does.
        private static string SslHostName(HttpRequestMessage request, Uri uri)
        {
            string? hostHeader = request.Headers.Host;
            if (String.IsNullOrEmpty(hostHeader)) return uri.IdnHost;
            int colon = hostHeader.IndexOf(':');
            if (colon < 0) return hostHeader;
            int ipv6End = hostHeader.IndexOf(']');
            if (ipv6End < 0) return hostHeader.Substring(0, colon);
            colon = hostHeader.LastIndexOf(':');
            return colon > ipv6End ? hostHeader.Substring(0, colon) : hostHeader;
        }

        private static HttpClient Create(OriginConnectionSettings settings, int connectTimeoutMs, string hostname, IPAddress? address, Switchboard.Core.Analytics.OriginConnectObserver observer)
        {
            SocketsHttpHandler handler = CreateHandler(settings, connectTimeoutMs, hostname);
            SslClientAuthenticationOptions template = handler.SslOptions;
            handler.ConnectCallback = async (context, token) =>
            {
                Socket socket = await ConnectSocketAsync(context.DnsEndPoint, address, observer, token).ConfigureAwait(false);

                // An https connection is made here rather than by the handler, so its TLS handshake can be timed; the
                // handler uses the returned SslStream as is. A connection to anything other than the request's own host
                // and port (a proxy, where the handler makes the TLS connection inside the tunnel) stays plain.
                HttpRequestMessage request = context.InitialRequestMessage;
                Uri? uri = request.RequestUri;
                if (uri == null
                    || !String.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                    || context.DnsEndPoint.Port != uri.Port
                    || !String.Equals(context.DnsEndPoint.Host, uri.IdnHost, StringComparison.OrdinalIgnoreCase))
                {
                    return new NetworkStream(socket, true);
                }

                return await AuthenticateAsync(socket, template, template.TargetHost ?? SslHostName(request, uri), request, observer, token).ConfigureAwait(false);
            };
            return new HttpClient(handler, true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        #endregion
    }
}
