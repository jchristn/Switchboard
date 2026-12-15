namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;

    /// <summary>
    /// The topology the Compat suite (<c>CompatSuites</c>) drives: one daemon with a 7.0.1 configuration and nothing
    /// newer (no hooks, no settings added after 7.0.1), in front of recording origins.
    /// <list type="bullet">
    /// <item>HTTP listener <c>default</c> (HTTP/1.1, <see cref="ProxyPort"/>) and HTTP listener <c>compat-h2</c> (HTTP/1.1
    /// and h2c, <see cref="H2Port"/>, for gRPC).</item>
    /// <item>Recording HTTP origins <c>compat-a</c> (<see cref="OriginA"/>) and <c>compat-b</c> (<see cref="OriginB"/>), and
    /// the gRPC origin <c>compat-grpc</c> (<see cref="Grpc"/>, HTTP/2).</item>
    /// <item>One endpoint per policy area, each on its own path prefix <c>/c/&lt;area&gt;/</c> (see
    /// <c>BuildEndpoints</c>).</item>
    /// <item>TCP listener <c>compat-tcp</c> (endpoint <c>compat-tcp-ep</c>) and <c>compat-tcp-pp2</c> (endpoint
    /// <c>compat-tcp-pp2-ep</c>, PROXY protocol v2 toward the origin), each relaying to its own recording TCP origin.
    /// A TCP origin reads to the client's half-close, records the bytes, answers <c>echo:</c> plus those bytes, and
    /// closes.</item>
    /// </list>
    /// <see cref="Values"/> holds the placeholder values goldens use. One instance is shared by the suite
    /// (<see cref="GetAsync"/>) and released by <see cref="ReleaseAsync"/>. Thread safe.
    /// </summary>
    public sealed class CompatHarness : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Secret for the affinity cookie.
        /// </summary>
        public const string AffinitySecret = "compat-affinity-secret";

        /// <summary>
        /// Static API key accepted by the <c>apikey</c> endpoint.
        /// </summary>
        public const string ApiKey = "compat-key-0123456789";

        /// <summary>
        /// HMAC secret of the <c>jwt</c> endpoint (32 bytes or more).
        /// </summary>
        public const string JwtSecret = "compat-jwt-secret-0123456789abcdef";

        /// <summary>
        /// Listener identifier of the TCP listener without PROXY protocol.
        /// </summary>
        public const string TcpListenerId = "compat-tcp";

        /// <summary>
        /// Listener identifier of the TCP listener whose endpoint sends PROXY protocol v2.
        /// </summary>
        public const string TcpPp2ListenerId = "compat-tcp-pp2";

        /// <summary>
        /// The underlying proxy harness (database, daemon, management port).
        /// </summary>
        public ProxyHarness Proxy { get; }

        /// <summary>
        /// Recording origin <c>compat-a</c>.
        /// </summary>
        public CompatRecordingOrigin OriginA { get; }

        /// <summary>
        /// Recording origin <c>compat-b</c>.
        /// </summary>
        public CompatRecordingOrigin OriginB { get; }

        /// <summary>
        /// gRPC origin <c>compat-grpc</c>.
        /// </summary>
        public GrpcTestOrigin Grpc { get; }

        /// <summary>
        /// TCP origin behind <c>compat-tcp</c>.
        /// </summary>
        public TcpTestOrigin TcpOrigin { get; }

        /// <summary>
        /// TCP origin behind <c>compat-tcp-pp2</c>.
        /// </summary>
        public TcpTestOrigin TcpPp2Origin { get; }

        /// <summary>
        /// Bytes each non-empty connection to <see cref="TcpOrigin"/> sent, in order.
        /// </summary>
        public ConcurrentQueue<byte[]> TcpRecords { get; } = new ConcurrentQueue<byte[]>();

        /// <summary>
        /// Bytes each non-empty connection to <see cref="TcpPp2Origin"/> sent (PROXY header included), in order.
        /// </summary>
        public ConcurrentQueue<byte[]> TcpPp2Records { get; } = new ConcurrentQueue<byte[]>();

        /// <summary>
        /// Port of the HTTP/1.1 gateway listener <c>default</c>.
        /// </summary>
        public int ProxyPort => Proxy.ProxyPort;

        /// <summary>
        /// Port of the gateway listener <c>compat-h2</c>.
        /// </summary>
        public int H2Port { get; }

        /// <summary>
        /// Port of the TCP listener <c>compat-tcp</c>.
        /// </summary>
        public int TcpPort { get; }

        /// <summary>
        /// Port of the TCP listener <c>compat-tcp-pp2</c>.
        /// </summary>
        public int TcpPp2Port { get; }

        /// <summary>
        /// Placeholder values for goldens: <c>proxyPort</c>, <c>h2Port</c>, <c>originAPort</c>, <c>originBPort</c>,
        /// <c>grpcPort</c>, <c>tcpPort</c>, <c>tcpPp2Port</c>.
        /// </summary>
        public IReadOnlyDictionary<string, string> Values
        {
            get
            {
                return new Dictionary<string, string>
                {
                    { "proxyPort", ProxyPort.ToString(CultureInfo.InvariantCulture) },
                    { "h2Port", H2Port.ToString(CultureInfo.InvariantCulture) },
                    { "originAPort", OriginA.Port.ToString(CultureInfo.InvariantCulture) },
                    { "originBPort", OriginB.Port.ToString(CultureInfo.InvariantCulture) },
                    { "grpcPort", Grpc.Port.ToString(CultureInfo.InvariantCulture) },
                    { "tcpPort", TcpPort.ToString(CultureInfo.InvariantCulture) },
                    { "tcpPp2Port", TcpPp2Port.ToString(CultureInfo.InvariantCulture) }
                };
            }
        }

        #endregion

        #region Private-Members

        private static readonly SemaphoreSlim _SharedLock = new SemaphoreSlim(1, 1);
        private static CompatHarness? _Shared;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start the origins and define the daemon. The daemon starts in <see cref="GetAsync"/>.
        /// </summary>
        public CompatHarness()
        {
            OriginA = new CompatRecordingOrigin("compat-a");
            OriginB = new CompatRecordingOrigin("compat-b");
            Grpc = new GrpcTestOrigin();
            TcpOrigin = new TcpTestOrigin();
            TcpOrigin.Handler = (socket, token) => RecordThenEchoAsync(socket, TcpRecords, token);
            TcpPp2Origin = new TcpTestOrigin();
            TcpPp2Origin.Handler = (socket, token) => RecordThenEchoAsync(socket, TcpPp2Records, token);
            H2Port = TestPorts.Next();
            TcpPort = TestPorts.Next();
            TcpPp2Port = TestPorts.Next();
            Proxy = new ProxyHarness(new List<string>(), configure: Configure);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The shared harness, started on first use.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The started harness.</returns>
        public static async Task<CompatHarness> GetAsync(CancellationToken token)
        {
            await _SharedLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Shared == null)
                {
                    // The goldens hold no trace context: say so here when an earlier case left tracing on in the process.
                    Check.False(Switchboard.Core.Telemetry.SwitchboardTelemetry.ActivitySource.HasListeners(), "an activity listener was left behind by an earlier case");
                    Check.True(System.Diagnostics.Activity.Current == null, "an activity was left current by an earlier case: " + System.Diagnostics.Activity.Current?.OperationName);
                    CompatHarness harness = new CompatHarness();
                    try
                    {
                        await harness.Proxy.StartAsync(token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        harness.Dispose();
                        throw;
                    }
                    _Shared = harness;
                }
                return _Shared;
            }
            finally
            {
                _SharedLock.Release();
            }
        }

        /// <summary>
        /// Dispose the shared harness, if any. The next <see cref="GetAsync"/> starts a new one.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async ValueTask ReleaseAsync(CancellationToken token)
        {
            await _SharedLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                _Shared?.Dispose();
                _Shared = null;
            }
            finally
            {
                _SharedLock.Release();
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            Proxy.Dispose();
            OriginA.Dispose();
            OriginB.Dispose();
            Grpc.Dispose();
            TcpOrigin.Dispose();
            TcpPp2Origin.Dispose();
        }

        #endregion

        #region Private-Methods

        private void Configure(SwitchboardSettings settings)
        {
            // History on, as shipped (the harness default turns it off).
            settings.RequestHistory.Enable = true;
            settings.AffinityCookieSecret = AffinitySecret;

            HttpListenerSettings h2 = new HttpListenerSettings("compat-h2", "127.0.0.1", H2Port);
            h2.Protocols.EnableHttp2 = true;
            h2.Protocols.EnableHttp2Cleartext = true;
            settings.Listeners.Http.Add(h2);

            settings.Origins.Add(HttpOrigin("compat-a", OriginA.Port));
            settings.Origins.Add(HttpOrigin("compat-b", OriginB.Port));
            OriginServer grpc = HttpOrigin("compat-grpc", Grpc.Port);
            grpc.Connection.Protocol = OriginProtocolEnum.Http2;
            settings.Origins.Add(grpc);
            settings.Origins.Add(TcpOriginServer("compat-tcp-o", TcpOrigin.Port));
            settings.Origins.Add(TcpOriginServer("compat-tcp-pp2-o", TcpPp2Origin.Port));

            settings.Endpoints.Clear();
            settings.Endpoints.AddRange(BuildEndpoints());

            settings.Listeners.Tcp.Add(new TcpListenerSettings { Id = TcpListenerId, IpAddress = "127.0.0.1", Port = TcpPort });
            settings.Listeners.Tcp.Add(new TcpListenerSettings { Id = TcpPp2ListenerId, IpAddress = "127.0.0.1", Port = TcpPp2Port });
            settings.TcpEndpoints.Add(new TcpEndpoint
            {
                Identifier = "compat-tcp-ep",
                Name = "compat-tcp-ep",
                Listener = TcpListenerId,
                OriginServers = new List<string> { "compat-tcp-o" }
            });
            settings.TcpEndpoints.Add(new TcpEndpoint
            {
                Identifier = "compat-tcp-pp2-ep",
                Name = "compat-tcp-pp2-ep",
                Listener = TcpPp2ListenerId,
                OriginServers = new List<string> { "compat-tcp-pp2-o" },
                ProxyProtocol = TcpProxyProtocolEnum.V2
            });
        }

        // The HTTP endpoints, one per policy area. Routes are unauthenticated unless the area needs authentication.
        private static List<ApiEndpoint> BuildEndpoints()
        {
            List<ApiEndpoint> list = new List<ApiEndpoint>();

            // Baseline: methods, bodies, query strings, hop-by-hop and blocked headers, chunked and SSE responses,
            // WebSocket upgrades.
            ApiEndpoint plain = Endpoint("compat-plain", "compat-a", "/c/plain/{*rest}");
            V6IntKit.Routes(plain, "POST", "/c/plain/{*rest}");
            V6IntKit.Routes(plain, "PUT", "/c/plain/{*rest}");
            V6IntKit.Routes(plain, "PATCH", "/c/plain/{*rest}");
            V6IntKit.Routes(plain, "DELETE", "/c/plain/{*rest}");
            V6IntKit.Routes(plain, "HEAD", "/c/plain/{*rest}");
            list.Add(plain);

            ApiEndpoint limit = Endpoint("compat-limit", "compat-a");
            V6IntKit.Routes(limit, "POST", "/c/limit/{*rest}");
            limit.MaxRequestBodySize = 16;
            list.Add(limit);

            ApiEndpoint rewrite = Endpoint("compat-rewrite", "compat-a", "/c/rewrite/users/{id}");
            rewrite.RewriteUrls = new Dictionary<string, Dictionary<string, string>>
            {
                { "GET", new Dictionary<string, string> { { "/c/rewrite/users/{id}", "/internal/v2/users/{id}" } } }
            };
            list.Add(rewrite);

            ApiEndpoint hosts = Endpoint("compat-hosts", "compat-b", "/c/hosts/{*rest}");
            hosts.Hosts = new List<string> { "compat.example" };
            list.Add(hosts);

            ApiEndpoint matchBlue = Endpoint("compat-match-blue", "compat-b", "/c/match/{*rest}");
            matchBlue.MatchConditions = new List<MatchCondition>
            {
                new MatchCondition(MatchConditionSourceEnum.Header, "X-Tenant", MatchConditionOperatorEnum.Equals, "blue")
            };
            list.Add(matchBlue);
            list.Add(Endpoint("compat-match-default", "compat-a", "/c/match/{*rest}"));

            ApiEndpoint headers = Endpoint("compat-headers", "compat-a", "/c/headers/{*rest}");
            headers.HeaderRules = new List<HeaderRule>
            {
                new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "X-Added", "listener={listener} endpoint={endpoint}"),
                new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Remove, "X-Remove-Me"),
                new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Add, "X-Multi", "second"),
                new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Set, "X-Resp-Rule", "origin={origin}"),
                new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Remove, "X-Origin-Name")
            };
            list.Add(headers);

            ApiEndpoint rate = Endpoint("compat-ratelimit", "compat-a", "/c/ratelimit/{*rest}");
            rate.RateLimit = new RateLimitPolicy
            {
                Enabled = true,
                PermitLimit = 2,
                WindowSeconds = 3600,
                Burst = 2,
                KeySource = RequestKeySourceEnum.Header,
                KeyName = "X-Client-Key"
            };
            list.Add(rate);

            ApiEndpoint cors = Endpoint("compat-cors", "compat-a", "/c/cors/{*rest}");
            cors.Cors = new CorsPolicy
            {
                Enabled = true,
                AllowedOrigins = new List<string> { "https://app.example" },
                AllowedMethods = new List<string> { "GET" },
                AllowedHeaders = new List<string> { "X-Custom" },
                ExposedHeaders = new List<string> { "X-Origin-Name" },
                AllowCredentials = true,
                MaxAgeSeconds = 600
            };
            list.Add(cors);

            ApiEndpoint affinity = Endpoint("compat-affinity", "compat-a", "/c/affinity/{*rest}");
            affinity.OriginServers = new List<string> { "compat-a", "compat-b" };
            affinity.Affinity = new AffinityPolicy { Cookie = new AffinityCookieSettings { Enabled = true, Name = "sb_compat" } };
            list.Add(affinity);

            ApiEndpoint apiKey = Endpoint("compat-apikey", "compat-a");
            V6IntKit.Authenticated(apiKey, "GET", "/c/apikey/{*rest}");
            apiKey.Authentication.ApiKey = new ApiKeyAuthSettings
            {
                Enabled = true,
                HeaderName = "X-Api-Key",
                UseCredentialStore = false,
                Keys = new List<StaticApiKey> { new StaticApiKey("compat", ApiKey) }
            };
            list.Add(apiKey);

            ApiEndpoint jwt = Endpoint("compat-jwt", "compat-a");
            V6IntKit.Authenticated(jwt, "GET", "/c/jwt/{*rest}");
            jwt.Authentication.Jwt = new JwtAuthSettings
            {
                Enabled = true,
                SigningKey = JwtSecret,
                ForwardClaims = new Dictionary<string, string> { { "sub", "X-User" } }
            };
            list.Add(jwt);

            ApiEndpoint legacy = Endpoint("compat-legacy", "compat-a");
            V6IntKit.Authenticated(legacy, "GET", "/c/legacy/{*rest}");
            list.Add(legacy);

            ApiEndpoint ip = Endpoint("compat-ipfilter", "compat-a", "/c/ipfilter/{*rest}");
            ip.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "127.0.0.1/32" } };
            list.Add(ip);

            ApiEndpoint maintenance = Endpoint("compat-maintenance", "compat-a", "/c/maintenance/{*rest}");
            maintenance.Maintenance = new MaintenancePolicy
            {
                Enabled = true,
                StatusCode = 503,
                ContentType = "text/plain",
                Body = "down for maintenance",
                RetryAfterSeconds = 120
            };
            list.Add(maintenance);

            // A retry goes to an origin not tried yet, so the endpoint has two.
            ApiEndpoint retry = Endpoint("compat-retry", "compat-a", "/c/retry/{*rest}");
            retry.OriginServers = new List<string> { "compat-a", "compat-b" };
            retry.MaxRetries = 1;
            retry.RetryPolicy = new RetryPolicy
            {
                RetryOnStatusCodes = new List<int> { 503 },
                BackoffBaseMs = 10,
                BackoffMaxMs = 50,
                Jitter = false
            };
            list.Add(retry);

            ApiEndpoint timeouts = Endpoint("compat-timeouts", "compat-a", "/c/timeouts/{*rest}");
            timeouts.Timeouts = new TimeoutPolicy { ResponseHeadersTimeoutMs = 500 };
            list.Add(timeouts);

            ApiEndpoint compression = Endpoint("compat-compression", "compat-a", "/c/compression/{*rest}");
            compression.Compression = new CompressionPolicy { Enabled = true };
            list.Add(compression);

            ApiEndpoint cache = Endpoint("compat-cache", "compat-a", "/c/cache/{*rest}");
            cache.Cache = new CachePolicy { Enabled = true, DefaultTtlSeconds = 60 };
            list.Add(cache);

            ApiEndpoint pinning = Endpoint("compat-pinning", "compat-a", "/c/pinning/{*rest}");
            pinning.OriginServers = new List<string> { "compat-a", "compat-b" };
            pinning.PinningRules = new List<PinningRule>
            {
                new PinningRule { Name = "pin-b", KeySource = RequestKeySourceEnum.Header, KeyName = "X-Pin", Values = new List<string> { "b" }, Origin = "compat-b" }
            };
            list.Add(pinning);

            ApiEndpoint history = Endpoint("compat-history", "compat-a", "/c/history/{*rest}");
            V6IntKit.Routes(history, "POST", "/c/history/{*rest}");
            history.History = new HistoryPolicy { Enabled = true, SampleRate = 1.0 };
            history.CaptureRequestBody = true;
            history.CaptureResponseBody = true;
            list.Add(history);

            ApiEndpoint grpcEp = Endpoint("compat-grpc", "compat-grpc");
            V6IntKit.Routes(grpcEp, "POST", "/test.Echo/{*rest}");
            grpcEp.Listeners = new List<string> { "compat-h2" };
            list.Add(grpcEp);

            return list;
        }

        private static ApiEndpoint Endpoint(string id, string originId, params string[] getPaths)
        {
            ApiEndpoint ep = V6IntKit.Endpoint(id, originId, getPaths);
            ep.MaxRequestBodySize = 1048576;
            return ep;
        }

        private static OriginServer HttpOrigin(string id, int port)
        {
            return new OriginServer
            {
                Identifier = id,
                Name = id,
                Hostname = "127.0.0.1",
                Port = port,
                Ssl = false,
                HealthCheckIntervalMs = 1000,
                HealthyThreshold = 1,
                UnhealthyThreshold = 5,
                MaxParallelRequests = 100,
                RateLimitRequestsThreshold = 1000
            };
        }

        private static OriginServer TcpOriginServer(string id, int port)
        {
            return new OriginServer
            {
                Identifier = id,
                Name = id,
                Hostname = "127.0.0.1",
                Port = port,
                Type = OriginTypeEnum.Tcp,
                HealthCheckIntervalMs = 1000,
                HealthyThreshold = 1,
                UnhealthyThreshold = 5,
                MaxParallelRequests = 100
            };
        }

        private static async Task RecordThenEchoAsync(Socket socket, ConcurrentQueue<byte[]> records, CancellationToken token)
        {
            List<byte> received = new List<byte>();
            byte[] buffer = new byte[65536];
            while (true)
            {
                int read = await socket.ReceiveAsync(buffer, SocketFlags.None, token).ConfigureAwait(false);
                if (read == 0) break;
                for (int i = 0; i < read; i++) received.Add(buffer[i]);
            }
            if (received.Count == 0)
            {
                // A health check connect.
                socket.Shutdown(SocketShutdown.Send);
                return;
            }
            byte[] data = received.ToArray();
            records.Enqueue(data);
            byte[] prefix = Encoding.ASCII.GetBytes("echo:");
            byte[] reply = new byte[prefix.Length + data.Length];
            Buffer.BlockCopy(prefix, 0, reply, 0, prefix.Length);
            Buffer.BlockCopy(data, 0, reply, prefix.Length, data.Length);
            int sent = 0;
            while (sent < reply.Length) sent += await socket.SendAsync(new ArraySegment<byte>(reply, sent, reply.Length - sent), SocketFlags.None, token).ConfigureAwait(false);
            socket.Shutdown(SocketShutdown.Send);
        }

        #endregion
    }
}
